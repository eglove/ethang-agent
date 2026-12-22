using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The Git tab, asserted against the real rendered tree: a click on a changed file
///     renders its patch in the diff editor with the gutter and the line backgrounds attached,
///     and the history mode shows the commit list beside the commit's files.
///     <para>PROCESS TIER: the suite drives a real Avalonia UI thread.</para></summary>
[Trait("Category", "Process")]
public sealed class GitViewRenderingTests
{
  private const string Workspace = @"C:\work\demo";

  private static readonly GitFilePatch SamplePatch = new(
      "src/App.cs", GitFileState.Modified, false, false, 1, 1,
      [
        new GitPatchLine(GitPatchLineKind.Hunk, 0, 0, "@@ -1,3 +1,3 @@"),
        new GitPatchLine(GitPatchLineKind.Context, 1, 1, "one"),
        new GitPatchLine(GitPatchLineKind.Removed, 2, 0, "two"),
        new GitPatchLine(GitPatchLineKind.Added, 0, 2, "TWO"),
        new GitPatchLine(GitPatchLineKind.Context, 3, 3, "three"),
      ]);

  private sealed class FakeGit : IGitRepositoryAccess
  {
    public Result<GitRepositorySnapshot> Snapshot { get; set; } = Result.Success(new GitRepositorySnapshot(
        "master", false, null, 0, 0, new GitHeadCommit("10bde14", "init"),
        [], [new GitWorkingFile("src/App.cs", GitFileState.Modified, 1, 1)], [], []));

    public Result<GitHistoryPage> History { get; set; } = Result.Success(new GitHistoryPage(
    [
      new GitHistoryEntry("sha2", "sha2", "second", "Ada", DateTimeOffset.Now, false),
    ], false));

    public Result<GitCommitDetail> Commit { get; set; } = Result.Success(new GitCommitDetail(
        "sha2", "sha2", "second", "second", "Ada", DateTimeOffset.Now,
        [new GitWorkingFile("src/App.cs", GitFileState.Modified, 1, 1)]));

    public Result<GitFilePatch> Patch { get; set; } = Result.Success(SamplePatch);

    public Task<Result<GitRepositorySnapshot>> GetSnapshotAsync(string repoPath, CancellationToken ct = default)
        => Task.FromResult(Snapshot);

    public Task<Result<string>> GetBranchAsync(string repoPath, CancellationToken ct = default)
        => Task.FromResult(Result.Success("master"));

    public Task<Result<GitHistoryPage>> GetHistoryAsync(
        string repoPath, string? fromSha, int take, CancellationToken ct = default)
        => Task.FromResult(History);

    public Task<Result<GitCommitDetail>> GetCommitAsync(
        string repoPath, string sha, CancellationToken ct = default)
        => Task.FromResult(Commit);

    public Task<Result<GitFilePatch>> GetWorkingFilePatchAsync(
        string repoPath, GitPatchScope scope, string path, CancellationToken ct = default)
        => Task.FromResult(Patch);

    public Task<Result<GitFilePatch>> GetCommitFilePatchAsync(
        string repoPath, string sha, string path, CancellationToken ct = default)
        => Task.FromResult(Patch);

    public Task<Result<GitBlame>> GetBlameAsync(
        string repoPath, string path, CancellationToken ct = default)
        => Task.FromResult(Result.Success(new GitBlame([])));
  }

  private static (Window Window, GitViewViewModel Vm) Show(FakeGit git,
      Func<string, Task>? openFile = null)
  {
    GitViewViewModel vm = new(Workspace, git, render => Dispatcher.UIThread.Post(render), openFile);
    Window window = new()
    {
      Width = 1200,
      Height = 800,
      Content = new GitView { DataContext = vm },
    };
    window.Show();
    Dispatcher.UIThread.RunJobs();
    return (window, vm);
  }

  [AvaloniaFact]
  public async Task ClickingAChangeRow_RendersItsDiffInTheEditor()
  {
    (Window window, GitViewViewModel vm) = Show(new FakeGit());
    try
    {
      await vm.RefreshAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
      Dispatcher.UIThread.RunJobs();

      ItemsControl groups = window.GetVisualDescendants().OfType<ItemsControl>()
          .First(control => control.Name == "GitChangeGroups");
      Assert.True(groups.IsEffectivelyVisible, "the change list must render");
      Assert.Equal(1, groups.ItemCount);

      Button row = window.GetVisualDescendants().OfType<Button>()
          .First(button => button.Tag is GitChangeRowViewModel);
      row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      await WaitAsync(() => vm.Diff.HasLines).ConfigureAwait(true);
      Dispatcher.UIThread.RunJobs();

      TextEditor editor = window.GetVisualDescendants().OfType<TextEditor>()
          .First(control => control.Name == "DiffEditor");
      Assert.True(editor.IsEffectivelyVisible, "the diff editor must render");
      Assert.Equal("@@ -1,3 +1,3 @@\none\ntwo\nTWO\nthree", editor.Text);
      Assert.Contains(editor.TextArea.LeftMargins, margin => margin is DiffGutter);
      Assert.Contains(editor.TextArea.TextView.BackgroundRenderers, renderer => renderer is DiffLineBackgroundRenderer);
    }
    finally
    {
      window.Close();
      vm.Dispose();
    }
  }

  /// <summary>The filename at the top of the diff pane is a link: clicking it opens that
  ///     file in the Files tab.</summary>
  [AvaloniaFact]
  public async Task TheDiffHeading_OpensTheFileItNames()
  {
    string? opened = null;
    (Window window, GitViewViewModel vm) = Show(new FakeGit(), path =>
    {
      opened = path;
      return Task.CompletedTask;
    });
    try
    {
      await vm.RefreshAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
      Dispatcher.UIThread.RunJobs();

      Button row = window.GetVisualDescendants().OfType<Button>()
          .First(button => button.Tag is GitChangeRowViewModel);
      row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      await WaitAsync(() => vm.Diff.HasLines, TestCeiling.Value).ConfigureAwait(true);
      Dispatcher.UIThread.RunJobs();

      Button heading = window.GetVisualDescendants().OfType<Button>()
          .First(button => button.Classes.Contains("file-link"));
      Assert.True(heading.IsEffectivelyVisible, "the heading must be a link when it names a file");
      Assert.NotNull(heading.Command);
      heading.Command.Execute(heading.CommandParameter);
      Dispatcher.UIThread.RunJobs();

      Assert.Equal("src/App.cs", opened);
    }
    finally
    {
      window.Close();
      vm.Dispose();
    }
  }

  [AvaloniaFact]
  public async Task SwitchingToHistory_RendersTheCommitListBesideTheCommitsFiles()
  {
    (Window window, GitViewViewModel vm) = Show(new FakeGit());
    try
    {
      await vm.RefreshAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
      Dispatcher.UIThread.RunJobs();

      Button historyTab = window.GetVisualDescendants().OfType<Button>()
          .First(button => button.Content is string text && text == "History");
      historyTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      await WaitAsync(() => vm.Commits.Count == 1 && vm.CommitFiles.Count == 1).ConfigureAwait(true);
      Dispatcher.UIThread.RunJobs();

      ItemsControl commits = window.GetVisualDescendants().OfType<ItemsControl>()
          .First(control => control.Name == "GitCommitList");
      ItemsControl files = window.GetVisualDescendants().OfType<ItemsControl>()
          .First(control => control.Name == "GitCommitFileList");
      Assert.True(commits.IsEffectivelyVisible, "the commit list must render");
      Assert.True(files.IsEffectivelyVisible, "the commit's files must render beside it");
      Assert.Equal(1, commits.ItemCount);
      Assert.Equal(1, files.ItemCount);
    }
    finally
    {
      window.Close();
      vm.Dispose();
    }
  }

  [AvaloniaFact]
  public async Task NothingSelected_ShowsTheHintAndHidesTheEditor()
  {
    (Window window, GitViewViewModel vm) = Show(new FakeGit());
    try
    {
      await vm.RefreshAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
      Dispatcher.UIThread.RunJobs();

      TextEditor editor = window.GetVisualDescendants().OfType<TextEditor>()
          .First(control => control.Name == "DiffEditor");
      Assert.False(editor.IsEffectivelyVisible, "the editor must not render with nothing selected");
      Assert.True(vm.Diff.ShowsHint);
    }
    finally
    {
      window.Close();
      vm.Dispose();
    }
  }

  private static Task WaitAsync(Func<bool> condition) => WaitAsync(condition, TestCeiling.Value);

  private static async Task WaitAsync(Func<bool> condition, TimeSpan timeout)
  {
    DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
    while (DateTimeOffset.UtcNow < deadline)
    {
      if (condition())
      {
        return;
      }

      Dispatcher.UIThread.RunJobs();
      await Task.Delay(20, TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    Assert.Fail("the condition never became true within the ceiling.");
  }
}
