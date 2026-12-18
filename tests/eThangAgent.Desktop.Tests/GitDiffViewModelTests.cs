using eThangAgent.Desktop.ViewModels;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The diff pane's state and the row helpers that format what a reader sees.</summary>
public sealed class GitDiffViewModelTests
{
  private static GitFilePatch Patch(bool binary = false, bool truncated = false, int add = 1, int del = 1)
      => new("src/App.cs", GitFileState.Modified, binary, truncated, add, del,
      [
        new GitPatchLine(GitPatchLineKind.Hunk, 0, 0, "@@ -1,2 +1,2 @@"),
        new GitPatchLine(GitPatchLineKind.Context, 1, 1, "one"),
        new GitPatchLine(GitPatchLineKind.Removed, 2, 0, "two"),
        new GitPatchLine(GitPatchLineKind.Added, 0, 2, "TWO"),
      ]);

  [Fact]
  public void Show_BuildsOneDocumentLinePerPatchLine()
  {
    GitDiffViewModel vm = new();

    vm.Show(Patch());

    Assert.Equal("src/App.cs", vm.Heading);
    Assert.Equal("+1 \u22121", vm.Summary);
    Assert.Equal("cs", vm.LanguageExtension);
    Assert.Null(vm.Notice);
    Assert.Null(vm.Error);
    Assert.True(vm.HasLines);
    Assert.False(vm.ShowsHint);
    Assert.Equal("@@ -1,2 +1,2 @@\none\ntwo\nTWO", vm.Text);
  }

  [Fact]
  public void Show_NotifiesShowsHintSoTheHintHides()
  {
    GitDiffViewModel vm = new();
    List<string?> changed = [];
    vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

    vm.Show(Patch());

    Assert.Contains(nameof(GitDiffViewModel.ShowsHint), changed);
  }

  [Fact]
  public void Show_BinaryFile_NamesItInsteadOfRenderingLines()
  {
    GitDiffViewModel vm = new();

    vm.Show(Patch(binary: true) with { Lines = [] });

    Assert.Equal("Binary file \u2014 there is no text to show.", vm.Notice);
    Assert.False(vm.HasLines);
    Assert.False(vm.ShowsHint);
  }

  [Fact]
  public void Show_TruncatedPatch_SaysSo()
  {
    GitDiffViewModel vm = new();

    vm.Show(Patch(truncated: true));

    Assert.Equal("This diff is longer than the view shows; only its first lines are rendered.", vm.Notice);
  }

  [Fact]
  public void Show_PatchWithNoLines_SaysThereAreNoDifferences()
  {
    GitDiffViewModel vm = new();

    vm.Show(Patch() with { Lines = [] });

    Assert.Equal("No differences to show.", vm.Notice);
  }

  [Fact]
  public void Fail_RendersTheReasonAndClearsTheLines()
  {
    GitDiffViewModel vm = new();
    vm.Show(Patch());

    vm.Fail("src/App.cs", "bad revision");

    Assert.Equal("diff unavailable: bad revision", vm.Error);
    Assert.Empty(vm.Lines);
    Assert.Equal(string.Empty, vm.Text);
    Assert.False(vm.ShowsHint);
  }

  [Fact]
  public void Clear_ReturnsToTheHint()
  {
    GitDiffViewModel vm = new();
    vm.Show(Patch());

    vm.Clear("DIFF");

    Assert.Equal("DIFF", vm.Heading);
    Assert.True(vm.ShowsHint);
  }

  [Fact]
  public void Show_NamesTheFileSoTheHeadingCanOpenIt()
  {
    GitDiffViewModel vm = new();

    vm.Show(Patch());

    Assert.Equal("src/App.cs", vm.FilePath);
    Assert.True(vm.CanOpenFile);
  }

  [Fact]
  public void Clear_LeavesNoFileToOpen()
  {
    GitDiffViewModel vm = new();
    vm.Show(Patch());

    vm.Clear("DIFF");

    Assert.Null(vm.FilePath);
    Assert.False(vm.CanOpenFile);
  }

  [Fact]
  public async Task OpenFileCommand_OpensTheFileTheHeadingNames()
  {
    string? opened = null;
    GitDiffViewModel vm = new(path =>
    {
      opened = path;
      return Task.CompletedTask;
    });
    vm.Show(Patch());

    await vm.OpenFileCommand.ExecuteAsync(null);

    Assert.Equal("src/App.cs", opened);
  }

  [Fact]
  public async Task OpenFileCommand_WhenTheHeadingNamesNoFile_OpensNothing()
  {
    int opens = 0;
    GitDiffViewModel vm = new(_ =>
    {
      opens++;
      return Task.CompletedTask;
    });

    await vm.OpenFileCommand.ExecuteAsync(null);

    Assert.Equal(0, opens);
  }

  [Theory]
  [InlineData("src/App.cs", "cs")]
  [InlineData("README.md", "md")]
  [InlineData("Makefile", null)]
  [InlineData("trailing.", null)]
  public void ExtensionOf_ReadsTheExtensionWithoutTheDot(string path, string? expected)
      => Assert.Equal(expected, GitDiffViewModel.ExtensionOf(path));

  [Fact]
  public void RelativeTime_ReadsAsAPersonWouldSayIt()
  {
    DateTimeOffset now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    Assert.Equal("just now", GitHistoryRowViewModel.RelativeTime(now.AddSeconds(-30), now));
    Assert.Equal("12 minutes ago", GitHistoryRowViewModel.RelativeTime(now.AddMinutes(-12), now));
    Assert.Equal("3 hours ago", GitHistoryRowViewModel.RelativeTime(now.AddHours(-3), now));
    Assert.Equal("5 days ago", GitHistoryRowViewModel.RelativeTime(now.AddDays(-5), now));
    Assert.Equal("2026-09-01", GitHistoryRowViewModel.RelativeTime(now.AddDays(-104), now));
  }

  [Fact]
  public void ChangeRow_NamesARenameAtBothEnds()
  {
    GitChangeRowViewModel row = new(
        new GitWorkingFile("new.cs", GitFileState.Renamed, 0, 0, "old.cs"), GitPatchScope.Staged);

    Assert.Equal("old.cs \u2192 new.cs", row.DisplayPath);
    Assert.Equal("R", row.Glyph);
    Assert.False(row.HasCounts);
    Assert.Equal(string.Empty, row.Counts);
  }
}
