using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The Files view over a real temp directory: the tree's expansion, the viewer's
///     selection, and the search over names and contents.</summary>
public sealed class FilesViewViewModelTests : IDisposable
{
  private readonly string _root = Path.Combine(TestTempRoot.Root, "ethang-files-" + Guid.NewGuid().ToString("N"));

  public FilesViewViewModelTests() => _ = Directory.CreateDirectory(_root);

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

  private sealed class DiskFiles : IFileSystemAccess
  {
    public Task<Result<FileRead>> ReadLinesAsync(
        string path, int startLine, int endLine, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<FileRead>(new DomainError("Unsupported", "lines are not read here")));

    public async Task<Result<byte[]>> ReadBytesAsync(string path, CancellationToken ct = default)
        => File.Exists(path)
            ? Result.Success(await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false))
            : Result.Failure<byte[]>(new DomainError("FileNotFound", $"File not found: {path}"));
  }

  private sealed class FakeSearch(params string[] paths) : IFileSearchAccess
  {
    public Task<Result<IReadOnlyList<string>>> EnumerateFilesAsync(
        string root, string searchPattern, bool recurse, CancellationToken ct = default)
        => Task.FromResult(Result.Success<IReadOnlyList<string>>(paths));
  }

  private sealed class FakeContentSearch : IContentSearchAccess
  {
    public Result<ContentSearchResult> Outcome { get; set; } =
        Result.Success(new ContentSearchResult([], 0, false));

    public string? LastQuery { get; private set; }

    public Task<Result<ContentSearchResult>> SearchAsync(
        string root, string query, ContentSearchLimits limits, CancellationToken ct = default)
    {
      LastQuery = query;
      return Task.FromResult(Outcome);
    }

    public Task<Result<ContentSearchResult>> SearchRegexAsync(
        string root, ContentRegexQuery query, ContentSearchLimits limits, CancellationToken ct = default)
      => Task.FromResult(Outcome);
  }

  private FilesViewViewModel Build(
      IFileSearchAccess? fileSearch = null,
      IContentSearchAccess? contentSearch = null)
  {
    // CA2000: ownership of the viewer transfers to the Files view, which disposes it.
#pragma warning disable CA2000 // Ownership is transferred to the Files view, which disposes the viewer.
    FileViewerViewModel viewer = new(_root, new DiskFiles());
#pragma warning restore CA2000
    return new FilesViewViewModel(_root, viewer, fileSearch, contentSearch, marshal: render => render());
  }

  private string Write(string relative, string content)
  {
    string path = Path.Combine(_root, relative);
    _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, content);
    return path;
  }

  [Fact]
  public async Task Refresh_ListsDirectoriesFirst_ThenFiles()
  {
    _ = Write("readme.md", "hello");
    _ = Write("src/App.cs", "class App {}");
    using FilesViewViewModel vm = Build();

    await vm.RefreshAsync(Ct);

    Assert.Equal(2, vm.Rows.Count);
    Assert.Equal("src", vm.Rows[0].Name);
    Assert.True(vm.Rows[0].IsDirectory);
    Assert.True(vm.Rows[0].HasChildren);
    Assert.Equal("\u25B8", vm.Rows[0].Glyph);
    Assert.Equal("readme.md", vm.Rows[1].Name);
    Assert.False(vm.Rows[1].IsDirectory);
    Assert.Equal(string.Empty, vm.Rows[1].Glyph);
    Assert.Null(vm.EmptyReason);
  }

  [Fact]
  public async Task Toggle_ExpandsADirectory_AndCollapsesItAgain()
  {
    _ = Write("src/App.cs", "class App {}");
    _ = Write("src/nested/Deep.cs", "class Deep {}");
    using FilesViewViewModel vm = Build();
    await vm.RefreshAsync(Ct);
    FileTreeRowViewModel src = vm.Rows[0];

    await vm.ToggleAsync(src);

    Assert.True(src.IsExpanded);
    Assert.Equal("\u25BE", src.Glyph);
    Assert.Equal(3, vm.Rows.Count);
    Assert.Equal("nested", vm.Rows[1].Name);
    Assert.Equal(1, vm.Rows[1].Depth);
    Assert.Equal(FileTreeRowViewModel.IndentPerLevel, vm.Rows[1].IndentWidth);
    Assert.Equal("App.cs", vm.Rows[2].Name);

    await vm.ToggleAsync(src);

    Assert.False(src.IsExpanded);
    _ = Assert.Single(vm.Rows);
  }

  [Fact]
  public async Task Select_File_ShowsItInTheViewer_AndMarksTheRow()
  {
    _ = Write("notes.txt", "hello world");
    using FilesViewViewModel vm = Build();
    await vm.RefreshAsync(Ct);

    await vm.SelectAsync(vm.Rows[0]);

    Assert.True(vm.Rows[0].IsSelected);
    Assert.Equal(FileViewerKind.Text, vm.Viewer.Kind);
    Assert.Equal("hello world", vm.Viewer.Text);
    Assert.Equal(Path.Combine(_root, "notes.txt"), vm.Viewer.CurrentPath);
  }

  [Fact]
  public async Task Select_Directory_TogglesIt()
  {
    _ = Write("src/App.cs", "class App {}");
    using FilesViewViewModel vm = Build();
    await vm.RefreshAsync(Ct);

    await vm.SelectAsync(vm.Rows[0]);

    Assert.True(vm.Rows[0].IsExpanded);
    Assert.Equal(2, vm.Rows.Count);
    Assert.Equal(FileViewerKind.None, vm.Viewer.Kind);
  }

  [Fact]
  public async Task Search_FindsMatchingNames_AndMatchingLines()
  {
    string needlePath = Write("src/needle.cs", "var needle = 1;");
    FakeContentSearch content = new()
    {
      Outcome = Result.Success(new ContentSearchResult(
          [new ContentMatch(needlePath, 12, "var needle = 1;")], 1, false)),
    };
    using FilesViewViewModel vm = Build(
        new FakeSearch(Path.Combine(_root, "src", "needle.cs"), Path.Combine(_root, "other.cs")),
        content);
    await vm.RefreshAsync(Ct);

    vm.SearchQuery = "needle";
    await vm.SearchAsync(Ct);

    Assert.Equal("needle", content.LastQuery);
    FileSearchRowViewModel name = Assert.Single(vm.NameMatches);
    Assert.Equal("src/needle.cs", name.DisplayPath);
    Assert.False(name.IsContentMatch);
    FileSearchRowViewModel line = Assert.Single(vm.ContentMatches);
    Assert.Equal(12, line.Line);
    Assert.Equal("12", line.LineLabel);
    Assert.Equal("src/needle.cs", line.DisplayPath);
    Assert.Equal("1 file \u00B7 1 line", vm.SearchStatus);
    Assert.False(vm.IsSearching);
  }

  [Fact]
  public async Task Search_RanksAnExactNameFirst()
  {
    using FilesViewViewModel vm = Build(new FakeSearch(
        Path.Combine(_root, "docs", "app.md"),
        Path.Combine(_root, "app.cs"),
        Path.Combine(_root, "src", "MyApp.cs")),
        new FakeContentSearch());
    await vm.RefreshAsync(Ct);

    vm.SearchQuery = "app.cs";
    await vm.SearchAsync(Ct);

    Assert.Equal("app.cs", vm.NameMatches[0].DisplayPath);
  }

  [Fact]
  public async Task Search_BlankQuery_ClearsTheResults()
  {
    using FilesViewViewModel vm = Build(new FakeSearch(), new FakeContentSearch());
    await vm.RefreshAsync(Ct);
    vm.SearchQuery = "needle";
    await vm.SearchAsync(Ct);

    vm.SearchQuery = "   ";
    await vm.SearchAsync(Ct);

    Assert.Empty(vm.NameMatches);
    Assert.Empty(vm.ContentMatches);
    Assert.Equal(string.Empty, vm.SearchStatus);
  }

  [Fact]
  public async Task Search_TruncatedContent_SaysTheListIsPartial()
  {
    string path = Write("many.txt", "needle");
    FakeContentSearch content = new()
    {
      Outcome = Result.Success(new ContentSearchResult([new ContentMatch(path, 1, "needle")], 1, true)),
    };
    using FilesViewViewModel vm = Build(new FakeSearch(), content);
    await vm.RefreshAsync(Ct);

    vm.SearchQuery = "needle";
    await vm.SearchAsync(Ct);

    Assert.Contains("narrow the search", vm.SearchStatus, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public async Task Search_WithoutASeam_SaysSo_AndStillListsNames()
  {
    using FilesViewViewModel vm = Build(
        new FakeSearch(Path.Combine(_root, "needle.cs")),
        contentSearch: null);
    await vm.RefreshAsync(Ct);

    vm.SearchQuery = "needle";
    await vm.SearchAsync(Ct);

    _ = Assert.Single(vm.NameMatches);
    Assert.Contains("unavailable", vm.SearchStatus, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public async Task OpenSearchResult_OpensTheFile_AtItsLine()
  {
    string path = Write("notes.txt", "one\ntwo\nthree\n");
    using FilesViewViewModel vm = Build();
    await vm.RefreshAsync(Ct);

    await vm.OpenSearchResultAsync(new FileSearchRowViewModel(path, "notes.txt", 2, "two"));

    Assert.Equal(FileViewerKind.Text, vm.Viewer.Kind);
    Assert.Equal(2, vm.Viewer.Reveal?.Line);
  }

  [Fact]
  public async Task MissingRoot_IsNamed_NotRenderedAsAnEmptyTree()
  {
    // CA2000: ownership of the viewer transfers to the Files view, which disposes it.
#pragma warning disable CA2000 // Ownership is transferred to the Files view, which disposes the viewer.
    using FilesViewViewModel vm = new(
        Path.Combine(_root, "gone"),
        new FileViewerViewModel(Path.Combine(_root, "gone"), files: null),
        marshal: render => render());
#pragma warning restore CA2000

    await vm.RefreshAsync(Ct);

    Assert.NotNull(vm.EmptyReason);
    Assert.True(vm.HasEmptyReason);
    Assert.False(vm.IsTreeEmpty);
    Assert.Equal("missing", vm.StatusLine);
  }

  [Fact]
  public async Task AffectsVisibleTree_OnlyForTheRootOrAnOpenDirectory()
  {
    _ = Write("src/App.cs", "class App {}");
    using FilesViewViewModel vm = Build();
    await vm.RefreshAsync(Ct);

    Assert.True(vm.AffectsVisibleTree(Path.Combine(_root, "new.txt")));
    Assert.False(vm.AffectsVisibleTree(Path.Combine(_root, "src", "App.cs")));

    await vm.ToggleAsync(vm.Rows[0]);

    Assert.True(vm.AffectsVisibleTree(Path.Combine(_root, "src", "App.cs")));
  }

  [Fact]
  public void DescribeSearch_NamesWhatWasFound()
  {
    Assert.Equal("No matches.", FilesViewViewModel.DescribeSearch(0, 0, false, null));
    Assert.Equal("2 files \u00B7 3 lines", FilesViewViewModel.DescribeSearch(2, 3, false, null));
    Assert.Equal("1 file \u00B7 1 line", FilesViewViewModel.DescribeSearch(1, 1, false, null));
    Assert.Equal("broken", FilesViewViewModel.DescribeSearch(1, 1, false, "broken"));
  }

  /// <summary>A CHANGE ELSEWHERE IN THE WORKSPACE IS NOT A CHANGE TO THE OPEN FILE. Re-showing
  ///     it re-renders the editor and drops the reader back to the top of a file they were
  ///     reading, so a refresh that leaves the open file alone leaves its text alone.</summary>
  [Fact]
  public async Task RefreshFromDisk_LeavesTheOpenFileAlone_WhenItDidNotChange()
  {
    _ = Write("notes.txt", "hello");
    string other = Write("other.txt", "one");
    using FilesViewViewModel vm = Build();
    await vm.RefreshAsync(Ct);
    await vm.SelectAsync(vm.Rows.Single(row => row.Name == "notes.txt"));
    List<string?> textChanges = [];
    vm.Viewer.PropertyChanged += (_, e) =>
    {
      if (e.PropertyName == nameof(FileViewerViewModel.Text))
      {
        textChanges.Add(vm.Viewer.Text);
      }
    };

    await File.WriteAllTextAsync(other, "one and a half", Ct);
    Assert.Equal("hello", vm.Viewer.Text);
    Assert.Equal(FileViewerKind.Text, vm.Viewer.Kind);
    await vm.RefreshFromDiskAsync(Ct);

    Assert.Equal("hello", vm.Viewer.Text);
    Assert.Empty(textChanges);
  }

  /// <summary>The open file changing on disk still reaches the panel: the refresh is what
  ///     keeps a reader looking at the file they are editing.</summary>
  [Fact]
  public async Task RefreshFromDisk_ReloadsTheOpenFile_WhenItChanged()
  {
    string open = Write("notes.txt", "hello");
    using FilesViewViewModel vm = Build();
    await vm.RefreshAsync(Ct);
    await vm.SelectAsync(vm.Rows.Single(row => row.Name == "notes.txt"));

    await File.WriteAllTextAsync(open, "hello, and more", Ct);
    await vm.RefreshFromDiskAsync(Ct);

    Assert.Equal("hello, and more", vm.Viewer.Text);
  }
}
