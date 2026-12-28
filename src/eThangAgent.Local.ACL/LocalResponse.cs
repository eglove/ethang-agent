using System.Text.Json;
using eThangAgent.ModelDomain;

namespace eThangAgent.Local.ACL;

/// <summary>Reads one chat-completions response body into the harness's response.
///     <para>THE OPENAI-COMPATIBLE SHAPE, WITH THE LOCAL SERVER'S ADDITIONS: content, tool calls,
///     a finish reason and usage are the wire's; <c>reasoning_content</c> is what a reasoning
///     model on a local server reports. It stays out of the content the model reads back, and it
///     is kept as the message's reasoning payload so the next request can echo it.</para>
///     <para>A BODY THAT CANNOT BE READ IS A NAMED FAILURE, never an empty successful response:
///     a turn that reported success with no content would look like a model that said
///     nothing.</para></summary>
internal static class LocalResponse
{
  /// <summary>The response one body describes.</summary>
  /// <param name="body">The response body.</param>
  public static ModelResponse Read(JsonElement body)
  {
    JsonElement choice = body.TryGetProperty("choices", out JsonElement choices)
        && choices.ValueKind == JsonValueKind.Array
        && choices.GetArrayLength() > 0
            ? choices[0]
            : default;
    JsonElement message = choice.ValueKind == JsonValueKind.Object
        && choice.TryGetProperty("message", out JsonElement stated)
            ? stated
            : default;

    string? reasoning = StringMember(message, LocalReasoning.Member);
    return new ModelResponse(
        Content(message),
        ToolCalls(message),
        Finish(choice),
        Usage(body))
    {
      Reasoning = reasoning,
      ReasoningItemJson = LocalReasoning.Payload(reasoning),
      ServedModelId = StringMember(body, "model"),
    };
  }

  /// <summary>The assistant text, or null when the model returned only tool calls.</summary>
  /// <param name="message">The response's message element.</param>
  private static string? Content(JsonElement message)
  {
    string? text = StringMember(message, "content");
    return string.IsNullOrEmpty(text) ? null : text;
  }

  /// <summary>The tool calls the model asked for, in the order it named them.</summary>
  /// <param name="message">The response's message element.</param>
  private static List<ToolCallRequest> ToolCalls(JsonElement message)
      => message.ValueKind == JsonValueKind.Object
          && message.TryGetProperty("tool_calls", out JsonElement stated)
          && stated.ValueKind == JsonValueKind.Array
              ? [.. stated.EnumerateArray().Select(ToolCall).OfType<ToolCallRequest>()]
              : [];

  /// <summary>One tool call, or null when the element is not a call this build can send.
  ///     </summary>
  /// <param name="call">One element of the tool_calls array.</param>
  private static ToolCallRequest? ToolCall(JsonElement call)
      => call.ValueKind == JsonValueKind.Object
          && call.TryGetProperty("function", out JsonElement function)
          && StringMember(function, "name") is { Length: > 0 } name
              ? new ToolCallRequest(
                  StringMember(call, "id") ?? string.Empty,
                  name,
                  StringMember(function, "arguments") ?? "{}")
              : null;

  /// <summary>The token accounting one element reports, or null when it reports none.
  ///     <para>A STREAM CARRIES IT ON A CHUNK OF ITS OWN, so the reader asks the chunk rather
  ///     than a choice.</para></summary>
  /// <param name="element">The element that may carry a usage member.</param>
  internal static TokenUsage? UsageOf(JsonElement element) => Usage(element);

  /// <summary>The token accounting the server reported, or null when it reported none.
  ///     <para>A COUNT THE SERVER OMITTED STAYS NULL, never zero: a server reporting no
  ///     reasoning tokens states a different fact from one reporting zero of them.</para>
  ///     </summary>
  /// <param name="body">The response body.</param>
  private static TokenUsage? Usage(JsonElement body)
      => body.TryGetProperty("usage", out JsonElement usage)
          && usage.ValueKind == JsonValueKind.Object
              ? new TokenUsage(
                  Integer(usage, "prompt_tokens"),
                  Integer(usage, "completion_tokens"),
                  CachedInputTokens: NestedInteger(usage, "prompt_tokens_details",
                      "cached_tokens"),
                  ReasoningTokens: NestedInteger(usage, "completion_tokens_details",
                      "reasoning_tokens"))
              : null;

  /// <summary>Why the response ended, read from the choice.</summary>
  /// <param name="choice">The response's first choice.</param>
  private static FinishReason Finish(JsonElement choice)
      => choice.ValueKind == JsonValueKind.Object
          ? LocalFinishReason.Of(StringMember(choice, "finish_reason"))
          : FinishReason.Unknown;

  /// <summary>A string member's value, or null when the element states none.</summary>
  /// <param name="element">The element.</param>
  /// <param name="name">The member name.</param>
  private static string? StringMember(JsonElement element, string name)
      => element.ValueKind == JsonValueKind.Object
          && element.TryGetProperty(name, out JsonElement value)
          && value.ValueKind == JsonValueKind.String
              ? value.GetString()
              : null;

  /// <summary>An integer member's value, or zero when the element states none. The usage
  ///     counts are reported together or not at all, so an absent one reads as nothing
  ///     billed.</summary>
  /// <param name="element">The element.</param>
  /// <param name="name">The member name.</param>
  private static int Integer(JsonElement element, string name)
      => element.ValueKind == JsonValueKind.Object
          && element.TryGetProperty(name, out JsonElement value)
          && value.ValueKind == JsonValueKind.Number
          && value.TryGetInt32(out int stated)
              ? stated
              : 0;

  /// <summary>An integer nested one object deep, or null when either level states none.
  ///     </summary>
  /// <param name="element">The outer element.</param>
  /// <param name="outer">The outer member name.</param>
  /// <param name="inner">The inner member name.</param>
  private static int? NestedInteger(JsonElement element, string outer, string inner)
      => element.TryGetProperty(outer, out JsonElement nested)
          && nested.ValueKind == JsonValueKind.Object
          && nested.TryGetProperty(inner, out JsonElement value)
          && value.ValueKind == JsonValueKind.Number
          && value.TryGetInt32(out int stated)
              ? stated
              : null;
}
