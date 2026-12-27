using System.Globalization;
using System.Text.Json;
using CsCheck;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>Property tests for the grep surface: arbitrary argument text never throws through
///     the tool, every refusal is a well-formed error result, and every accepted pattern is a
///     compiled regular expression the seam receives.</summary>
[Trait("Category", "Property")]
public class GrepToolPropertyTests
{
  private static readonly string Root = Path.Combine(TestTempRoot.Root, "ethang-grep-prop-" + Guid.NewGuid().ToString("N"));

  private static readonly Gen<string> GenText = Gen.String[Gen.Char['a', 'z'], 0, 8];

  private static readonly Gen<string> GenArgument = Gen.OneOf(
      Gen.Const("null"),
      Gen.Const("true"),
      Gen.Const("false"),
      Gen.Int[-1000, 1000].Select(v => v.ToString(CultureInfo.InvariantCulture)),
      GenText.Select(s => JsonSerializer.Serialize(s)),
      Gen.Const("["),
      Gen.Const("(unclosed"));

  private static readonly Gen<string> GenJson =
      from pattern in GenArgument
      from include in GenArgument
      from caseSensitive in GenArgument
      from respectGitignore in GenArgument
      from maxResults in GenArgument
      select $"{{\"timeoutSeconds\":30,\"pattern\":{pattern},\"include\":{include},\"caseSensitive\":{caseSensitive},\"respectGitignore\":{respectGitignore},\"maxResults\":{maxResults}}}";

  private sealed class RecordingSearch : IContentSearchAccess
  {
    public ContentRegexQuery? LastQuery { get; private set; }

    public Task<Result<ContentSearchResult>> SearchAsync(
        string root, string query, ContentSearchLimits limits, CancellationToken ct = default)
        => Task.FromResult(Result.Success(new ContentSearchResult([], 0, false)));

    public Task<Result<ContentSearchResult>> SearchRegexAsync(
        string root, ContentRegexQuery query, ContentSearchLimits limits, CancellationToken ct = default)
    {
      LastQuery = query;
      return Task.FromResult(Result.Success(new ContentSearchResult([], 0, false)));
    }
  }

  [Fact]
  public void ExecuteAsync_ArbitraryArguments_NeverThrows_AndRefusalsAreWellFormed()
  {
    IPathResolver resolver = new WorkspacePathResolver(Root);
    Gen.OneOf(GenJson, Gen.String).Sample(json =>
    {
      GrepTool tool = new(resolver, new RecordingSearch());
      ToolResult result = tool.ExecuteAsync(new RawToolInput("grep", json), TestContext.Current.CancellationToken)
          .GetAwaiter().GetResult();
      Assert.NotNull(result.Content);
      if (result.IsError)
      {
        Assert.StartsWith("Error [", result.Content, StringComparison.Ordinal);
      }
    });
  }

  [Fact]
  public void ExecuteAsync_AcceptedPattern_ReachesTheSeamAsACompiledRegex()
  {
    IPathResolver resolver = new WorkspacePathResolver(Root);
    GenJson.Sample(json =>
    {
      RecordingSearch search = new();
      GrepTool tool = new(resolver, search);
      ToolResult result = tool.ExecuteAsync(new RawToolInput("grep", json), TestContext.Current.CancellationToken)
          .GetAwaiter().GetResult();
      if (!result.IsError)
      {
        Assert.NotNull(search.LastQuery);
      }
    });
  }
}
