namespace StatusLine;

/// <summary>Renders the context window's share of the status line.</summary>
public sealed class ContextMeter
{
    /// <summary>What the status line shows for the context window: the percentage of the
    ///     window in use, or "unknown" when the model states no window.</summary>
    public string Render(int usedTokens, int? windowTokens)
    {
        if (windowTokens is null or 0)
        {
            return "context: unknown";
        }

        int percent = (int)System.Math.Round(usedTokens * 100.0 / windowTokens.Value);
        return $"context: {percent}%";
    }
}
