using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>Search access over the web. The implementation queries its engines in order and
///     fails over when one refuses (rate limit, block, transport failure); a search every
///     engine refused is a typed error naming each engine's reason, never an exception.</summary>
public interface IWebSearchAccess
{
  /// <summary>Searches for <paramref name="query"/> and returns at most
  ///     <paramref name="maxResults"/> results from the first engine that answers.</summary>
  Task<Result<WebSearchResponse>> SearchAsync(string query, int maxResults, CancellationToken ct = default);
}
