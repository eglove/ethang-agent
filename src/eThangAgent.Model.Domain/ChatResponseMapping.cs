using System.Text.Json;
using Microsoft.Extensions.AI;

namespace eThangAgent.ModelDomain;

/// <summary>The one mapping from the harness's response vocabulary to the model seam a
///     Microsoft.Extensions.AI consumer reads, so the adapter that presents a provider and the
///     agent runtime that consumes a response cannot drift apart.
///     <para>A FACT THE PROVIDER DID NOT REPORT IS ABSENT, NEVER FABRICATED: no text content when
///     the response carried none, no reasoning content when it streamed none, and no usage when it
///     reported none. A fabricated zero would enter every rollup it touched.</para></summary>
public static class ChatResponseMapping
{
  /// <summary>A completed response as the assistant message a consumer reads: text, then one call
  ///     per requested tool, then reasoning.</summary>
  public static ChatResponse ToChatResponse(ModelResponse response)
  {
    ArgumentNullException.ThrowIfNull(response);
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

  /// <summary>The total mapping from the domain's finish vocabulary to the consumer's.
  ///     <see cref="FinishReason.Unknown"/> reads as a normal stop: the provider named no reason,
  ///     so the only honest reading is that nothing was cut short.</summary>
  public static ChatFinishReason ToChatFinishReason(FinishReason reason) => reason switch
  {
    FinishReason.Length => ChatFinishReason.Length,
    FinishReason.ToolCalls => ChatFinishReason.ToolCalls,
    FinishReason.ContentFilter => ChatFinishReason.ContentFilter,
    FinishReason.Stop or FinishReason.Unknown => ChatFinishReason.Stop,
    _ => ChatFinishReason.Stop,
  };

  /// <summary>Token counts the provider reported, or null when it reported none.</summary>
  public static UsageDetails? ToUsageDetails(TokenUsage? usage) => usage is { } reported
      ? new UsageDetails
      {
        InputTokenCount = reported.InputTokens,
        OutputTokenCount = reported.OutputTokens,
        CachedInputTokenCount = reported.CachedInputTokens,
        ReasoningTokenCount = reported.ReasoningTokens,
      }
      : null;

  /// <summary>A tool call's arguments as the JSON object it was sent as. An empty or unparseable
  ///     body reads as no arguments rather than failing the response.
  ///     <para>AN UNPARSEABLE BODY IS A PROVIDER FACT, NOT A HARNESS FAULT: a wire that carried a
  ///     truncated or non-JSON argument string still produced a response, and the tool's own
  ///     envelope parser is where the model is told its arguments were unusable.</para></summary>
  public static Dictionary<string, object?> ParseArguments(string arguments)
  {
    if (string.IsNullOrWhiteSpace(arguments))
    {
      return [];
    }

    Dictionary<string, object?> parsed = [];
    using JsonDocument document = ParseOrEmpty(arguments);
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

  /// <summary>The document for <paramref name="arguments"/>, or an empty object document when the
  ///     body is not JSON at all: a caller reads no arguments rather than a thrown parse.</summary>
  private static JsonDocument ParseOrEmpty(string arguments)
  {
    try
    {
      return JsonDocument.Parse(arguments);
    }
    catch (JsonException)
    {
      return JsonDocument.Parse("{}");
    }
  }

  /// <summary>A JSON value as the CLR value the same JSON would deserialize to, so a tool argument
  ///     keeps its own type: an integer stays an integer and a string stays a string.</summary>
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
}
