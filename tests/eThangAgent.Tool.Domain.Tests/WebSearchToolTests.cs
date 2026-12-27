using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>Behavioral contract of the web_search tool against a fake IWebSearchAccess: the
///     annotation line, the numbered result blocks, the fallback note, the zero-result
///     message, and typed error surfacing.</summary>
public class WebSearchToolTests
{
  private static Task<ToolResult> Call(WebSearchTool tool, string json) =>
      tool.ExecuteAsync(new RawToolInput("web_search", json), ct: TestContext.Current.CancellationToken);

  private static WebSearchResponse Response(string provider, params WebSearchResult[] results) =>
      new(provider, results);

  private static WebSearchResult Hit(string title, string url, string snippet) =>
      new(title, new Uri(url), snippet);

  [Fact]
  public async Task Results_RenderAnnotationAndNumberedBlocks()
  {
    FakeWebSearchAccess fake = new(Result.Success(Response("duckduckgo",
        Hit("Section 56", "https://indiankanoon.org/doc/165976746/", "Guidelines for assessment."),
        Hit("India Code", "https://indiacode.nic.in/act", "The Act text."))));
    ToolResult result = await Call(new WebSearchTool(fake), /*lang=json,strict*/ "{\"query\":\"RPwD Act 2016\",\"timeoutSeconds\":30}");

    Assert.False(result.IsError);
    Assert.Equal(
        """
        [web-search "RPwD Act 2016" — duckduckgo, 2 results]
        1. Section 56
           https://indiankanoon.org/doc/165976746/
           Guidelines for assessment.
        2. India Code
           https://indiacode.nic.in/act
           The Act text.
        """,
        result.Content);
  }

  [Fact]
  public async Task Fallback_NamesTheSkippedEngineAndReason()
  {
    WebSearchResponse response = new("bing",
        [Hit("Section 56", "https://indiankanoon.org/doc/165976746/", "snippet")],
        ["duckduckgo: rate-limited (HTTP 202)"]);
    ToolResult result = await Call(new WebSearchTool(new FakeWebSearchAccess(Result.Success(response))),
        /*lang=json,strict*/ "{\"query\":\"RPwD Act 2016\",\"timeoutSeconds\":30}");

    Assert.False(result.IsError);
    Assert.StartsWith("[web-search \"RPwD Act 2016\" — bing (duckduckgo: rate-limited (HTTP 202)), 1 results]", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task EmptySnippet_OmitsTheSnippetLine()
  {
    FakeWebSearchAccess fake = new(Result.Success(Response("brave", Hit("Title", "https://example.com/", string.Empty))));
    ToolResult result = await Call(new WebSearchTool(fake), /*lang=json,strict*/ "{\"query\":\"x\",\"timeoutSeconds\":30}");

    Assert.Equal(
        """
        [web-search "x" — brave, 1 results]
        1. Title
           https://example.com/
        """,
        result.Content);
  }

  [Fact]
  public async Task ZeroResults_SaysSo()
  {
    FakeWebSearchAccess fake = new(Result.Success(Response("duckduckgo")));
    ToolResult result = await Call(new WebSearchTool(fake), /*lang=json,strict*/ "{\"query\":\"x\",\"timeoutSeconds\":30}");

    Assert.False(result.IsError);
    Assert.Equal(
        "[web-search \"x\" — duckduckgo, 0 results]\nThe engine returned no results for this query.",
        result.Content);
  }

  [Fact]
  public async Task SearchFailure_SurfacesTheError()
  {
    FakeWebSearchAccess fake = new(Result.Failure<WebSearchResponse>(new DomainError("SearchFailed",
        "every search engine failed: duckduckgo: rate-limited (HTTP 202); bing: HTTP 503")));
    ToolResult result = await Call(new WebSearchTool(fake), /*lang=json,strict*/ "{\"query\":\"x\",\"timeoutSeconds\":30}");

    Assert.True(result.IsError);
    Assert.StartsWith("Error [SearchFailed]: every search engine failed", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task MaxResults_ReachesTheAccess()
  {
    FakeWebSearchAccess fake = new(Result.Success(Response("duckduckgo")));
    _ = await Call(new WebSearchTool(fake), /*lang=json,strict*/ "{\"query\":\"x\",\"maxResults\":7,\"timeoutSeconds\":30}");

    Assert.Equal(7, fake.LastMaxResults);
    Assert.Equal("x", fake.LastQuery);
  }

  [Fact]
  public async Task MissingTimeout_RejectedAtDispatch()
  {
    FakeWebSearchAccess fake = new(Result.Success(Response("duckduckgo")));
    ToolResult result = await Call(new WebSearchTool(fake), /*lang=json,strict*/ "{\"query\":\"x\"}");

    Assert.True(result.IsError);
    Assert.Contains("Error [MissingParameter]", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task UnknownParameter_Rejected()
  {
    FakeWebSearchAccess fake = new(Result.Success(Response("duckduckgo")));
    ToolResult result = await Call(new WebSearchTool(fake), /*lang=json,strict*/ "{\"query\":\"x\",\"timeoutSeconds\":30,\"depth\":2}");

    Assert.True(result.IsError);
    Assert.Contains("Unknown parameter", result.Content, StringComparison.Ordinal);
  }
}
