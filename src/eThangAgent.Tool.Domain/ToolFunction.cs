using System.Text.Json;
using eThangAgent.SharedKernel;
using Microsoft.Extensions.AI;

namespace eThangAgent.ToolDomain;

/// <summary>Presents an <see cref="ITool"/> as the tool seam an agent runtime invokes.
///     <para>THE ADVERTISEMENT IS THE TOOL'S OWN: <see cref="Name"/>, <see cref="Description"/>
///     and <see cref="JsonSchema"/> are the tool's declared definition, unaltered. The
///     description is a format contract the model reads, and the schema advertises exactly the
///     parameters and the requiredness the tool's own parser enforces.</para>
///     <para>FAILURES ARE RESULTS: the arguments are serialized back to a JSON object and run
///     through <see cref="ToolCallEnvelopeParser"/>, so a missing budget, an unknown parameter,
///     or a tool that throws all come back as an <c>Error [Code]: message</c> string the model
///     reads and can correct. Only caller cancellation propagates, because a cancelled turn must
///     stop rather than continue on a fabricated tool result.</para>
///     <para>IMAGES RIDE THE RESULT: a tool that attaches images returns a content list of one
///     <see cref="TextContent"/> followed by one <see cref="DataContent"/> per image, so the
///     loop carries them to the model; a text-only result returns the plain string.</para></summary>
public sealed class ToolFunction(ITool tool) : AIFunction
{
  private readonly ITool _tool = tool ?? throw new ArgumentNullException(nameof(tool));
  private readonly JsonElement _schema = BuildSchema(tool.Definition);

  /// <inheritdoc />
  public override string Name => _tool.Definition.Name;

  /// <inheritdoc />
  public override string Description => _tool.Definition.Description;

  /// <inheritdoc />
  public override JsonElement JsonSchema => _schema;

  /// <summary>Runs the tool over the arguments the runtime handed in. Every expected failure
  ///     returns as text; the caller's cancellation is the only thing that escapes.</summary>
  protected override async ValueTask<object?> InvokeCoreAsync(
      AIFunctionArguments arguments, CancellationToken cancellationToken)
  {
    ArgumentNullException.ThrowIfNull(arguments);
    string json = Serialize(arguments);
    Result<ToolCallEnvelope> envelope = ToolCallEnvelopeParser.Parse(_tool.Definition.Name, json);
    if (!envelope.IsSuccess)
    {
      return ErrorText(envelope.Error);
    }

    ToolResult result;
    try
    {
      result = await ToolExecution.RunAsync(
          _tool.Definition.Name,
          envelope.Value.Timeout,
          token => _tool.ExecuteAsync(new RawToolInput(_tool.Definition.Name, json), token),
          cancellationToken).ConfigureAwait(false);
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
      throw;
    }
#pragma warning disable CA1031 // A throwing tool fails the whole turn, so every failure becomes a result the model reads.
    catch (Exception ex)
#pragma warning restore CA1031
    {
      return "Error [ToolFailure]: " + ex.GetType().Name + ": " + ex.Message;
    }

    return ContentOf(result);
  }

  /// <summary>The argument dictionary as the JSON object string the tool's own parser reads.
  ///     Values keep the CLR type they arrived with, so an integer stays a JSON number and is
  ///     never coerced into text on the way back in.</summary>
  private static string Serialize(AIFunctionArguments arguments)
  {
    Dictionary<string, object?> values = [];
    foreach (KeyValuePair<string, object?> pair in arguments)
    {
      values[pair.Key] = pair.Value;
    }

    return JsonSerializer.Serialize(values);
  }

  private static string ErrorText(DomainError error) =>
      "Error [" + error.Code + "]: " + error.Message;

  /// <summary>The result value the loop carries: the plain content string, or the content
  ///     followed by one data part per attached image.</summary>
  private static object ContentOf(ToolResult result)
  {
    if (result.Images is not { Count: > 0 } images)
    {
      return result.Content;
    }

    List<AIContent> contents = [new TextContent(result.Content)];
    foreach (ToolResultImage image in images)
    {
      contents.Add(new DataContent(Convert.FromBase64String(image.Base64Data), image.MediaType));
    }

    return contents;
  }

  /// <summary>The JSON schema a model reads: an object whose properties are the declared
  ///     parameters, in declaration order, and whose required list is exactly the tool's own.</summary>
  private static JsonElement BuildSchema(ToolDefinition definition)
  {
    using MemoryStream buffer = new();
    using (Utf8JsonWriter writer = new(buffer))
    {
      writer.WriteStartObject();
      writer.WriteString("type", "object");
      writer.WriteStartObject("properties");
      foreach (ToolParameter parameter in definition.Parameters)
      {
        WriteParameter(writer, parameter);
      }

      writer.WriteEndObject();
      writer.WriteStartArray("required");
      foreach (string name in definition.RequiredParameters)
      {
        writer.WriteStringValue(name);
      }

      writer.WriteEndArray();
      writer.WriteEndObject();
    }

    using JsonDocument document = JsonDocument.Parse(buffer.ToArray());
    return document.RootElement.Clone();
  }

  private static void WriteParameter(Utf8JsonWriter writer, ToolParameter parameter)
  {
    (string type, string? items) = JsonShape(parameter.Type);
    writer.WriteStartObject(parameter.Name);
    writer.WriteString("type", type);
    if (items is not null)
    {
      writer.WriteStartObject("items");
      writer.WriteString("type", items);
      writer.WriteEndObject();
    }

    writer.WriteString("description", parameter.Description);
    if (parameter.Minimum is { } minimum)
    {
      writer.WriteNumber("minimum", minimum);
    }

    writer.WriteEndObject();
  }

  /// <summary>A parameter type as the JSON schema type that names it, plus the item type an
  ///     array carries (null for every non-array type).</summary>
  private static (string Type, string? Items) JsonShape(ToolParameterType type) => type switch
  {
    ToolParameterType.Text => ("string", null),
    ToolParameterType.TextArray => ("array", "string"),
    ToolParameterType.WholeNumber => ("integer", null),
    ToolParameterType.Flag => ("boolean", null),
    ToolParameterType.ObjectValue => ("object", null),
    ToolParameterType.ObjectArray => ("array", "object"),
    _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown parameter type."),
  };
}
