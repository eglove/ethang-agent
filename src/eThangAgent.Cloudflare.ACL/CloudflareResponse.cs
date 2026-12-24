using System.Text.Json;
using eThangAgent.ModelDomain;

namespace eThangAgent.Cloudflare.ACL;

/// <summary>Translates one Cloudflare chat result into the harness's response value.
///     <para>THE DOCUMENTED SHAPE IS <c>{response, usage, tool_calls}</c>: the answer text under
///     <c>response</c>, the token counts under <c>usage</c>, and each tool call as
///     <c>{name, arguments}</c> with the arguments as an OBJECT and no id at all. A call is
///     therefore named by its position, because the wire gives nothing else to carry, and its
///     arguments are serialized to the JSON text the harness's tool dispatch reads.</para>
///     <para>A CALL WITH NO ARGUMENTS IS AN EMPTY OBJECT, not an absent one: the harness's tool
///     parser reads <c>{}</c> as 'no arguments supplied', which is what the model said.</para>
///     <para>NO USAGE REPORTED IS NULL, NEVER ZERO: a response that reported no token counts
///     said nothing about what it cost.</para></summary>
internal static class CloudflareResponse
{
  /// <summary>The response a result object describes.
  ///     <para>A RESULT THAT NAMES TOOL CALLS FINISHES AS ToolCalls, because the loop must
  ///     dispatch them; otherwise the result's own <c>finish_reason</c> decides, and a result
  ///     that states none is a completed turn.</para></summary>
  /// <param name="result">The response's <c>result</c> object.</param>
  public static ModelResponse Read(JsonElement result)
  {
    List<ToolCallRequest> calls = ToolCalls(result);
    return new ModelResponse(
        Text(result),
        calls,
        calls.Count > 0 ? FinishReason.ToolCalls : Finish(result),
        Usage(result))
    {
      ServedModelId = ServedModel(result),
      Reasoning = Reasoning(result),
    };
  }

  /// <summary>The answer text: the result's own <c>response</c> member, or the first choice's
  ///     message content when the result carries the chat-completion shape instead.</summary>
  /// <param name="result">The response's result object.</param>
  private static string? Text(JsonElement result)
      => NonEmpty(result, "response") ?? NonEmpty(Message(result), "content");

  /// <summary>The reasoning text the answer carried, or null when it carried none.
  ///     <para>BOTH WIRE NAMES ARE READ: a server states the trace under
  ///     <c>reasoning_content</c> or under <c>reasoning</c>.</para></summary>
  /// <param name="result">The response's result object.</param>
  private static string? Reasoning(JsonElement result)
      => NonEmpty(Message(result), "reasoning_content") ?? NonEmpty(Message(result), "reasoning");

  /// <summary>The first choice's message element, or default when the result states none.
  /// </summary>
  /// <param name="result">The response's result object.</param>
  private static JsonElement Message(JsonElement result)
      => result.ValueKind == JsonValueKind.Object
          && result.TryGetProperty("choices", out JsonElement choices)
          && choices.ValueKind == JsonValueKind.Array
          && choices.GetArrayLength() > 0
          && choices[0].ValueKind == JsonValueKind.Object
          && choices[0].TryGetProperty("message", out JsonElement message)
              ? message
              : default;

  /// <summary>One string member of an element, or null when it is absent or empty.</summary>
  /// <param name="element">The element.</param>
  /// <param name="member">The member name.</param>
  private static string? NonEmpty(JsonElement element, string member)
      => element.ValueKind == JsonValueKind.Object
          && element.TryGetProperty(member, out JsonElement value)
          && value.ValueKind == JsonValueKind.String
          && value.GetString() is { Length: > 0 } text
              ? text
              : null;

  /// <summary>Every tool call the model requested, in the order it requested them.
  ///     <para>A CALL THAT NAMES NO TOOL IS DROPPED: a call with an empty name cannot be
  ///     dispatched, and returning it would fail the turn on a call the model never made.
  ///     </para></summary>
  /// <param name="result">The response's result object.</param>
  private static List<ToolCallRequest> ToolCalls(JsonElement result)
  {
    if (result.ValueKind != JsonValueKind.Object
        || !result.TryGetProperty("tool_calls", out JsonElement calls)
        || calls.ValueKind != JsonValueKind.Array)
    {
      return [];
    }

    List<ToolCallRequest> requests = [];
    foreach (JsonElement call in calls.EnumerateArray())
    {
      if (Name(call) is { Length: > 0 } name)
      {
        requests.Add(new ToolCallRequest(
            $"cloudflare-tool-{requests.Count}",
            name,
            Arguments(call)));
      }
    }

    return requests;
  }

  /// <summary>The tool name a call states, or null when it states none.</summary>
  /// <param name="call">One element of the result's <c>tool_calls</c> array.</param>
  private static string? Name(JsonElement call)
      => call.ValueKind == JsonValueKind.Object
          && call.TryGetProperty("name", out JsonElement name)
          && name.ValueKind == JsonValueKind.String
              ? name.GetString()
              : null;

  /// <summary>The call's arguments as the JSON text the harness's tool dispatch reads: an object
  ///     is serialized, a string is taken as it arrived, and a call that states none is the empty
  ///     object.</summary>
  /// <param name="call">One element of the result's <c>tool_calls</c> array.</param>
  private static string Arguments(JsonElement call)
      => call.ValueKind == JsonValueKind.Object
          && call.TryGetProperty("arguments", out JsonElement arguments)
              ? ArgumentText(arguments)
              : "{}";

  /// <summary>The argument text one value contributes: an object is serialized, a non-empty
  ///     string is taken as it arrived, and anything else is the empty object.</summary>
  /// <param name="arguments">The argument value.</param>
  private static string ArgumentText(JsonElement arguments)
      => arguments.ValueKind == JsonValueKind.Object
          ? arguments.GetRawText()
          : TextOrEmptyObject(arguments);

  /// <summary>A string value taken as it arrived, or the empty object for anything else.
  ///     </summary>
  /// <param name="arguments">The argument value.</param>
  private static string TextOrEmptyObject(JsonElement arguments)
      => arguments.ValueKind == JsonValueKind.String
          && arguments.GetString() is { Length: > 0 } text
              ? text
              : "{}";

  /// <summary>The token counts the result reports, or null when it reports none.</summary>
  /// <param name="result">The response's result object.</param>
  private static TokenUsage? Usage(JsonElement result)
      => result.ValueKind == JsonValueKind.Object
          && result.TryGetProperty("usage", out JsonElement usage)
          && usage.ValueKind == JsonValueKind.Object
              ? CloudflareUsage.Read(usage)
              : null;

  /// <summary>The finish reason the result states, or a completed turn when it states none.
  ///     <para>THE RESULT'S OWN MEMBER FIRST, then the first choice's: the chat-completion
  ///     shape states it per choice.</para></summary>
  /// <param name="result">The response's result object.</param>
  private static FinishReason Finish(JsonElement result)
      => result.ValueKind == JsonValueKind.Object
          && result.TryGetProperty("finish_reason", out JsonElement reason)
          && reason.ValueKind == JsonValueKind.String
              ? CloudflareFinishReason.Of(reason.GetString())
              : ChoiceFinish(result);

  /// <summary>The first choice's finish reason, or a completed turn when it states none.
  /// </summary>
  /// <param name="result">The response's result object.</param>
  private static FinishReason ChoiceFinish(JsonElement result)
      => result.ValueKind == JsonValueKind.Object
          && result.TryGetProperty("choices", out JsonElement choices)
          && choices.ValueKind == JsonValueKind.Array
          && choices.GetArrayLength() > 0
          && choices[0].ValueKind == JsonValueKind.Object
          && choices[0].TryGetProperty("finish_reason", out JsonElement reason)
          && reason.ValueKind == JsonValueKind.String
              ? CloudflareFinishReason.Of(reason.GetString())
              : FinishReason.Stop;

  /// <summary>The model the result reports as having served it, or null when it names none.
  ///     </summary>
  /// <param name="result">The response's result object.</param>
  private static string? ServedModel(JsonElement result)
      => result.ValueKind == JsonValueKind.Object
          && result.TryGetProperty("model", out JsonElement model)
          && model.ValueKind == JsonValueKind.String
          && model.GetString() is { Length: > 0 } served
              ? served
              : null;
}
