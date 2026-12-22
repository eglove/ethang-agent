using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The Git view's live watch, driven against a REAL directory and a real
///     <see cref="FileSystemWatcher"/>: an edit made by another program shows up, a build
///     under bin/obj does not cause a refresh storm, and a write under .git refreshes on its
///     own signal.
///     <para>The git seam is faked so the assertions measure the WATCH, not the read's own
///     latency. The real ACL is covered by LibGit2RepositoryAccessTests.</para></summary>
public sealed class GitViewWatchTests : IDisposable
{
  private readonly string _root;

  public GitViewWatchTests()
  {
    _root = Path.Combine(TestTempRoot.Root, "ethang-gitview-" + Guid.NewGuid().ToString("N"));
    _ = Directory.CreateDirectory(_root);
  }

  public void Dispose()
  {
    try
    {
      Directory.Delete(_root, true);
    }
    catch (IOException)
    {
      // best-effort temp cleanup: a watcher may still hold a handle
    }
    catch (UnauthorizedAccessException)
    {
      // best-effort temp cleanup
    }
  }

  /// <summary>Counts reads so the storm assertion can tell one refresh from fifty.</summary>
  private sealed class CountingGit : IGitRepositoryAccess
  {
    private int _reads;

    public int Reads => Volatile.Read(ref _reads);

    public Task<Result<GitRepositorySnapshot>> GetSnapshotAsync(string repoPath, CancellationToken ct = default)
    {
      _ = Interlocked.Increment(ref _reads);
      return Task.FromResult(Result.Success(new GitRepositorySnapshot(
          "master", false, null, 0, 0, null, [], [new GitWorkingFile("a.txt", GitFileState.Modified, 1, 0)], [], [])));
    }

    public Task<Result<string>> GetBranchAsync(string repoPath, CancellationToken ct = default)
        => Task.FromResult(Result.Success("master"));

    public Task<Result<GitHistoryPage>> GetHistoryAsync(
        string repoPath, string? fromSha, int take, CancellationToken ct = default)
        => Task.FromResult(Result.Success(new GitHistoryPage([], false)));

    public Task<Result<GitCommitDetail>> GetCommitAsync(
        string repoPath, string sha, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<GitCommitDetail>(new DomainError("GitError", "unused")));

    public Task<Result<GitFilePatch>> GetWorkingFilePatchAsync(
        string repoPath, GitPatchScope scope, string path, CancellationToken ct = default)
        => Task.FromResult(Result.Success(new GitFilePatch(path, GitFileState.Modified, false, false, 0, 0, [])));

    public Task<Result<GitFilePatch>> GetCommitFilePatchAsync(
        string repoPath, string sha, string path, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<GitFilePatch>(new DomainError("GitError", "unused")));

    public Task<Result<GitBlame>> GetBlameAsync(
        string repoPath, string path, CancellationToken ct = default)
        => Task.FromResult(Result.Success(new GitBlame([])));
  }

  private GitViewViewModel Build(IGitRepositoryAccess git) => new(_root, git, render => render());

  [Fact]
  public async Task EditingAFile_RefreshesTheView()
  {
    CountingGit git = new();
    using GitViewViewModel vm = Build(git);
    vm.Start();
    await WaitForAsync(() => git.Reads >= 1);
    int baseline = git.Reads;

    // Stand in for another editor: a plain write, no notification from this process.
    await File.WriteAllTextAsync(Path.Combine(_root, "a.txt"), "edited elsewhere",
        TestContext.Current.CancellationToken);

    await WaitForAsync(() => git.Reads > baseline);
    Assert.True(git.Reads > baseline, "an edit in another program must refresh the view.");
  }

  [Fact]
  public async Task WritingUnderDotGit_RefreshesTheView()
  {
    CountingGit git = new();
    string gitDir = Path.Combine(_root, ".git");
    _ = Directory.CreateDirectory(gitDir);
    using GitViewViewModel vm = Build(git);
    vm.Start();
    await WaitForAsync(() => git.Reads >= 1);
    int baseline = git.Reads;

    // A staging or a commit writes under .git and leaves the working tree untouched.
    await File.WriteAllTextAsync(Path.Combine(gitDir, "index"), "staged",
        TestContext.Current.CancellationToken);

    await WaitForAsync(() => git.Reads > baseline);
    Assert.True(git.Reads > baseline, "a write under .git must refresh the view.");
  }

  [Fact]
  public async Task ABuildUnderBinAndObj_DoesNotCauseARefreshStorm()
  {
    CountingGit git = new();
    using GitViewViewModel vm = Build(git);
    vm.Start();
    await WaitForAsync(() => git.Reads >= 1);
    int baseline = git.Reads;

    // A build writes many files under bin/ and obj/. None of them may refresh.
    foreach (string dir in new[] { "bin", "obj", Path.Combine("node_modules", "pkg") })
    {
      string full = Path.Combine(_root, dir);
      _ = Directory.CreateDirectory(full);
      for (int i = 0; i < 20; i++)
      {
        await File.WriteAllTextAsync(Path.Combine(full, $"artifact{i}.dll"), "x",
            TestContext.Current.CancellationToken);
      }
    }

    // Give the watcher longer than the debounce to prove the ABSENCE of a refresh.
    await Task.Delay(700, TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.Equal(baseline, git.Reads);
  }

  [Fact]
  public async Task ManyEditsInOneBurst_CollapseIntoOneRefresh()
  {
    CountingGit git = new();
    using GitViewViewModel vm = Build(git);
    vm.Start();
    await WaitForAsync(() => git.Reads >= 1);
    int baseline = git.Reads;

    // The burst is the notifications themselves: fifteen changes reported back to back is what
    // one edit burst produces. Driving them directly keeps the count a property of the
    // coalescing rather than of how fast the machine delivers filesystem events.
    for (int i = 0; i < 15; i++)
    {
      vm.RequestRefresh();
    }

    await WaitForAsync(() => git.Reads > baseline);
    await Task.Delay(600, TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.InRange(git.Reads - baseline, 1, 2);
  }

  [Fact]
  public async Task AChangeDuringARefresh_IsReadAfterItFinishes()
  {
    BlockingGit git = new();
    using GitViewViewModel vm = Build(git);
    vm.Start();
    await WaitForAsync(() => git.Reads == 1);

    await File.WriteAllTextAsync(Path.Combine(_root, "a.txt"), "edited elsewhere",
        TestContext.Current.CancellationToken);
    await Task.Delay(400, TestContext.Current.CancellationToken).ConfigureAwait(true);
    git.ReleaseFirst();

    await WaitForAsync(() => git.Reads >= 2);
    Assert.True(git.Reads >= 2, "a change that lands during a refresh must be read after it finishes.");
  }

  /// <summary>Holds the first snapshot read open until the test releases it, so a change can be
  ///     made while a refresh is in flight.</summary>
  private sealed class BlockingGit : IGitRepositoryAccess
  {
    private readonly TaskCompletionSource _first = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _reads;

    public int Reads => Volatile.Read(ref _reads);

    public void ReleaseFirst() => _first.TrySetResult();

    public async Task<Result<GitRepositorySnapshot>> GetSnapshotAsync(string repoPath, CancellationToken ct = default)
    {
      int read = Interlocked.Increment(ref _reads);
      if (read == 1)
      {
        await _first.Task.ConfigureAwait(true);
      }

      return Result.Success(new GitRepositorySnapshot(
          "master", false, null, 0, 0, null, [], [new GitWorkingFile("a.txt", GitFileState.Modified, 1, 0)], [], []));
    }

    public Task<Result<string>> GetBranchAsync(string repoPath, CancellationToken ct = default)
        => Task.FromResult(Result.Success("master"));

    public Task<Result<GitHistoryPage>> GetHistoryAsync(
        string repoPath, string? fromSha, int take, CancellationToken ct = default)
        => Task.FromResult(Result.Success(new GitHistoryPage([], false)));

    public Task<Result<GitCommitDetail>> GetCommitAsync(
        string repoPath, string sha, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<GitCommitDetail>(new DomainError("GitError", "unused")));

    public Task<Result<GitFilePatch>> GetWorkingFilePatchAsync(
        string repoPath, GitPatchScope scope, string path, CancellationToken ct = default)
        => Task.FromResult(Result.Success(new GitFilePatch(path, GitFileState.Modified, false, false, 0, 0, [])));

    public Task<Result<GitFilePatch>> GetCommitFilePatchAsync(
        string repoPath, string sha, string path, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<GitFilePatch>(new DomainError("GitError", "unused")));

    public Task<Result<GitBlame>> GetBlameAsync(
        string repoPath, string path, CancellationToken ct = default)
        => Task.FromResult(Result.Success(new GitBlame([])));
  }

  [Fact]
  public async Task NotARepository_RendersAnEmptyState_NotAnError()
  {
    using GitViewViewModel vm = Build(new NotARepoGit());

    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    Assert.Equal("This workspace is not a git repository.", vm.EmptyReason);
    Assert.Empty(vm.ChangeGroups);
    Assert.Null(vm.Diff.Error);
  }

  private sealed class NotARepoGit : IGitRepositoryAccess
  {
    public Task<Result<GitRepositorySnapshot>> GetSnapshotAsync(string repoPath, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<GitRepositorySnapshot>(
            new DomainError("NotAGitRepository", $"Not a git repository: {repoPath}")));

    public Task<Result<string>> GetBranchAsync(string repoPath, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<string>(
            new DomainError("NotAGitRepository", $"Not a git repository: {repoPath}")));

    public Task<Result<GitHistoryPage>> GetHistoryAsync(
        string repoPath, string? fromSha, int take, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<GitHistoryPage>(
            new DomainError("NotAGitRepository", $"Not a git repository: {repoPath}")));

    public Task<Result<GitCommitDetail>> GetCommitAsync(
        string repoPath, string sha, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<GitCommitDetail>(
            new DomainError("NotAGitRepository", $"Not a git repository: {repoPath}")));

    public Task<Result<GitFilePatch>> GetWorkingFilePatchAsync(
        string repoPath, GitPatchScope scope, string path, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<GitFilePatch>(
            new DomainError("NotAGitRepository", $"Not a git repository: {repoPath}")));

    public Task<Result<GitFilePatch>> GetCommitFilePatchAsync(
        string repoPath, string sha, string path, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<GitFilePatch>(
            new DomainError("NotAGitRepository", $"Not a git repository: {repoPath}")));

    public Task<Result<GitBlame>> GetBlameAsync(
        string repoPath, string path, CancellationToken ct = default)
        => Task.FromResult(Result.Success(new GitBlame([])));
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
