using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;
using LibGit2Sharp;

namespace eThangAgent.FileSystem.ACL.Tests;

// Test helpers: sync temp-file IO and best-effort cleanup are deliberate.
#pragma warning disable CA1849 // Call async methods when in an async method
#pragma warning disable CA1031 // Do not catch general exception types

/// <summary>The libgit2-backed repository access, driven against real temporary repositories.
///     <para>NO PROCESS TIER: the library is in-process native code, so these run in the fast
///     loop. The repositories are built with the same library the subject uses, so a setup
///     failure is a library failure rather than a missing git on PATH.</para></summary>
public sealed class LibGit2RepositoryAccessTests : IDisposable
{
  private readonly string _root;

  public LibGit2RepositoryAccessTests()
  {
    _root = Path.Combine(TestTempRoot.Root, "ethang-libgit2-" + Guid.NewGuid().ToString("N"));
    _ = Directory.CreateDirectory(_root);
  }

  public void Dispose()
  {
    _access.Dispose();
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

  private static Signature Sig => new("Test", "test@example.com", DateTimeOffset.Now);

  private readonly LibGit2RepositoryAccess _access = new();

  private void InitRepo() => Repository.Init(_root);

  private void Write(string relative, string content)
  {
    string full = Path.Combine(_root, relative);
    string? dir = Path.GetDirectoryName(full);
    if (!string.IsNullOrEmpty(dir))
    {
      _ = Directory.CreateDirectory(dir);
    }

    File.WriteAllText(full, content);
  }

  private Commit CommitAll(string message)
  {
    using Repository repo = new(_root);
    Commands.Stage(repo, "*");
    return repo.Commit(message, Sig, Sig);
  }

  private void Stage(string relative)
  {
    using Repository repo = new(_root);
    Commands.Stage(repo, relative);
  }

  [Fact]
  public async Task GetSnapshotAsync_NotARepository_FailsWithNotAGitRepository()
  {
    Result<GitRepositorySnapshot> r = await _access.GetSnapshotAsync(_root, TestContext.Current.CancellationToken);

    Assert.False(r.IsSuccess);
    Assert.Equal("NotAGitRepository", r.Error.Code);
  }

  [Fact]
  public async Task GetSnapshotAsync_CleanRepo_ReportsBranchAndNoChanges()
  {
    InitRepo();
    Write("a.txt", "one\n");
    _ = CommitAll("init");

    Result<GitRepositorySnapshot> r = await _access.GetSnapshotAsync(_root, TestContext.Current.CancellationToken);

    Assert.True(r.IsSuccess);
    Assert.Equal("master", r.Value.Branch);
    Assert.False(r.Value.IsDetached);
    Assert.NotNull(r.Value.HeadCommit);
    Assert.Equal("init", r.Value.HeadCommit.Subject);
    Assert.Empty(r.Value.Staged);
    Assert.Empty(r.Value.Unstaged);
    Assert.Empty(r.Value.Untracked);
    Assert.Empty(r.Value.Conflicted);
  }

  [Fact]
  public async Task GetSnapshotAsync_UnbornHead_ReportsNoHeadCommit()
  {
    InitRepo();

    Result<GitRepositorySnapshot> r = await _access.GetSnapshotAsync(_root, TestContext.Current.CancellationToken);

    Assert.True(r.IsSuccess);
    Assert.Null(r.Value.HeadCommit);
  }

  [Fact]
  public async Task GetSnapshotAsync_UntrackedFile_AppearsWithItsLineCount()
  {
    InitRepo();
    Write("new.txt", "one\ntwo\nthree\n");

    Result<GitRepositorySnapshot> r = await _access.GetSnapshotAsync(_root, TestContext.Current.CancellationToken);

    Assert.True(r.IsSuccess);
    GitWorkingFile file = Assert.Single(r.Value.Untracked);
    Assert.Equal("new.txt", file.Path);
    Assert.Equal(GitFileState.Untracked, file.State);
    Assert.Equal(3, file.Additions);
    Assert.Equal(0, file.Deletions);
  }

  [Fact]
  public async Task GetSnapshotAsync_StagedAndUnstagedChanges_SplitByWhereTheySit()
  {
    InitRepo();
    Write("staged.txt", "one\n");
    Write("unstaged.txt", "one\n");
    _ = CommitAll("init");

    Write("staged.txt", "one\ntwo\n");
    Stage("staged.txt");
    Write("unstaged.txt", "one\ntwo\n");

    Result<GitRepositorySnapshot> r = await _access.GetSnapshotAsync(_root, TestContext.Current.CancellationToken);

    Assert.True(r.IsSuccess);
    GitWorkingFile staged = Assert.Single(r.Value.Staged);
    Assert.Equal("staged.txt", staged.Path);
    Assert.Equal(GitFileState.Modified, staged.State);
    Assert.Equal(1, staged.Additions);
    GitWorkingFile unstaged = Assert.Single(r.Value.Unstaged);
    Assert.Equal("unstaged.txt", unstaged.Path);
    Assert.Equal(1, unstaged.Additions);
  }

  [Fact]
  public async Task GetSnapshotAsync_DeletedFile_ReportsDeletion()
  {
    InitRepo();
    Write("gone.txt", "one\ntwo\n");
    _ = CommitAll("init");
    File.Delete(Path.Combine(_root, "gone.txt"));

    Result<GitRepositorySnapshot> r = await _access.GetSnapshotAsync(_root, TestContext.Current.CancellationToken);

    Assert.True(r.IsSuccess);
    GitWorkingFile file = Assert.Single(r.Value.Unstaged);
    Assert.Equal(GitFileState.Deleted, file.State);
    Assert.Equal(2, file.Deletions);
  }

  [Fact]
  public async Task GetSnapshotAsync_RenamedFile_CarriesTheOldPath()
  {
    InitRepo();
    Write("old.txt", "one\ntwo\nthree\nfour\nfive\n");
    _ = CommitAll("init");
    File.Move(Path.Combine(_root, "old.txt"), Path.Combine(_root, "new.txt"));
    Stage("old.txt");
    Stage("new.txt");

    Result<GitRepositorySnapshot> r = await _access.GetSnapshotAsync(_root, TestContext.Current.CancellationToken);

    Assert.True(r.IsSuccess);
    GitWorkingFile file = Assert.Single(r.Value.Staged);
    Assert.Equal(GitFileState.Renamed, file.State);
    Assert.Equal("new.txt", file.Path);
    Assert.Equal("old.txt", file.OldPath);
  }

  [Fact]
  public async Task GetSnapshotAsync_DetachedHead_ReportsDetached()
  {
    InitRepo();
    Write("a.txt", "one\n");
    string firstSha = CommitAll("init").Sha;
    Write("a.txt", "two\n");
    _ = CommitAll("second");
    using (Repository repo = new(_root))
    {
      _ = Commands.Checkout(repo, repo.Lookup<Commit>(firstSha), new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.Force });
    }

    Result<GitRepositorySnapshot> r = await _access.GetSnapshotAsync(_root, TestContext.Current.CancellationToken);

    Assert.True(r.IsSuccess);
    Assert.True(r.Value.IsDetached);
    Assert.Equal("(detached)", r.Value.Branch);
  }

  [Fact]
  public async Task GetSnapshotAsync_AheadOfUpstream_CountsAhead()
  {
    InitRepo();
    Write("a.txt", "one\n");
    string firstSha = CommitAll("init").Sha;
    using (Repository repo = new(_root))
    {
      _ = repo.Network.Remotes.Add("origin", "https://example.invalid/repo.git");
      _ = repo.Refs.Add("refs/remotes/origin/master", repo.Lookup<Commit>(firstSha).Id);
      _ = repo.Branches.Update(repo.Head, b => b.TrackedBranch = "refs/remotes/origin/master");
    }

    Write("a.txt", "two\n");
    _ = CommitAll("second");
    Write("a.txt", "three\n");
    _ = CommitAll("third");

    Result<GitRepositorySnapshot> r = await _access.GetSnapshotAsync(_root, TestContext.Current.CancellationToken);

    Assert.True(r.IsSuccess);
    Assert.Equal("origin/master", r.Value.Upstream);
    Assert.Equal(2, r.Value.AheadBy);
    Assert.Equal(0, r.Value.BehindBy);
  }

  [Fact]
  public async Task GetHistoryAsync_ReturnsNewestFirst_AndPages()
  {
    InitRepo();
    Write("a.txt", "1\n");
    _ = CommitAll("one");
    Write("a.txt", "2\n");
    _ = CommitAll("two");
    Write("a.txt", "3\n");
    _ = CommitAll("three");

    Result<GitHistoryPage> first = await _access.GetHistoryAsync(_root, null, 2, TestContext.Current.CancellationToken);

    Assert.True(first.IsSuccess);
    Assert.Equal(["three", "two"], first.Value.Entries.Select(e => e.Subject));
    Assert.True(first.Value.HasMore);

    Result<GitHistoryPage> second = await _access.GetHistoryAsync(
        _root, first.Value.Entries[^1].Sha, 2, TestContext.Current.CancellationToken);

    Assert.True(second.IsSuccess);
    Assert.Equal(["one"], second.Value.Entries.Select(e => e.Subject));
    Assert.False(second.Value.HasMore);
  }

  [Fact]
  public async Task GetHistoryAsync_EmptyRepository_ReturnsNoEntries()
  {
    InitRepo();

    Result<GitHistoryPage> page = await _access.GetHistoryAsync(_root, null, 10, TestContext.Current.CancellationToken);

    Assert.True(page.IsSuccess);
    Assert.Empty(page.Value.Entries);
    Assert.False(page.Value.HasMore);
  }

  [Fact]
  public async Task GetCommitAsync_ReturnsTheFilesTheCommitChanged()
  {
    InitRepo();
    Write("a.txt", "one\n");
    _ = CommitAll("init");
    Write("a.txt", "one\ntwo\n");
    Write("b.txt", "new\n");
    Commit second = CommitAll("second");

    Result<GitCommitDetail> r = await _access.GetCommitAsync(_root, second.Sha, TestContext.Current.CancellationToken);

    Assert.True(r.IsSuccess);
    Assert.Equal("second", r.Value.Subject);
    Assert.Equal(2, r.Value.Files.Count);
    GitWorkingFile b = r.Value.Files.Single(f => f.Path == "b.txt");
    Assert.Equal(GitFileState.Added, b.State);
    GitWorkingFile a = r.Value.Files.Single(f => f.Path == "a.txt");
    Assert.Equal(GitFileState.Modified, a.State);
    Assert.Equal(1, a.Additions);
  }

  [Fact]
  public async Task GetWorkingFilePatchAsync_Unstaged_CarriesBothLineNumbers()
  {
    InitRepo();
    Write("a.txt", "one\ntwo\nthree\n");
    _ = CommitAll("init");
    Write("a.txt", "one\nTWO\nthree\n");

    Result<GitFilePatch> r = await _access.GetWorkingFilePatchAsync(
        _root, GitPatchScope.Unstaged, "a.txt", TestContext.Current.CancellationToken);

    Assert.True(r.IsSuccess);
    Assert.False(r.Value.IsBinary);
    Assert.Equal(1, r.Value.Additions);
    Assert.Equal(1, r.Value.Deletions);
    GitPatchLine removed = Assert.Single(r.Value.Lines, l => l.Kind == GitPatchLineKind.Removed);
    Assert.Equal(2, removed.OldLine);
    Assert.Equal(0, removed.NewLine);
    Assert.Equal("two", removed.Text);
    GitPatchLine added = Assert.Single(r.Value.Lines, l => l.Kind == GitPatchLineKind.Added);
    Assert.Equal(0, added.OldLine);
    Assert.Equal(2, added.NewLine);
    Assert.Equal("TWO", added.Text);
    GitPatchLine context = Assert.Single(r.Value.Lines, l => l.Kind == GitPatchLineKind.Context && l.Text == "three");
    Assert.Equal(3, context.OldLine);
    Assert.Equal(3, context.NewLine);
    Assert.Contains(r.Value.Lines, l => l.Kind == GitPatchLineKind.Hunk);
  }

  [Fact]
  public async Task GetWorkingFilePatchAsync_Staged_ReadsAgainstHead()
  {
    InitRepo();
    Write("a.txt", "one\n");
    _ = CommitAll("init");
    Write("a.txt", "one\ntwo\n");
    Stage("a.txt");

    Result<GitFilePatch> r = await _access.GetWorkingFilePatchAsync(
        _root, GitPatchScope.Staged, "a.txt", TestContext.Current.CancellationToken);

    Assert.True(r.IsSuccess);
    GitPatchLine added = Assert.Single(r.Value.Lines, l => l.Kind == GitPatchLineKind.Added);
    Assert.Equal("two", added.Text);
  }

  [Fact]
  public async Task GetWorkingFilePatchAsync_Untracked_IsTheWholeFileAsAdditions()
  {
    InitRepo();
    Write("new.txt", "one\ntwo\n");

    Result<GitFilePatch> r = await _access.GetWorkingFilePatchAsync(
        _root, GitPatchScope.Unstaged, "new.txt", TestContext.Current.CancellationToken);

    Assert.True(r.IsSuccess);
    Assert.Equal(2, r.Value.Additions);
    Assert.Equal(0, r.Value.Deletions);
    Assert.Equal(["one", "two"], r.Value.Lines.Where(l => l.Kind == GitPatchLineKind.Added).Select(l => l.Text));
    Assert.Equal([1, 2], r.Value.Lines.Where(l => l.Kind == GitPatchLineKind.Added).Select(l => l.NewLine));
  }

  [Fact]
  public async Task GetWorkingFilePatchAsync_BinaryFile_ReportsBinary()
  {
    InitRepo();
    Write("a.txt", "one\n");
    _ = CommitAll("init");
    byte[] bytes = [0, 1, 2, 0, 3, 4, 0, 5];
    await File.WriteAllBytesAsync(Path.Combine(_root, "blob.bin"), bytes, TestContext.Current.CancellationToken);

    Result<GitFilePatch> r = await _access.GetWorkingFilePatchAsync(
        _root, GitPatchScope.Unstaged, "blob.bin", TestContext.Current.CancellationToken);

    Assert.True(r.IsSuccess);
    Assert.True(r.Value.IsBinary);
    Assert.Empty(r.Value.Lines);
  }

  [Fact]
  public async Task GetCommitFilePatchAsync_ReturnsTheCommitsPatch()
  {
    InitRepo();
    Write("a.txt", "one\n");
    _ = CommitAll("init");
    Write("a.txt", "one\ntwo\n");
    Commit second = CommitAll("second");

    Result<GitFilePatch> r = await _access.GetCommitFilePatchAsync(
        _root, second.Sha, "a.txt", TestContext.Current.CancellationToken);

    Assert.True(r.IsSuccess);
    GitPatchLine added = Assert.Single(r.Value.Lines, l => l.Kind == GitPatchLineKind.Added);
    Assert.Equal("two", added.Text);
  }

  [Fact]
  public async Task GetSnapshotAsync_RepositoryThatFailsTwice_ReturnsAFailureInsteadOfThrowing()
  {
    InitRepo();
    Write("a.txt", "one\n");
    _ = CommitAll("init");
    Result<GitRepositorySnapshot> warm = await _access.GetSnapshotAsync(_root, TestContext.Current.CancellationToken);
    Assert.True(warm.IsSuccess);

    await File.WriteAllTextAsync(Path.Combine(_root, ".git", "HEAD"), "not a ref\n", TestContext.Current.CancellationToken);

    Result<GitRepositorySnapshot> r = await _access.GetSnapshotAsync(_root, TestContext.Current.CancellationToken);

    Assert.False(r.IsSuccess);
    Assert.Equal("GitError", r.Error.Code);
  }

  [Fact]
  public async Task GetBranchAsync_DetachedHead_ReportsDetached()
  {
    InitRepo();
    Write("a.txt", "one\n");
    string firstSha = CommitAll("init").Sha;
    using (Repository repo = new(_root))
    {
      _ = Commands.Checkout(repo, repo.Lookup<Commit>(firstSha), new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.Force });
    }

    Result<string> r = await _access.GetBranchAsync(_root, TestContext.Current.CancellationToken);

    Assert.True(r.IsSuccess);
    Assert.Equal("(detached)", r.Value);
  }

  [Fact]
  public async Task GetBlameAsync_ReportsEachLineWithItsCommitAndAuthor()
  {
    InitRepo();
    Write("a.txt", "one\ntwo\n");
    Commit first = CommitAll("init");
    Write("a.txt", "one\nchanged\n");
    Commit second = CommitAll("edit");

    Result<GitBlame> r = await _access.GetBlameAsync(_root, "a.txt", TestContext.Current.CancellationToken);

    Assert.True(r.IsSuccess, r.Error?.Message);
    Assert.Equal(2, r.Value.Lines.Count);
    Assert.Equal("one", r.Value.Lines[0].Text);
    Assert.Equal(first.Sha, r.Value.Lines[0].Sha);
    Assert.Equal("changed", r.Value.Lines[1].Text);
    Assert.Equal(second.Sha, r.Value.Lines[1].Sha);
    Assert.Equal(2, r.Value.Lines[1].LineNumber);
    Assert.Equal("Test", r.Value.Lines[1].Author);
  }

  /// <summary>Disposing the access while a read is in flight must not dispose the handle
  ///     libgit2 is using: the read either finishes against the handle or is refused as
  ///     disposed, and the process never touches a released handle.</summary>
  [Fact]
  public async Task Dispose_WhileAReadIsInFlight_LeavesTheHandleAliveUntilTheReadEnds()
  {
    InitRepo();
    for (int i = 0; i < 200; i++)
    {
      Write($"bulk/f{i}.txt", $"content {i}\n");
    }

    _ = CommitAll("bulk");

    for (int i = 0; i < 10; i++)
    {
      using LibGit2RepositoryAccess access = new();
      Task<Result<GitRepositorySnapshot>> read = access.GetSnapshotAsync(_root, TestContext.Current.CancellationToken);
      access.Dispose();

      try
      {
        Result<GitRepositorySnapshot> r = await read.ConfigureAwait(true);
        Assert.True(r.IsSuccess, r.Error?.Message);
      }
      catch (ObjectDisposedException)
      {
        // The read had not reached the handle before the access was disposed.
      }
    }
  }

  [Fact]
  public async Task GetSnapshotAsync_AfterDispose_IsRefused()
  {
    InitRepo();
    LibGit2RepositoryAccess access = new();
    access.Dispose();

    _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => access.GetSnapshotAsync(_root, TestContext.Current.CancellationToken));
  }

  /// <summary>The library refuses a repository whose directory another account owns - a
  ///     Windows directory owned by BUILTIN\Administrators is the ordinary case - and that
  ///     refusal is what the open path retries past. Every other library failure keeps its
  ///     error.</summary>
  /// <param name="message">The library's failure text.</param>
  /// <param name="expected">Whether it is the ownership refusal.</param>
  [Theory]
  [InlineData("repository path 'C:/work/repo' is not owned by current user", true)]
  [InlineData("repository path 'C:/work/repo' is not a git repository", false)]
  [InlineData("object not found - no match for id", false)]
  public void Ownership_Refusal_Is_Classified_By_The_Librarys_Message(string message, bool expected)
  {
    LibGit2SharpException exception = new(message);

    Assert.Equal(expected, LibGit2RepositoryAccess.IsOwnershipRefusal(exception));
  }
}
