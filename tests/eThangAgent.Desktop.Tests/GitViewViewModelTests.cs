using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The workbench's Git view: branch, working-tree changes, history, and the selected
///     file's patch. The marshal callback runs inline here: these tests assert view-model
///     state, and Avalonia's dispatcher is not running in a unit test.</summary>
public sealed class GitViewViewModelTests
{
  private const string Workspace = @"C:\work\demo";

  private static readonly GitRepositorySnapshot Clean = new(
      "master", false, null, 0, 0, new GitHeadCommit("10bde14", "init"), [], [], [], []);

  /// <summary>A git seam the test drives directly, so a read is indistinguishable from the
  ///     repository changing underneath the view.</summary>
  private sealed class FakeGit : IGitRepositoryAccess
  {
    public Result<GitRepositorySnapshot> Snapshot { get; set; } = Result.Success(Clean);

    public Result<GitHistoryPage> History { get; set; } = Result.Success(new GitHistoryPage([], false));

    public Result<GitCommitDetail> Commit { get; set; } = Result.Success(
        new GitCommitDetail("sha1", "sha1", "subject", "subject", "Author", DateTimeOffset.Now, []));

    public Result<GitFilePatch> Patch { get; set; } = Result.Success(
        new GitFilePatch("a.cs", GitFileState.Modified, false, false, 0, 0, []));

    public List<(GitPatchScope Scope, string Path)> WorkingPatchRequests { get; } = [];

    public List<string> CommitPatchRequests { get; } = [];

    public List<string?> HistoryPages { get; } = [];

    public Exception? SnapshotThrows { get; set; }

    public Exception? PatchThrows { get; set; }

    public Queue<Task> PatchGates { get; } = new();

    public int SnapshotReads { get; private set; }

    public Task<Result<GitRepositorySnapshot>> GetSnapshotAsync(string repoPath, CancellationToken ct = default)
    {
      SnapshotReads++;
      return SnapshotThrows is { } failure ? Task.FromException<Result<GitRepositorySnapshot>>(failure) : Task.FromResult(Snapshot);
    }

    public Task<Result<string>> GetBranchAsync(string repoPath, CancellationToken ct = default)
        => Task.FromResult(Result.Success("master"));

    public Task<Result<GitHistoryPage>> GetHistoryAsync(
        string repoPath, string? fromSha, int take, CancellationToken ct = default)
    {
      HistoryPages.Add(fromSha);
      return Task.FromResult(History);
    }

    public Task<Result<GitCommitDetail>> GetCommitAsync(
        string repoPath, string sha, CancellationToken ct = default)
        => Task.FromResult(Commit);

    public async Task<Result<GitFilePatch>> GetWorkingFilePatchAsync(
        string repoPath, GitPatchScope scope, string path, CancellationToken ct = default)
    {
      WorkingPatchRequests.Add((scope, path));
      if (PatchGates.Count > 0)
      {
        await PatchGates.Dequeue().ConfigureAwait(true);
      }

      return PatchThrows is { } failure ? throw failure : Patch;
    }

    public Task<Result<GitFilePatch>> GetCommitFilePatchAsync(
        string repoPath, string sha, string path, CancellationToken ct = default)
    {
      CommitPatchRequests.Add($"{sha}:{path}");
      return Task.FromResult(Patch);
    }

    public Task<Result<GitBlame>> GetBlameAsync(
        string repoPath, string path, CancellationToken ct = default)
        => Task.FromResult(Result.Success(new GitBlame([])));
  }

  private static GitViewViewModel Build(FakeGit? git) => new(Workspace, git, render => render());

  private static GitWorkingFile File(string path, GitFileState state = GitFileState.Modified, int add = 1, int del = 0)
      => new(path, state, add, del);

  [Fact]
  public async Task Refresh_RendersBranchDirtyAndHead()
  {
    FakeGit git = new()
    {
      Snapshot = Result.Success(new GitRepositorySnapshot(
          "master", false, "origin/master", 2, 1, new GitHeadCommit("10bde14", "fix(exec): keep errors in-band"),
          [File("staged.cs")], [File("unstaged.cs")], [File("docs/new.md", GitFileState.Untracked, 3, 0)], [])),
    };
    using GitViewViewModel vm = Build(git);

    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    Assert.Equal("master \u2192 origin/master", vm.BranchDisplay);
    Assert.Equal("2 ahead, 1 behind", vm.AheadBehindDisplay);
    Assert.Equal("2 changed, 1 untracked", vm.DirtyDisplay);
    Assert.Equal("10bde14 fix(exec): keep errors in-band", vm.HeadDisplay);
    Assert.False(vm.IsClean);
    Assert.Null(vm.EmptyReason);
    Assert.Equal("watched \u00B7 workspace", vm.StatusLine);
  }

  [Fact]
  public async Task Refresh_GroupsChangesByWhereTheySit()
  {
    FakeGit git = new()
    {
      Snapshot = Result.Success(new GitRepositorySnapshot(
          "master", false, null, 0, 0, null,
          [File("staged.cs")], [File("unstaged.cs")], [File("docs/new.md", GitFileState.Untracked, 3, 0)],
          [File("conflict.cs", GitFileState.Conflicted)])),
    };
    using GitViewViewModel vm = Build(git);

    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    Assert.Equal(["Conflicted", "Staged", "Unstaged", "Untracked"], vm.ChangeGroups.Select(g => g.Title));
    Assert.Equal(["staged.cs"], vm.ChangeGroups[1].Files.Select(f => f.Path));
    Assert.Equal(["unstaged.cs"], vm.ChangeGroups[2].Files.Select(f => f.Path));
    Assert.Equal(["docs/new.md"], vm.ChangeGroups[3].Files.Select(f => f.Path));
    Assert.Equal("U", vm.ChangeGroups[3].Files[0].Glyph);
    Assert.Equal("+3 \u22120", vm.ChangeGroups[3].Files[0].Counts);
  }

  [Fact]
  public async Task Refresh_EmptyGroupsAreOmitted()
  {
    FakeGit git = new()
    {
      Snapshot = Result.Success(new GitRepositorySnapshot(
          "master", false, null, 0, 0, null, [], [File("unstaged.cs")], [], [])),
    };
    using GitViewViewModel vm = Build(git);

    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    Assert.Equal(["Unstaged"], vm.ChangeGroups.Select(g => g.Title));
  }

  [Fact]
  public async Task Refresh_CleanTree_SaysClean()
  {
    using GitViewViewModel vm = Build(new FakeGit());

    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    Assert.True(vm.IsClean);
    Assert.Equal("clean", vm.DirtyDisplay);
    Assert.Empty(vm.ChangeGroups);
  }

  [Fact]
  public async Task Refresh_NoCommitsYet_NamesTheAbsence()
  {
    FakeGit git = new()
    {
      Snapshot = Result.Success(new GitRepositorySnapshot("master", false, null, 0, 0, null, [], [], [], [])),
    };
    using GitViewViewModel vm = Build(git);

    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    Assert.Equal("(no commits yet)", vm.HeadDisplay);
  }

  [Fact]
  public async Task Refresh_NotARepository_RendersAnEmptyStateNotAnError()
  {
    FakeGit git = new()
    {
      Snapshot = Result.Failure<GitRepositorySnapshot>(new DomainError("NotAGitRepository", "Not a git repository: x")),
    };
    using GitViewViewModel vm = Build(git);

    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    Assert.Equal("This workspace is not a git repository.", vm.EmptyReason);
    Assert.Equal("no repository", vm.StatusLine);
    Assert.Empty(vm.ChangeGroups);
  }

  [Fact]
  public async Task Refresh_NoGitSeam_RendersUnavailable()
  {
    using GitViewViewModel vm = Build(git: null);

    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    Assert.Equal("git is unavailable in this session.", vm.EmptyReason);
    Assert.Equal("unavailable", vm.StatusLine);
  }

  [Fact]
  public async Task SelectChangeAsync_RendersThePatchAsLines()
  {
    GitFilePatch patch = new("docs/new.md", GitFileState.Untracked, false, false, 2, 0,
    [
      new GitPatchLine(GitPatchLineKind.Hunk, 0, 0, "@@ -0,0 +1,2 @@"),
      new GitPatchLine(GitPatchLineKind.Added, 0, 1, "line one"),
      new GitPatchLine(GitPatchLineKind.Added, 0, 2, "line two"),
    ]);
    FakeGit git = new()
    {
      Snapshot = Result.Success(new GitRepositorySnapshot(
          "master", false, null, 0, 0, null, [], [], [File("docs/new.md", GitFileState.Untracked, 2, 0)], [])),
      Patch = Result.Success(patch),
    };
    using GitViewViewModel vm = Build(git);
    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    await vm.SelectChangeAsync(vm.ChangeGroups[0].Files[0], TestContext.Current.CancellationToken);

    Assert.Equal("docs/new.md", vm.Diff.Heading);
    Assert.Equal("+2 \u22120", vm.Diff.Summary);
    Assert.Null(vm.Diff.Error);
    Assert.Equal("md", vm.Diff.LanguageExtension);
    Assert.Equal(3, vm.Diff.Lines.Count);
    Assert.Equal("@@ -0,0 +1,2 @@\nline one\nline two", vm.Diff.Text);
    Assert.True(vm.ChangeGroups[0].Files[0].IsSelected);
  }

  [Fact]
  public async Task SelectChangeAsync_StagedRow_AsksForTheStagedScope()
  {
    FakeGit git = new()
    {
      Snapshot = Result.Success(new GitRepositorySnapshot(
          "master", false, null, 0, 0, null, [File("staged.cs")], [File("unstaged.cs")], [], [])),
    };
    using GitViewViewModel vm = Build(git);
    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    await vm.SelectChangeAsync(vm.ChangeGroups[0].Files[0], TestContext.Current.CancellationToken);
    await vm.SelectChangeAsync(vm.ChangeGroups[1].Files[0], TestContext.Current.CancellationToken);

    Assert.Equal([(GitPatchScope.Staged, "staged.cs"), (GitPatchScope.Unstaged, "unstaged.cs")], git.WorkingPatchRequests);
  }

  [Fact]
  public async Task SelectChangeAsync_Failure_RendersTheReason()
  {
    FakeGit git = new()
    {
      Snapshot = Result.Success(new GitRepositorySnapshot(
          "master", false, null, 0, 0, null, [], [File("a.cs")], [], [])),
      Patch = Result.Failure<GitFilePatch>(new DomainError("GitError", "bad revision")),
    };
    using GitViewViewModel vm = Build(git);
    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    await vm.SelectChangeAsync(vm.ChangeGroups[0].Files[0], TestContext.Current.CancellationToken);

    Assert.Equal("diff unavailable: bad revision", vm.Diff.Error);
    Assert.Empty(vm.Diff.Lines);
  }

  [Fact]
  public async Task Refresh_WhenTheSeamThrows_RendersTheFailure()
  {
    FakeGit git = new() { SnapshotThrows = new InvalidOperationException("boom") };
    using GitViewViewModel vm = Build(git);

    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    Assert.Equal("git status unavailable: boom", vm.EmptyReason);
    Assert.Equal("error", vm.StatusLine);
  }

  [Fact]
  public async Task SelectChangeAsync_WhenTheSeamThrows_RendersTheFailure()
  {
    FakeGit git = new()
    {
      Snapshot = Result.Success(new GitRepositorySnapshot(
          "master", false, null, 0, 0, null, [], [File("a.cs")], [], [])),
      PatchThrows = new InvalidOperationException("boom"),
    };
    using GitViewViewModel vm = Build(git);
    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    await vm.SelectChangeAsync(vm.ChangeGroups[0].Files[0], TestContext.Current.CancellationToken);

    Assert.Equal("diff unavailable: boom", vm.Diff.Error);
  }

  [Fact]
  public async Task SelectChangeAsync_PatchLandingAfterARefresh_StillShowsTheDiff()
  {
    GitFilePatch patch = new("a.cs", GitFileState.Modified, false, false, 1, 0,
    [
      new GitPatchLine(GitPatchLineKind.Hunk, 0, 0, "@@ -1 +1 @@"),
      new GitPatchLine(GitPatchLineKind.Added, 0, 1, "new"),
    ]);
    TaskCompletionSource clickGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource refreshGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    FakeGit git = new()
    {
      Snapshot = Result.Success(new GitRepositorySnapshot(
          "master", false, null, 0, 0, null, [], [File("a.cs")], [], [])),
      Patch = Result.Success(patch),
    };
    git.PatchGates.Enqueue(clickGate.Task);
    git.PatchGates.Enqueue(refreshGate.Task);
    using GitViewViewModel vm = Build(git);
    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    Task click = vm.SelectChangeAsync(vm.ChangeGroups[0].Files[0], TestContext.Current.CancellationToken);
    await WaitForAsync(() => git.WorkingPatchRequests.Count == 1);
    Task refresh = vm.RefreshAsync(TestContext.Current.CancellationToken);
    await WaitForAsync(() => git.WorkingPatchRequests.Count == 2);
    clickGate.SetResult();
    await click.ConfigureAwait(true);

    Assert.NotEmpty(vm.Diff.Lines);
    refreshGate.SetResult();
    await refresh.ConfigureAwait(true);
  }

  [Fact]
  public async Task Refresh_KeepsTheSelectionOnTheSameFile()
  {
    FakeGit git = new()
    {
      Snapshot = Result.Success(new GitRepositorySnapshot(
          "master", false, null, 0, 0, null, [], [File("a.cs")], [], [])),
    };
    using GitViewViewModel vm = Build(git);
    await vm.RefreshAsync(TestContext.Current.CancellationToken);
    await vm.SelectChangeAsync(vm.ChangeGroups[0].Files[0], TestContext.Current.CancellationToken);

    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    Assert.NotNull(vm.SelectedChange);
    Assert.Equal("a.cs", vm.SelectedChange.Path);
    Assert.True(vm.ChangeGroups[0].Files[0].IsSelected);
  }

  [Fact]
  public async Task ShowHistoryAsync_ListsCommitsNewestFirst_AndShowsTheNewest()
  {
    FakeGit git = new()
    {
      History = Result.Success(new GitHistoryPage(
      [
        new GitHistoryEntry("sha2", "sha2", "second", "Ada", DateTimeOffset.Now, false),
        new GitHistoryEntry("sha1", "sha1", "first", "Ada", DateTimeOffset.Now, false),
      ], false)),
      Commit = Result.Success(new GitCommitDetail(
          "sha2", "sha2", "second", "second", "Ada", DateTimeOffset.Now, [File("a.cs")])),
    };
    using GitViewViewModel vm = Build(git);
    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    await vm.ShowHistoryAsync(TestContext.Current.CancellationToken);

    Assert.True(vm.IsHistoryMode);
    Assert.Equal(["second", "first"], vm.Commits.Select(c => c.Subject));
    Assert.Equal("sha2", vm.SelectedCommit?.Sha);
    Assert.Equal("second", vm.CommitHeading);
    Assert.Equal(["a.cs"], vm.CommitFiles.Select(f => f.Path));
    Assert.Equal(["sha2:a.cs"], git.CommitPatchRequests);
  }

  [Fact]
  public async Task ShowHistoryAsync_EmptyRepository_SaysNoCommits()
  {
    using GitViewViewModel vm = Build(new FakeGit());
    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    await vm.ShowHistoryAsync(TestContext.Current.CancellationToken);

    Assert.True(vm.IsHistoryEmpty);
    Assert.Empty(vm.Commits);
    Assert.Null(vm.SelectedCommit);
  }

  [Fact]
  public async Task LoadMoreHistoryAsync_AsksFromTheLastCommit()
  {
    FakeGit git = new()
    {
      History = Result.Success(new GitHistoryPage(
      [
        new GitHistoryEntry("sha2", "sha2", "second", "Ada", DateTimeOffset.Now, false),
      ], true)),
    };
    using GitViewViewModel vm = Build(git);
    await vm.RefreshAsync(TestContext.Current.CancellationToken);
    await vm.ShowHistoryAsync(TestContext.Current.CancellationToken);

    await vm.LoadMoreHistoryAsync(TestContext.Current.CancellationToken);

    Assert.Equal([null, "sha2"], git.HistoryPages);
  }

  [Fact]
  public async Task ShowChanges_ClearsTheHistoryMode()
  {
    using GitViewViewModel vm = Build(new FakeGit());
    await vm.RefreshAsync(TestContext.Current.CancellationToken);
    await vm.ShowHistoryAsync(TestContext.Current.CancellationToken);

    vm.ShowChanges();

    Assert.True(vm.IsChangesMode);
    Assert.False(vm.IsHistoryMode);
  }

  [Theory]
  [InlineData("bin/Debug/x.dll", true)]
  [InlineData("obj/project.assets.json", true)]
  [InlineData("node_modules/pkg/index.js", true)]
  [InlineData(".git/HEAD", true)]
  [InlineData("src/App.cs", false)]
  [InlineData("objects/notes.md", false)]
  [InlineData("src/bin/notes.md", true)]
  public void IsExcluded_MatchesWholePathSegments(string relative, bool excluded)
  {
    using GitViewViewModel vm = Build(new FakeGit());

    Assert.Equal(excluded, vm.IsExcluded(Path.Combine(Workspace, relative)));
  }

  [Fact]
  public void IsExcluded_PathOutsideTheWorkspace_IsExcluded()
  {
    using GitViewViewModel vm = Build(new FakeGit());

    Assert.True(vm.IsExcluded(Path.Combine(@"C:\elsewhere", "notes.md")));
  }

  [Fact]
  public async Task Start_IsIdempotent_AndRunsTheFirstRead()
  {
    FakeGit git = new()
    {
      Snapshot = Result.Success(new GitRepositorySnapshot(
          "master", false, null, 0, 0, null, [], [File("a.cs")], [], [])),
    };
    using GitViewViewModel vm = Build(git);

    vm.Start();
    vm.Start();

    await WaitForAsync(() => vm.ChangeGroups.Count == 1);
    _ = Assert.Single(vm.ChangeGroups);
  }

  [Fact]
  public async Task Start_WhenAlreadyStarted_ReadsAgain()
  {
    FakeGit git = new();
    using GitViewViewModel vm = Build(git);

    vm.Start();
    await WaitForAsync(() => git.SnapshotReads >= 1);
    vm.Start();

    await WaitForAsync(() => git.SnapshotReads >= 2);
    Assert.True(git.SnapshotReads >= 2);
  }

  private static Task WaitForAsync(Func<bool> condition) => WaitForAsync(condition, TestCeiling.Value);

  private static async Task WaitForAsync(Func<bool> condition, TimeSpan timeout)
  {
    DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
    while (DateTimeOffset.UtcNow < deadline)
    {
      if (condition())
      {
        return;
      }

      await Task.Delay(20, TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    Assert.Fail("the condition never became true within the ceiling.");
  }
}
