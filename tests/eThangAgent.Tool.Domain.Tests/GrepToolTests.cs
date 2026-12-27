using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>grep: regex content search over the workspace. One call answers "where does this
///     text appear" without reading the tree; the tool owns validation and the output contract,
///     the seam owns the walk.</summary>
public class GrepToolTests
{
  private static readonly string Root = Path.Combine(TestTempRoot.Root, "ethang-grep-tests-" + Guid.NewGuid().ToString("N"));

  private static IPathResolver Resolver => new WorkspacePathResolver(Root);

  private sealed class FakeSearch : IContentSearchAccess
  {
    public ContentSearchResult Outcome { get; set; } = new([], 0, false);

    public ContentRegexQuery? LastQuery { get; private set; }

    public string? LastRoot { get; private set; }

    public ContentSearchLimits? LastLimits { get; private set; }

    public Task<Result<ContentSearchResult>> SearchAsync(
        string root, string query, ContentSearchLimits limits, CancellationToken ct = default)
        => Task.FromResult(Result.Success(Outcome));

    public Task<Result<ContentSearchResult>> SearchRegexAsync(
        string root, ContentRegexQuery query, ContentSearchLimits limits, CancellationToken ct = default)
    {
      LastRoot = root;
      LastQuery = query;
      LastLimits = limits;
      return Task.FromResult(Result.Success(Outcome));
    }
  }

  private static Task<ToolResult> RunAsync(GrepTool tool, string json)
      => tool.ExecuteAsync(new RawToolInput("grep", json), TestContext.Current.CancellationToken);

  [Fact]
  public async Task Matches_RenderAsRelativePathLineExcerpt_WithCountAnnotation()
  {
    FakeSearch search = new()
    {
      Outcome = new ContentSearchResult(
          [new ContentMatch(Path.Combine(Root, "src", "App.cs"), 12, "var statusLine = 1;")], 7, false),
    };
    GrepTool tool = new(Resolver, search);

    ToolResult result = await RunAsync(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":30,\"pattern\":\"statusline\"}");

    Assert.False(result.IsError);
    Assert.Contains("[grep pattern 'statusline' -> 1 matches in 1 files, 7 files scanned]", result.Content, StringComparison.Ordinal);
    Assert.Contains(@"src\App.cs:12: var statusLine = 1;", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task NoMatches_SaysZero()
  {
    GrepTool tool = new(Resolver, new FakeSearch());

    ToolResult result = await RunAsync(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":30,\"pattern\":\"nothing\"}");

    Assert.False(result.IsError);
    Assert.Contains("[grep pattern 'nothing' -> 0 matches in 0 files, 0 files scanned]", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task TruncatedResult_WarnsAndSaysMoreExist()
  {
    FakeSearch search = new()
    {
      Outcome = new ContentSearchResult([new ContentMatch(Path.Combine(Root, "a.cs"), 1, "needle")], 1, IsTruncated: true),
    };
    GrepTool tool = new(Resolver, search);

    ToolResult result = await RunAsync(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":30,\"pattern\":\"needle\",\"maxResults\":1}");

    Assert.False(result.IsError);
    Assert.Contains("[warning] showing 1 matches and more exist", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task MissingPattern_StrictError()
  {
    GrepTool tool = new(Resolver, new FakeSearch());

    ToolResult result = await RunAsync(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":30}");

    Assert.True(result.IsError);
    Assert.Contains("Error [InvalidParameter]", result.Content, StringComparison.Ordinal);
    Assert.Contains("'pattern' is required", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task InvalidRegex_IsRefusedWithTheEnginesMessage()
  {
    GrepTool tool = new(Resolver, new FakeSearch());

    ToolResult result = await RunAsync(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":30,\"pattern\":\"(unclosed\"}");

    Assert.True(result.IsError);
    Assert.Contains("Error [InvalidParameter]", result.Content, StringComparison.Ordinal);
    Assert.Contains("not a valid regular expression", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task UnknownParameter_IsRefused()
  {
    GrepTool tool = new(Resolver, new FakeSearch());

    ToolResult result = await RunAsync(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":30,\"pattern\":\"x\",\"glob\":\"*.cs\"}");

    Assert.True(result.IsError);
    Assert.Contains("Error [UnknownParameter]", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task CaseSensitiveNonBoolean_IsRefused()
  {
    GrepTool tool = new(Resolver, new FakeSearch());

    ToolResult result = await RunAsync(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":30,\"pattern\":\"x\",\"caseSensitive\":\"yes\"}");

    Assert.True(result.IsError);
    Assert.Contains("'caseSensitive' must be true or false", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Pattern_IsCaseInsensitiveByDefault_AndCaseSensitiveOnRequest()
  {
    FakeSearch search = new();
    GrepTool tool = new(Resolver, search);

    _ = await RunAsync(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":30,\"pattern\":\"x\"}");
    Assert.True(search.LastQuery!.Pattern.Options.HasFlag(System.Text.RegularExpressions.RegexOptions.IgnoreCase));

    _ = await RunAsync(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":30,\"pattern\":\"x\",\"caseSensitive\":true}");
    Assert.False(search.LastQuery.Pattern.Options.HasFlag(System.Text.RegularExpressions.RegexOptions.IgnoreCase));
  }

  [Fact]
  public async Task Include_IsPassedToTheSeam()
  {
    FakeSearch search = new();
    GrepTool tool = new(Resolver, search);

    _ = await RunAsync(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":30,\"pattern\":\"x\",\"include\":\"*.cs\"}");

    Assert.Equal("*.cs", search.LastQuery!.IncludeFileName);
  }

  [Fact]
  public async Task RespectGitignore_DefaultsTrue_AndCanBeTurnedOff()
  {
    FakeSearch search = new();
    GrepTool tool = new(Resolver, search);

    _ = await RunAsync(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":30,\"pattern\":\"x\"}");
    Assert.True(search.LastQuery!.RespectGitignore);

    _ = await RunAsync(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":30,\"pattern\":\"x\",\"respectGitignore\":false}");
    Assert.False(search.LastQuery.RespectGitignore);
  }

  [Fact]
  public async Task Subdirectory_ScopesTheSearchRoot()
  {
    FakeSearch search = new();
    GrepTool tool = new(Resolver, search);

    _ = await RunAsync(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":30,\"pattern\":\"x\",\"path\":\"src\"}");

    Assert.Equal(Path.Combine(Root, "src"), search.LastRoot);
  }

  [Fact]
  public async Task OutsideWorkspacePath_Refused()
  {
    GrepTool tool = new(Resolver, new FakeSearch());

    ToolResult result = await RunAsync(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":30,\"pattern\":\"x\",\"path\":\"..\\\\..\\\\Windows\"}");

    Assert.True(result.IsError);
    Assert.Contains("Error [PathOutsideWorkspace]", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task MaxResults_IsPassedToTheSeamAsTheMatchLimit()
  {
    FakeSearch search = new();
    GrepTool tool = new(Resolver, search);

    _ = await RunAsync(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":30,\"pattern\":\"x\",\"maxResults\":25}");

    Assert.Equal(25, search.LastLimits!.MaxMatches);
  }

  [Fact]
  public void RootedAt_ReRootsTheResolver()
  {
    GrepTool tool = new(Resolver, new FakeSearch());
    ITool rooted = tool.RootedAt(@"C:\anchor");

    Assert.Equal("grep", rooted.Definition.Name);
  }

  [Fact]
  public void Definition_DeclaresStrictContract()
  {
    GrepTool tool = new(Resolver, new FakeSearch());

    Assert.Equal("grep", tool.Definition.Name);
    Assert.Contains("pattern", tool.Definition.Description, StringComparison.Ordinal);
    Assert.Contains("respectGitignore", tool.Definition.Description, StringComparison.Ordinal);
  }
}
