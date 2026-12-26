namespace eThangAgent.Web.ACL.Tests;

/// <summary>Failover contract of the search chain: the first engine that answers wins, a
///     refusal is recorded with its reason and the next engine is tried, every refusal is a
///     typed SearchFailed naming each engine, and maxResults truncates the winner's list.
///     </summary>
public class HttpWebSearchAccessTests
{
  private sealed class FakeEngine(string name, Func<Result<IReadOnlyList<WebSearchResult>>> respond) : ISearchEngine
  {
    public string Name => name;

    public Task<Result<IReadOnlyList<WebSearchResult>>> SearchAsync(HttpClient client, string query, CancellationToken ct) =>
        Task.FromResult(respond());
  }

  private static WebSearchResult Hit(string title) =>
      new(title, new Uri("https://example.org/" + title), "snippet");

  private static Result<IReadOnlyList<WebSearchResult>> Ok(params WebSearchResult[] results) =>
      Result.Success<IReadOnlyList<WebSearchResult>>(results);

  private static Result<IReadOnlyList<WebSearchResult>> Refused(string code, string message) =>
      Result.Failure<IReadOnlyList<WebSearchResult>>(new DomainError(code, message));

  [Fact]
  public async Task FirstEngineAnswers_ReturnsItsResultsAndNoSkipped()
  {
    using HttpWebSearchAccess access = new([
      new FakeEngine("duckduckgo", () => Ok(Hit("a"), Hit("b"))),
      new FakeEngine("bing", () => Ok(Hit("c"))),
    ]);

    Result<WebSearchResponse> result = await access.SearchAsync("q", 10, TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal("duckduckgo", result.Value.Provider);
    Assert.Equal(2, result.Value.Results.Count);
    Assert.Empty(result.Value.SkippedProviders);
  }

  [Fact]
  public async Task FirstRefuses_SecondAnswers_SkippedNamesTheFirstAndItsReason()
  {
    using HttpWebSearchAccess access = new([
      new FakeEngine("duckduckgo", () => Refused("RateLimited", "rate-limited (HTTP 202)")),
      new FakeEngine("bing", () => Ok(Hit("a"))),
    ]);

    Result<WebSearchResponse> result = await access.SearchAsync("q", 10, TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal("bing", result.Value.Provider);
    Assert.Equal(["duckduckgo: rate-limited (HTTP 202)"], result.Value.SkippedProviders);
  }

  [Fact]
  public async Task EveryEngineRefuses_ReturnsSearchFailedNamingEach()
  {
    using HttpWebSearchAccess access = new([
      new FakeEngine("duckduckgo", () => Refused("RateLimited", "rate-limited (HTTP 202)")),
      new FakeEngine("bing", () => Refused("HttpError", "HTTP 503 Service Unavailable")),
      new FakeEngine("brave", () => Refused("Captcha", "captcha challenge")),
    ]);

    Result<WebSearchResponse> result = await access.SearchAsync("q", 10, TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal("SearchFailed", result.Error.Code);
    Assert.Contains("duckduckgo: rate-limited (HTTP 202)", result.Error.Message, StringComparison.Ordinal);
    Assert.Contains("bing: HTTP 503 Service Unavailable", result.Error.Message, StringComparison.Ordinal);
    Assert.Contains("brave: captcha challenge", result.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public async Task MaxResults_TruncatesTheWinnersList()
  {
    using HttpWebSearchAccess access = new([
      new FakeEngine("duckduckgo", () => Ok(Hit("a"), Hit("b"), Hit("c"))),
    ]);

    Result<WebSearchResponse> result = await access.SearchAsync("q", 2, TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal(2, result.Value.Results.Count);
  }

  [Fact]
  public async Task EngineThatThrowsTransport_IsSkippedAndTheNextIsTried()
  {
    using HttpWebSearchAccess access = new([
      new FakeEngine("duckduckgo", () => throw new HttpRequestException("connection refused")),
      new FakeEngine("bing", () => Ok(Hit("a"))),
    ]);

    Result<WebSearchResponse> result = await access.SearchAsync("q", 10, TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal("bing", result.Value.Provider);
    Assert.Equal(["duckduckgo: connection refused"], result.Value.SkippedProviders);
  }
}
