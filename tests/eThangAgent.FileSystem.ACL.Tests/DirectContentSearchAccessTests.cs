using System.Text.RegularExpressions;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.FileSystem.ACL.Tests;

/// <summary>Integration: the real DirectContentSearchAccess over real files — line matching,
///     exclusion pruning, the binary skip, and the caps.</summary>
public sealed partial class DirectContentSearchAccessTests : IDisposable
{
  private readonly string _root = Path.Combine(TestTempRoot.Root, "ethang-dcsa-" + Guid.NewGuid().ToString("N"));

  public DirectContentSearchAccessTests() => _ = Directory.CreateDirectory(_root);

  public void Dispose()
  {
    try
    {
      Directory.Delete(_root, true);
    }
    catch (IOException)
    {
      // best-effort temp cleanup
    }
    catch (UnauthorizedAccessException)
    {
      // best-effort temp cleanup
    }

    GC.SuppressFinalize(this);
  }

  private static CancellationToken Ct => TestContext.Current.CancellationToken;

  [GeneratedRegex("statusline\\w*", RegexOptions.IgnoreCase)]
  private static partial Regex StatusLinePattern();

  [GeneratedRegex("StatusLine")]
  private static partial Regex ExactStatusLine();

  [GeneratedRegex("needle")]
  private static partial Regex Needle();

  [Fact]
  public async Task FindsMatchingLines_WithOneBasedLineNumbers()
  {
    _ = Directory.CreateDirectory(Path.Combine(_root, "src"));
    await File.WriteAllTextAsync(
        Path.Combine(_root, "src", "App.cs"),
        "first line\nvar needle = 1;\nlast line\n",
        Ct);

    DirectContentSearchAccess search = new();
    Result<ContentSearchResult> result = await search.SearchAsync(_root, "needle", ContentSearchLimits.Default, Ct);

    Assert.True(result.IsSuccess);
    ContentMatch match = Assert.Single(result.Value.Matches);
    Assert.Equal(2, match.Line);
    Assert.Equal("var needle = 1;", match.Text);
    Assert.EndsWith("App.cs", match.Path, StringComparison.Ordinal);
    Assert.Equal(1, result.Value.FilesScanned);
    Assert.False(result.Value.IsTruncated);
  }

  [Fact]
  public async Task Match_IsCaseInsensitive()
  {
    await File.WriteAllTextAsync(Path.Combine(_root, "notes.txt"), "The NEEDLE is here\n", Ct);

    DirectContentSearchAccess search = new();
    Result<ContentSearchResult> result = await search.SearchAsync(_root, "needle", ContentSearchLimits.Default, Ct);

    Assert.True(result.IsSuccess);
    _ = Assert.Single(result.Value.Matches);
  }

  [Fact]
  public async Task ExcludedDirectories_NeverSearched()
  {
    _ = Directory.CreateDirectory(Path.Combine(_root, "src"));
    _ = Directory.CreateDirectory(Path.Combine(_root, "bin", "debug"));
    _ = Directory.CreateDirectory(Path.Combine(_root, ".git", "hooks"));
    await File.WriteAllTextAsync(Path.Combine(_root, "src", "Keep.cs"), "needle\n", Ct);
    await File.WriteAllTextAsync(Path.Combine(_root, "bin", "debug", "Skip.cs"), "needle\n", Ct);
    await File.WriteAllTextAsync(Path.Combine(_root, ".git", "hooks", "Skip2.cs"), "needle\n", Ct);

    DirectContentSearchAccess search = new();
    Result<ContentSearchResult> result = await search.SearchAsync(_root, "needle", ContentSearchLimits.Default, Ct);

    Assert.True(result.IsSuccess);
    ContentMatch match = Assert.Single(result.Value.Matches);
    Assert.EndsWith("Keep.cs", match.Path, StringComparison.Ordinal);
  }

  [Fact]
  public async Task BinaryFiles_AreSkipped_NotDecoded()
  {
    await File.WriteAllBytesAsync(Path.Combine(_root, "blob.bin"), [0x6E, 0x00, 0x65, 0x00], Ct);
    await File.WriteAllTextAsync(Path.Combine(_root, "real.txt"), "needle\n", Ct);

    DirectContentSearchAccess search = new();
    Result<ContentSearchResult> result = await search.SearchAsync(_root, "needle", ContentSearchLimits.Default, Ct);

    Assert.True(result.IsSuccess);
    _ = Assert.Single(result.Value.Matches);
    Assert.Equal(1, result.Value.FilesScanned);
  }

  [Fact]
  public async Task FilesOverTheSizeCap_AreSkipped()
  {
    await File.WriteAllTextAsync(Path.Combine(_root, "big.txt"), "needle\n" + new string('x', 512), Ct);

    DirectContentSearchAccess search = new();
    Result<ContentSearchResult> result = await search.SearchAsync(
        _root, "needle", new ContentSearchLimits(10, 64, 400), Ct);

    Assert.True(result.IsSuccess);
    Assert.Empty(result.Value.Matches);
    Assert.Equal(0, result.Value.FilesScanned);
  }

  [Fact]
  public async Task MatchCap_StopsTheWalk_AndReportsTruncation()
  {
    await File.WriteAllTextAsync(Path.Combine(_root, "many.txt"), "needle\nneedle\nneedle\n", Ct);

    DirectContentSearchAccess search = new();
    Result<ContentSearchResult> result = await search.SearchAsync(
        _root, "needle", new ContentSearchLimits(2, 1024 * 1024, 400), Ct);

    Assert.True(result.IsSuccess);
    Assert.Equal(2, result.Value.Matches.Count);
    Assert.True(result.Value.IsTruncated);
  }

  [Fact]
  public async Task SearchEndingExactlyAtTheCap_IsNotTruncated()
  {
    await File.WriteAllTextAsync(Path.Combine(_root, "two.txt"), "needle\nneedle\n", Ct);

    DirectContentSearchAccess search = new();
    Result<ContentSearchResult> result = await search.SearchAsync(
        _root, "needle", new ContentSearchLimits(2, 1024 * 1024, 400), Ct);

    Assert.True(result.IsSuccess);
    Assert.Equal(2, result.Value.Matches.Count);
    Assert.False(result.Value.IsTruncated);
  }

  [Fact]
  public async Task LongLine_IsWindowedAroundTheMatch()
  {
    string line = new string('a', 200) + "needle" + new string('b', 200);
    await File.WriteAllTextAsync(Path.Combine(_root, "long.txt"), line + "\n", Ct);

    DirectContentSearchAccess search = new();
    Result<ContentSearchResult> result = await search.SearchAsync(
        _root, "needle", new ContentSearchLimits(10, 1024 * 1024, 60), Ct);

    Assert.True(result.IsSuccess);
    ContentMatch match = Assert.Single(result.Value.Matches);
    Assert.Contains("needle", match.Text, StringComparison.Ordinal);
    Assert.StartsWith("\u2026", match.Text, StringComparison.Ordinal);
    Assert.EndsWith("\u2026", match.Text, StringComparison.Ordinal);
    Assert.Equal(62, match.Text.Length);
  }

  [Fact]
  public async Task MissingRoot_IsADirectoryNotFoundFailure()
  {
    DirectContentSearchAccess search = new();
    Result<ContentSearchResult> result = await search.SearchAsync(
        Path.Combine(_root, "nope"), "needle", ContentSearchLimits.Default, Ct);

    Assert.False(result.IsSuccess);
    Assert.Equal("DirectoryNotFound", result.Error.Code);
  }

  [Fact]
  public async Task EmptyQuery_IsAProgrammerError()
  {
    DirectContentSearchAccess search = new();

    _ = await Assert.ThrowsAsync<ArgumentException>(() =>
        search.SearchAsync(_root, "   ", ContentSearchLimits.Default, Ct));
  }

  [Fact]
  public async Task CancelledSearch_Throws()
  {
    await File.WriteAllTextAsync(Path.Combine(_root, "a.txt"), "needle\n", Ct);
    using CancellationTokenSource cancelled = new();
    await cancelled.CancelAsync();

    DirectContentSearchAccess search = new();

    _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
        search.SearchAsync(_root, "needle", ContentSearchLimits.Default, cancelled.Token));
  }

  [Fact]
  public async Task RegexSearch_FindsLinesMatchingThePattern()
  {
    await File.WriteAllTextAsync(Path.Combine(_root, "App.cs"),
        "var statusLine = 1;\nvar other = 2;\nvar StatusLineView = 3;\n", Ct);

    DirectContentSearchAccess search = new();
    Result<ContentSearchResult> result = await search.SearchRegexAsync(_root,
        new ContentRegexQuery(StatusLinePattern()),
        ContentSearchLimits.Default, Ct);

    Assert.True(result.IsSuccess);
    Assert.Equal(2, result.Value.Matches.Count);
    Assert.Equal(1, result.Value.Matches[0].Line);
    Assert.Equal(3, result.Value.Matches[1].Line);
  }

  [Fact]
  public async Task RegexSearch_CaseSensitivePattern_MatchesOnlyExactCase()
  {
    await File.WriteAllTextAsync(Path.Combine(_root, "App.cs"), "statusLine\nStatusLine\n", Ct);

    DirectContentSearchAccess search = new();
    Result<ContentSearchResult> result = await search.SearchRegexAsync(_root,
        new ContentRegexQuery(ExactStatusLine()), ContentSearchLimits.Default, Ct);

    Assert.True(result.IsSuccess);
    ContentMatch match = Assert.Single(result.Value.Matches);
    Assert.Equal(2, match.Line);
  }

  [Fact]
  public async Task RegexSearch_IncludeGlob_LimitsWhichFilesAreRead()
  {
    await File.WriteAllTextAsync(Path.Combine(_root, "App.cs"), "needle\n", Ct);
    await File.WriteAllTextAsync(Path.Combine(_root, "notes.md"), "needle\n", Ct);

    DirectContentSearchAccess search = new();
    Result<ContentSearchResult> result = await search.SearchRegexAsync(_root,
        new ContentRegexQuery(Needle(), includeFileName: "*.cs"),
        ContentSearchLimits.Default, Ct);

    Assert.True(result.IsSuccess);
    ContentMatch match = Assert.Single(result.Value.Matches);
    Assert.EndsWith("App.cs", match.Path, StringComparison.Ordinal);
    Assert.Equal(1, result.Value.FilesScanned);
  }

  [Fact]
  public async Task RegexSearch_GitignoreAtTheRoot_PrunesIgnoredPaths()
  {
    _ = Directory.CreateDirectory(Path.Combine(_root, "generated"));
    _ = Directory.CreateDirectory(Path.Combine(_root, "src"));
    await File.WriteAllTextAsync(Path.Combine(_root, ".gitignore"), "generated/\n*.log\n", Ct);
    await File.WriteAllTextAsync(Path.Combine(_root, "src", "Keep.cs"), "needle\n", Ct);
    await File.WriteAllTextAsync(Path.Combine(_root, "generated", "Skip.cs"), "needle\n", Ct);
    await File.WriteAllTextAsync(Path.Combine(_root, "trace.log"), "needle\n", Ct);

    DirectContentSearchAccess search = new();
    Result<ContentSearchResult> result = await search.SearchRegexAsync(_root,
        new ContentRegexQuery(Needle()), ContentSearchLimits.Default, Ct);

    Assert.True(result.IsSuccess);
    ContentMatch match = Assert.Single(result.Value.Matches);
    Assert.EndsWith("Keep.cs", match.Path, StringComparison.Ordinal);
  }

  [Fact]
  public async Task RegexSearch_RespectGitignoreFalse_SearchesIgnoredPaths()
  {
    _ = Directory.CreateDirectory(Path.Combine(_root, "generated"));
    await File.WriteAllTextAsync(Path.Combine(_root, ".gitignore"), "generated/\n", Ct);
    await File.WriteAllTextAsync(Path.Combine(_root, "generated", "Skip.cs"), "needle\n", Ct);

    DirectContentSearchAccess search = new();
    Result<ContentSearchResult> result = await search.SearchRegexAsync(_root,
        new ContentRegexQuery(Needle(), respectGitignore: false),
        ContentSearchLimits.Default, Ct);

    Assert.True(result.IsSuccess);
    ContentMatch match = Assert.Single(result.Value.Matches);
    Assert.EndsWith("Skip.cs", match.Path, StringComparison.Ordinal);
  }

  [Fact]
  public async Task RegexSearch_NoGitignoreFile_SearchesEveryFile()
  {
    await File.WriteAllTextAsync(Path.Combine(_root, "a.txt"), "needle\n", Ct);

    DirectContentSearchAccess search = new();
    Result<ContentSearchResult> result = await search.SearchRegexAsync(_root,
        new ContentRegexQuery(Needle()), ContentSearchLimits.Default, Ct);

    Assert.True(result.IsSuccess);
    _ = Assert.Single(result.Value.Matches);
  }
}
