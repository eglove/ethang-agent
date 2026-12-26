namespace eThangAgent.ToolDomain;

/// <summary>The results of one search and the engine that answered. <see cref="Provider"/> is
///     the engine that produced the results; <see cref="SkippedProviders"/> names each engine
///     tried before it and why it was passed over ("duckduckgo: rate-limited (HTTP 202)"), so
///     a fallback answer is never mistaken for a first-choice one.</summary>
public sealed record WebSearchResponse(
    string Provider,
    IReadOnlyList<WebSearchResult> Results,
    IReadOnlyList<string>? SkippedProviders = null)
{
  /// <summary>Never null: an absent list reads as empty.</summary>
  public IReadOnlyList<string> SkippedProviders { get; init; } = SkippedProviders ?? [];
}
