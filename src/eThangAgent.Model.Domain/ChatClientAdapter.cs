using System.Runtime.CompilerServices;
using System.Text.Json;
using eThangAgent.ConversationDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.AI;

namespace eThangAgent.ModelDomain;

/// <summary>Presents the harness's <see cref="IModelProvider"/> as the model seam a
///     Microsoft.Extensions.AI consumer sees, so an agent runtime can call the harness's own
///     provider without knowing that a wire format exists.
///     <para>ONE RESPONSE PATH: both <see cref="GetResponseAsync"/> and
///     <see cref="GetStreamingResponseAsync"/> run through <see cref="IModelProvider.SendStreamingAsync"/>,
///     so a non-streaming caller and a streaming one exercise the same code and cannot drift.
///     A provider that streams nothing yields its whole answer as one update.</para>
///     <para>ERRORS ARE EXCEPTIONS HERE: <see cref="IChatClient"/> has no error channel, so a
///     failed <see cref="Result{T}"/> becomes a <see cref="ModelProviderException"/> carrying the
///     domain error's code and message. That code is what a caller catches to keep the
///     harness's failure classification.</para></summary>
public sealed class ChatClientAdapter(IModelProvider provider, ModelConfig config) : IChatClient
{
  /// <summary>Answers one model call.</summary>
  public Task<ChatResponse> GetResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(messages);
    return SendAsync(messages, options, cancellationToken);
  }

  /// <summary>Answers one model call as a single update: the provider's own streaming
  ///     callbacks are not surfaced here, so the assembled response is what a consumer
  ///     receives.</summary>
  public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(messages);
    return StreamAsync(messages, options, cancellationToken);
  }

  private async IAsyncEnumerable<ChatResponseUpdate> StreamAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options,
      [EnumeratorCancellation] CancellationToken cancellationToken)
  {
    ChatResponse response = await SendAsync(messages, options, cancellationToken).ConfigureAwait(false);
    yield return ToUpdate(response);
  }

  /// <summary>Answers <see cref="IChatClient"/> for this adapter and null for every other
  ///     service type, so a consumer asking for the client finds it and a consumer asking
  ///     for anything else is told there is none.</summary>
  public object? GetService(Type serviceType, object? serviceKey = null)
  {
    ArgumentNullException.ThrowIfNull(serviceType);
    return serviceKey is null && serviceType == typeof(IChatClient) ? this : null;
  }

  /// <summary>Disposes the provider when the provider is disposable.</summary>
  public void Dispose()
  {
    if (provider is IDisposable disposable)
    {
      disposable.Dispose();
    }
  }

  private async Task<ChatResponse> SendAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options,
      CancellationToken ct)
  {
    ModelRequest request = new(
        ToDomainMessages(messages),
        ToToolDefinitions(options?.Tools),
        options?.Instructions);

    Result<ModelResponse> result = await provider
        .SendStreamingAsync(config, request, ct: ct)
        .ConfigureAwait(false);

    return result.IsSuccess
        ? ToChatResponse(result.Value)
        : throw new ModelProviderException(result.Error);
  }

  /// <summary>The response as the assistant message a consumer reads: text, then one call
  ///     per requested tool, then reasoning. A fact the provider did not report is absent
  ///     rather than empty.</summary>
  private static ChatResponse ToChatResponse(ModelResponse response)
  {
    List<AIContent> contents = [];
    if (response.Content is { } text)
    {
      contents.Add(new TextContent(text));
    }

    foreach (ToolCallRequest call in response.ToolCalls)
    {
      contents.Add(new FunctionCallContent(call.Id, call.Name, ParseArguments(call.Arguments)));
    }

    if (response.Reasoning is { } reasoning)
    {
      contents.Add(new TextReasoningContent(reasoning));
    }

    return new ChatResponse(new ChatMessage(ChatRole.Assistant, contents))
    {
      FinishReason = ToChatFinishReason(response.FinishReason),
      Usage = ToUsageDetails(response.Usage),
    };
  }

  private static ChatResponseUpdate ToUpdate(ChatResponse response)
  {
    List<AIContent> contents = [.. response.Messages.SelectMany(message => message.Contents)];
    if (response.Usage is { } usage)
    {
      contents.Add(new UsageContent(usage));
    }

    return new ChatResponseUpdate(ChatRole.Assistant, contents) { FinishReason = response.FinishReason };
  }

  /// <summary>The total mapping from the domain's finish vocabulary to the consumer's.
  ///     <see cref="FinishReason.Unknown"/> reads as a normal stop: the provider named no
  ///     reason, so the only honest reading is that nothing was cut short.</summary>
  private static ChatFinishReason ToChatFinishReason(FinishReason reason) => reason switch
  {
    FinishReason.Length => ChatFinishReason.Length,
    FinishReason.ToolCalls => ChatFinishReason.ToolCalls,
    FinishReason.ContentFilter => ChatFinishReason.ContentFilter,
    FinishReason.Stop or FinishReason.Unknown => ChatFinishReason.Stop,
    _ => ChatFinishReason.Stop,
  };

  /// <summary>Token counts the provider reported, or null when it reported none. A count
  ///     the provider did not send stays absent; nothing is summed into a total it never
  ///     stated.</summary>
  private static UsageDetails? ToUsageDetails(TokenUsage? usage) => usage is { } reported
      ? new UsageDetails
      {
        InputTokenCount = reported.InputTokens,
        OutputTokenCount = reported.OutputTokens,
        CachedInputTokenCount = reported.CachedInputTokens,
        ReasoningTokenCount = reported.ReasoningTokens,
      }
      : null;

  /// <summary>A tool call's arguments as the JSON object it was sent as. An empty or
  ///     unparseable body reads as no arguments rather than failing the response.</summary>
  private static Dictionary<string, object?> ParseArguments(string arguments)
  {
    if (string.IsNullOrWhiteSpace(arguments))
    {
      return [];
    }

    Dictionary<string, object?> parsed = [];
    using JsonDocument document = JsonDocument.Parse(arguments);
    if (document.RootElement.ValueKind != JsonValueKind.Object)
    {
      return parsed;
    }

    foreach (JsonProperty property in document.RootElement.EnumerateObject())
    {
      parsed[property.Name] = ToClrValue(property.Value);
    }

    return parsed;
  }

  /// <summary>A JSON value as the CLR value the same JSON would deserialize to, so a tool
  ///     argument keeps its own type: an integer stays an integer and a string stays a
  ///     string.</summary>
  private static object? ToClrValue(JsonElement element) => element.ValueKind switch
  {
    JsonValueKind.String => element.GetString(),
    JsonValueKind.Number => ToClrNumber(element),
    JsonValueKind.True => true,
    JsonValueKind.False => false,
    JsonValueKind.Array => element.EnumerateArray().Select(ToClrValue).ToList(),
    JsonValueKind.Object => element.EnumerateObject()
        .ToDictionary(property => property.Name, property => ToClrValue(property.Value), StringComparer.Ordinal),
    JsonValueKind.Undefined or JsonValueKind.Null => null,
    _ => null,
  };

  /// <summary>A JSON number as the narrowest CLR number that holds it exactly.</summary>
  private static object ToClrNumber(JsonElement element) =>
      element.TryGetInt32(out int integer) ? integer : ToWideNumber(element);

  /// <summary>A JSON number too wide for an Int32, as the narrowest CLR number that holds it.</summary>
  private static object ToWideNumber(JsonElement element) =>
      element.TryGetInt64(out long wide) ? wide : element.GetDouble();

  private static List<Message> ToDomainMessages(IEnumerable<ChatMessage> messages)
  {
    List<Message> converted = [];
    foreach (ChatMessage message in messages)
    {
      converted.Add(ToDomainMessage(message));
    }

    return converted;
  }

  private static Message ToDomainMessage(ChatMessage message)
  {
    List<ToolCall> toolCalls = [.. message.Contents
        .OfType<FunctionCallContent>()
        .Select(call => new ToolCall(call.CallId, call.Name, JsonSerializer.Serialize(call.Arguments)))];
    FunctionResultContent? result = message.Contents.OfType<FunctionResultContent>().FirstOrDefault();

    return new Message(
        ToDomainRole(message.Role),
        message.Text,
        message.CreatedAt ?? DateTimeOffset.UtcNow,
        toolCalls.Count == 0 ? null : toolCalls,
        result?.CallId,
        Parts: ToParts(message));
  }

  private static Role ToDomainRole(ChatRole role) => role switch
  {
    var system when system == ChatRole.System => Role.System,
    var assistant when assistant == ChatRole.Assistant => Role.Assistant,
    var tool when tool == ChatRole.Tool => Role.Tool,
    _ => Role.User,
  };

  /// <summary>The message's text and inline image parts, or null when it carries neither.
  ///     A part the domain cannot represent is not invented.</summary>
  private static List<MessagePart>? ToParts(ChatMessage message)
  {
    List<MessagePart> parts = [];
    foreach (AIContent content in message.Contents)
    {
      if (content is TextContent text)
      {
        parts.Add(new MessagePart.TextPart(text.Text));
      }
      else if (content is DataContent data && data.MediaType is { } mediaType
          && IsSupportedImage(mediaType) && data.Data.Length > 0)
      {
        parts.Add(new MessagePart.ImagePart(mediaType, Convert.ToBase64String(data.Data.Span)));
      }
    }

    return parts.Count == 0 ? null : parts;
  }

  private static bool IsSupportedImage(string mediaType) =>
      mediaType is "image/png" or "image/jpeg";

  /// <summary>The advertised tools as the harness's own tool vocabulary, or null when the
  ///     caller advertised none. Only a function declaration carries a contract the harness
  ///     can describe; any other tool is not advertised to the provider.</summary>
  private static List<ToolDefinition>? ToToolDefinitions(IList<AITool>? tools)
  {
    if (tools is null)
    {
      return null;
    }

    List<ToolDefinition> definitions = [];
    foreach (AITool tool in tools)
    {
      if (tool is AIFunctionDeclaration declaration)
      {
        definitions.Add(ToToolDefinition(declaration));
      }
    }

    return definitions.Count == 0 ? null : definitions;
  }

  private static ToolDefinition ToToolDefinition(AIFunctionDeclaration declaration)
  {
    List<ToolParameter> parameters = [];
    if (declaration.JsonSchema.ValueKind == JsonValueKind.Object
        && declaration.JsonSchema.TryGetProperty("properties", out JsonElement properties)
        && properties.ValueKind == JsonValueKind.Object)
    {
      foreach (JsonProperty property in properties.EnumerateObject())
      {
        parameters.Add(new ToolParameter(
            property.Name, ToParameterType(property.Value), DescriptionOf(property.Value)));
      }
    }

    return new ToolDefinition(
        declaration.Name, declaration.Description ?? string.Empty, parameters, RequiredOf(declaration.JsonSchema));
  }

  private static IReadOnlyList<string> RequiredOf(JsonElement schema) =>
      schema.ValueKind == JsonValueKind.Object
      && schema.TryGetProperty("required", out JsonElement required)
      && required.ValueKind == JsonValueKind.Array
          ? [.. required.EnumerateArray()
              .Select(item => item.GetString())
              .Where(name => !string.IsNullOrEmpty(name))
              .Select(name => name!)]
          : [];

  private static string DescriptionOf(JsonElement schema) =>
      schema.ValueKind == JsonValueKind.Object
      && schema.TryGetProperty("description", out JsonElement description)
      && description.ValueKind == JsonValueKind.String
          ? description.GetString() ?? string.Empty
          : string.Empty;

  /// <summary>The domain's parameter type for a JSON schema type. The domain vocabulary has
  ///     one numeric type, so a JSON number reads as a whole number; an untyped or unknown
  ///     schema reads as text.</summary>
  private static ToolParameterType ToParameterType(JsonElement schema) => TypeNameOf(schema) switch
  {
    "integer" or "number" => ToolParameterType.WholeNumber,
    "boolean" => ToolParameterType.Flag,
    "array" => ItemsAreText(schema) ? ToolParameterType.TextArray : ToolParameterType.ObjectArray,
    "object" => ToolParameterType.ObjectValue,
    _ => ToolParameterType.Text,
  };

  private static string? TypeNameOf(JsonElement schema) =>
      schema.ValueKind == JsonValueKind.Object
      && schema.TryGetProperty("type", out JsonElement type)
      && type.ValueKind == JsonValueKind.String
          ? type.GetString()
          : null;

  private static bool ItemsAreText(JsonElement schema) =>
      schema.ValueKind == JsonValueKind.Object
      && schema.TryGetProperty("items", out JsonElement items)
      && TypeNameOf(items) == "string";
}
