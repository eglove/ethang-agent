using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>IWebSearchAccess fake returning a canned result and recording the last query and
///     count.</summary>
internal sealed class FakeWebSearchAccess(Result<WebSearchResponse> response) : IWebSearchAccess
{
  public string? LastQuery { get; private set; }

  public int LastMaxResults { get; private set; }

  public Task<Result<WebSearchResponse>> SearchAsync(string query, int maxResults, CancellationToken ct = default)
  {
    LastQuery = query;
    LastMaxResults = maxResults;
    return Task.FromResult(response);
  }
}
