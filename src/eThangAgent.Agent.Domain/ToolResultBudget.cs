using System.Globalization;
using System.Text;
using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain;

/// <summary>The model-facing size budget for one tool result. A result whose text is at most
///     the limit is returned as the instance it arrived as; a larger one is replaced by an error
///     result naming the size, the limit and the narrowing moves, so the model reads a refusal
///     instead of a payload it cannot use.
///     <para>THE LIMIT IS A QUARTER OF THE MODEL'S CONTEXT WINDOW, capped at
///     <see cref="MaxBytes"/>. A flat byte ceiling cannot protect a small window: two mebibytes
///     of text is roughly half a million tokens, more than the whole window of most models, so a
///     result admitted under a flat ceiling can still overflow the next request. When the window
///     is unknown the flat ceiling is the only bound available and it applies alone.</para>
///     <para>Only text is measured: attached images never count against the budget.</para></summary>
public static class ToolResultBudget
{
  /// <summary>Largest tool-result text, in UTF-8 bytes, that enters the conversation when the
  ///     model's context window is unknown, and the ceiling when it is known.</summary>
  public const int MaxBytes = 2_097_152;

  /// <summary>Bytes of text one token is estimated to occupy when sizing a result against the
  ///     context window.</summary>
  public const int BytesPerToken = 4;

  /// <summary>The share of the context window one tool result may occupy.</summary>
  public const int WindowFraction = 4;

  /// <summary>Verbatim prefix of the error result that replaces an over-budget result.</summary>
  public const string RefusalPrefix = "Error [ToolResultTooLarge]: ";

  /// <summary>The largest tool-result text, in UTF-8 bytes, that may enter the conversation for
  ///     a model with <paramref name="contextWindowTokens"/> tokens of context: a quarter of the
  ///     window at <see cref="BytesPerToken"/> bytes per token, capped at
  ///     <see cref="MaxBytes"/>. An unknown or non-positive window yields the cap alone.</summary>
  /// <param name="contextWindowTokens">The serving model's context window in tokens, or null.</param>
  public static int LimitBytes(int? contextWindowTokens)
  {
    if (contextWindowTokens is not { } window || window <= 0)
    {
      return MaxBytes;
    }

    long relative = (long)(window / WindowFraction) * BytesPerToken;
    return (int)Math.Min(MaxBytes, relative);
  }

  /// <summary>The result itself when its text is within the budget; otherwise an error
  ///     result whose content is <see cref="Refusal"/> for that result's byte count. The
  ///     replacement keeps the tool's display title and carries none of its images or cost.</summary>
  /// <param name="result">The tool result to admit or refuse.</param>
  /// <param name="contextWindowTokens">The serving model's context window in tokens, or null
  ///     when it is unknown.</param>
  public static ToolResult Apply(ToolResult result, int? contextWindowTokens = null)
  {
    ArgumentNullException.ThrowIfNull(result);
    string content = result.Content ?? string.Empty;
    int bytes = Encoding.UTF8.GetByteCount(content);
    int limit = LimitBytes(contextWindowTokens);
    return bytes <= limit
        ? result
        : new ToolResult(Refusal(bytes, limit, contextWindowTokens), true, result.Title);
  }

  /// <summary>The refusal text for a result of <paramref name="bytes"/> UTF-8 bytes: it names
  ///     the size, the limit, and the narrowing moves — a line range for a read, a LIMIT or fewer
  ///     columns for a query, a search instead of a listing.</summary>
  private static string Refusal(int bytes, int limit, int? contextWindowTokens)
  {
    ArgumentOutOfRangeException.ThrowIfNegative(bytes);
    string window = contextWindowTokens is { } tokens && tokens > 0
        ? " (a quarter of the model's " + tokens.ToString(CultureInfo.InvariantCulture) + "-token context window)"
        : string.Empty;
    return RefusalPrefix + bytes.ToString(CultureInfo.InvariantCulture)
        + " UTF-8 bytes of text, over the "
        + limit.ToString(CultureInfo.InvariantCulture)
        + "-byte limit for one tool result" + window + ". Narrow the call and run it again: read a line"
        + " range instead of the whole file, a query with a LIMIT or fewer columns, or a name or"
        + " content search instead of a whole-tree listing.";
  }
}
