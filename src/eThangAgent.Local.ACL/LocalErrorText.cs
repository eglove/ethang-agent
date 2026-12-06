using System.Text.Json;

namespace eThangAgent.Local.ACL;

/// <summary>Reads a local server's own refusal text out of a failed response body.
///     <para>TWO SHAPES ARE READ because two servers answer in two shapes: the OpenAI-compatible
///     envelope nests the message under <c>error</c>, and a server reporting a load failure
///     states a bare string there.</para>
///     <para>A BODY THAT NAMES NOTHING IS AN EMPTY STRING, never the raw body. The failure
///     message already carries the status, and quoting a whole HTML error page into it would
///     bury the one fact that matters.</para></summary>
internal static class LocalErrorText
{
  /// <summary>The server's own message, or an empty string when the body names none.</summary>
  /// <param name="body">The failed response's body.</param>
  public static string Of(string body)
  {
    if (string.IsNullOrWhiteSpace(body))
    {
      return string.Empty;
    }

    try
    {
      using JsonDocument document = JsonDocument.Parse(body);
      return document.RootElement.ValueKind == JsonValueKind.Object
          && document.RootElement.TryGetProperty("error", out JsonElement error)
              ? Message(error)
              : string.Empty;
    }
    catch (JsonException)
    {
      return string.Empty;
    }
  }

  /// <summary>The text one <c>error</c> member carries: the string itself, or the message it
  ///     nests.</summary>
  /// <param name="error">The error member.</param>
  private static string Message(JsonElement error)
      => error.ValueKind == JsonValueKind.String
          ? error.GetString() ?? string.Empty
          : Nested(error);

  /// <summary>The message an error object nests, or an empty string when it nests none.
  ///     </summary>
  /// <param name="error">The error member.</param>
  private static string Nested(JsonElement error)
      => error.ValueKind == JsonValueKind.Object
          && error.TryGetProperty("message", out JsonElement message)
          && message.ValueKind == JsonValueKind.String
              ? message.GetString() ?? string.Empty
              : string.Empty;
}
