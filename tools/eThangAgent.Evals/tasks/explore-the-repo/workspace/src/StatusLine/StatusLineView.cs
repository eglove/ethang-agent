namespace StatusLine;

/// <summary>Draws the session's status line: the session id, then the context meter's text.</summary>
public sealed class StatusLineView(ContextMeter meter)
{
    private readonly ContextMeter _meter = meter;

    /// <summary>Composes the whole line from its parts.</summary>
    public string Compose(string sessionId, int usedTokens, int? windowTokens)
        => $"{sessionId} | {_meter.Render(usedTokens, windowTokens)}";
}
