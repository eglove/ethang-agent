using System.Text.Json;

namespace eThangAgent.Local.ACL;

/// <summary>The chat-completions wire's reasoning member: <c>reasoning_content</c> on the
///     assistant message, read from the answer and written back on the next request.
///     <para>THE ECHOABLE PAYLOAD IS THE STRING'S JSON TEXT: the wire carries reasoning as a
///     string member, so the JSON text of that value is what a message keeps and what the next
///     request reads back. A payload that is not a JSON string — a Responses reasoning item,
///     for instance — belongs to another wire and is not sent as <c>reasoning_content</c>.
///     </para></summary>
internal static class LocalReasoning
{
  /// <summary>The wire member name.</summary>
  public const string Member = "reasoning_content";

  /// <summary>The payload a message keeps for one reasoning text, or null when the server
  ///     returned none.</summary>
  /// <param name="reasoning">The reasoning text, or null.</param>
  public static string? Payload(string? reasoning)
      => string.IsNullOrEmpty(reasoning) ? null : JsonSerializer.Serialize(reasoning);

  /// <summary>The reasoning text a message's payload carries, or null when the payload is
  ///     absent, empty, or not a JSON string.</summary>
  /// <param name="payload">The message's reasoning payload, or null.</param>
  public static string? Text(string? payload)
  {
    if (string.IsNullOrEmpty(payload))
    {
      return null;
    }

    try
    {
      using JsonDocument document = JsonDocument.Parse(payload);
      return document.RootElement.ValueKind == JsonValueKind.String
          && document.RootElement.GetString() is { Length: > 0 } text
              ? text
              : null;
    }
    catch (JsonException)
    {
      return null;
    }
  }
}
