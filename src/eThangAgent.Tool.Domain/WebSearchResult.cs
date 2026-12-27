namespace eThangAgent.ToolDomain;

/// <summary>One search result: the title the engine printed, the destination URL, and the
///     snippet text (empty when the engine printed none).</summary>
public sealed record WebSearchResult(string Title, Uri Url, string Snippet);
