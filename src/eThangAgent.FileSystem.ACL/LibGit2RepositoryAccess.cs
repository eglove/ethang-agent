using System.Collections.Concurrent;
using System.Globalization;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using LibGit2Sharp;

namespace eThangAgent.FileSystem.ACL;

/// <summary>Repository access over libgit2 (LibGit2Sharp), in-process: no git executable is
///     spawned and no repository state is ever written.
///     <para>ONE HANDLE PER REPOSITORY, SERIALISED. LibGit2Sharp objects are not thread-safe,
///     so every call for a repository runs under that repository's own gate; a handle that
///     goes stale because the repository was replaced underneath it is reopened once before
///     the failure is reported.</para></summary>
public sealed class LibGit2RepositoryAccess : IGitRepositoryAccess, IDisposable
{
  /// <summary>The most patch lines one file's patch carries. A generated file can hold
  ///     hundreds of thousands of lines, and the view renders every line it is given.
  ///     <para>A truncated patch says so through <see cref="GitFilePatch.IsTruncated"/> so the
  ///     view can name the cut rather than silently showing part of a file.</para></summary>
  internal const int MaxPatchLines = 4000;

  /// <summary>Serialises the ownership-check switch, which is process-wide.</summary>
  private static readonly Lock OwnershipGate = new();

  private readonly ConcurrentDictionary<string, Slot> _slots = new(StringComparer.OrdinalIgnoreCase);
  private int _disposed;

  /// <inheritdoc />
  public Task<Result<GitRepositorySnapshot>> GetSnapshotAsync(string repoPath, CancellationToken ct = default)
      => RunAsync(repoPath, Snapshot, ct);

  /// <inheritdoc />
  public Task<Result<string>> GetBranchAsync(string repoPath, CancellationToken ct = default)
      => RunAsync(repoPath, BranchName, ct);

  /// <inheritdoc />
  public Task<Result<GitHistoryPage>> GetHistoryAsync(
      string repoPath, string? fromSha, int take, CancellationToken ct = default)
  {
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);
    return RunAsync(repoPath, repo => History(repo, fromSha, take), ct);
  }

  /// <inheritdoc />
  public Task<Result<GitCommitDetail>> GetCommitAsync(string repoPath, string sha, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(sha);
    return RunAsync(repoPath, repo => CommitDetail(repo, sha), ct);
  }

  /// <inheritdoc />
  public Task<Result<GitFilePatch>> GetWorkingFilePatchAsync(
      string repoPath, GitPatchScope scope, string path, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(path);
    return RunAsync(repoPath, repo => WorkingFilePatch(repo, scope, path), ct);
  }

  /// <inheritdoc />
  public Task<Result<GitFilePatch>> GetCommitFilePatchAsync(
      string repoPath, string sha, string path, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(sha);
    ArgumentException.ThrowIfNullOrWhiteSpace(path);
    return RunAsync(repoPath, repo => CommitFilePatch(repo, sha, path), ct);
  }

  /// <inheritdoc />
  public Task<Result<GitBlame>> GetBlameAsync(string repoPath, string path, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(path);
    return RunAsync(repoPath, repo => Blame(repo, path), ct);
  }

  /// <summary>Runs one read against the repository under its gate, on a pool thread so a
  ///     caller on the UI thread is never blocked by the library's synchronous calls.</summary>
  private async Task<Result<T>> RunAsync<T>(string repoPath, Func<Repository, T> work, CancellationToken ct)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(repoPath);
    ObjectDisposedException.ThrowIf(IsDisposed, this);
    string key = Path.GetFullPath(repoPath);
    Slot slot = _slots.GetOrAdd(key, static _ => new Slot());
    await slot.Gate.WaitAsync(ct).ConfigureAwait(false);
    try
    {
      ObjectDisposedException.ThrowIf(IsDisposed, this);
      return await Task.Run(() => Execute(slot, key, repoPath, work), ct).ConfigureAwait(false);
    }
    finally
    {
      _ = slot.Gate.Release();
    }
  }

  /// <summary>Opens the handle on first use and runs <paramref name="work"/>; a library
  ///     failure reopens the handle once, because a cached handle goes stale when the
  ///     repository is replaced underneath it. A failure on the reopened handle is reported
  ///     as a failed result, never thrown.</summary>
  private static Result<T> Execute<T>(Slot slot, string key, string repoPath, Func<Repository, T> work)
  {
    try
    {
      return Result.Success(Attempt(slot, key, work));
    }
    catch (RepositoryNotFoundException)
    {
      return Result.Failure<T>(new DomainError("NotAGitRepository", $"Not a git repository: {repoPath}"));
    }
    catch (LibGit2SharpException ex)
    {
      return Result.Failure<T>(new DomainError("GitError", ex.Message));
    }
  }

  /// <summary>Runs one read against the cached handle, reopening it once when the library
  ///     refuses the handle.</summary>
  private static T Attempt<T>(Slot slot, string key, Func<Repository, T> work)
  {
    try
    {
      Repository repo = slot.Repository ??= Open(key);
      return work(repo);
    }
    catch (LibGit2SharpException)
    {
      slot.Repository?.Dispose();
      slot.Repository = null;
      Repository reopened = slot.Repository = Open(key);
      return work(reopened);
    }
  }

  /// <summary>Opens the repository containing <paramref name="path"/>. Throws
  ///     <see cref="RepositoryNotFoundException"/> when there is none.
  ///     <para>A REPOSITORY THE LIBRARY REFUSES ON OWNERSHIP IS OPENED ONCE MORE with that check
  ///     off. libgit2 refuses a repository whose directory is owned by another account - a
  ///     Windows directory owned by BUILTIN\Administrators, which is what an elevated tool
  ///     leaves behind, is the ordinary case - and the workspace is the directory the user
  ///     opened. The check guards against running a stranger's hooks and config; nothing here
  ///     runs anything, and every call on this type only reads.</para>
  ///     <para>The switch is process-wide, so the retry holds a gate and restores the previous
  ///     setting before releasing it.</para></summary>
  private static Repository Open(string path)
  {
    try
    {
      return OpenDiscovered(path);
    }
    catch (LibGit2SharpException ex) when (IsOwnershipRefusal(ex))
    {
      lock (OwnershipGate)
      {
        bool previous = GlobalSettings.GetOwnerValidation();
        GlobalSettings.SetOwnerValidation(false);
        try
        {
          return OpenDiscovered(path);
        }
        finally
        {
          GlobalSettings.SetOwnerValidation(previous);
        }
      }
    }
  }

  private static Repository OpenDiscovered(string path)
  {
    string? discovered = Repository.Discover(path);
    return string.IsNullOrEmpty(discovered)
        ? throw new RepositoryNotFoundException(path)
        : new Repository(discovered);
  }

  /// <summary>True for libgit2's refusal of a repository directory owned by another account.
  ///     </summary>
  /// <param name="exception">The library failure to classify.</param>
  internal static bool IsOwnershipRefusal(LibGit2SharpException exception)
  {
    ArgumentNullException.ThrowIfNull(exception);
    return exception.Message.Contains("is not owned by current user", StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>The checked-out branch, or '(detached)' on a detached HEAD. An unborn HEAD
  ///     still names the branch it will create.</summary>
  private static string BranchName(Repository repo)
      => repo.Info.IsHeadDetached ? "(detached)" : repo.Head.FriendlyName;

  private static GitRepositorySnapshot Snapshot(Repository repo)
  {
    Branch head = repo.Head;
    GitHeadCommit? headCommit = head.Tip is { } tip
        ? new GitHeadCommit(tip.Sha[..7], tip.MessageShort)
        : null;

    Dictionary<string, LineCounts> stagedCounts = [];
    Dictionary<string, LineCounts> workdirCounts = [];
    using (Patch staged = repo.Diff.Compare<Patch>(head.Tip?.Tree, DiffTargets.Index))
    {
      CollectCounts(staged, stagedCounts);
    }

    using (Patch workdir = repo.Diff.Compare<Patch>(null, includeUntracked: true))
    {
      CollectCounts(workdir, workdirCounts);
    }

    StatusLists lists = CollectStatus(repo, stagedCounts, workdirCounts);
    return new GitRepositorySnapshot(
        BranchName(repo),
        repo.Info.IsHeadDetached,
        head.TrackedBranch?.FriendlyName,
        head.TrackingDetails?.AheadBy ?? 0,
        head.TrackingDetails?.BehindBy ?? 0,
        headCommit,
        lists.Staged,
        lists.Unstaged,
        lists.Untracked,
        lists.Conflicted);
  }

  /// <summary>Splits the working tree's status entries by where each change sits, with the
  ///     line counts the patches already measured.</summary>
  private static StatusLists CollectStatus(
      Repository repo,
      Dictionary<string, LineCounts> stagedCounts,
      Dictionary<string, LineCounts> workdirCounts)
  {
    List<GitWorkingFile> staged = [];
    List<GitWorkingFile> unstaged = [];
    List<GitWorkingFile> untracked = [];
    List<GitWorkingFile> conflicted = [];

    RepositoryStatus status = repo.RetrieveStatus(new StatusOptions
    {
      IncludeUntracked = true,
      RecurseUntrackedDirs = true,
      DetectRenamesInIndex = true,
      DetectRenamesInWorkDir = true,
      IncludeIgnored = false,
    });

    foreach (StatusEntry entry in status)
    {
      if (entry.State == FileStatus.Ignored)
      {
        continue;
      }

      if (entry.State.HasFlag(FileStatus.Conflicted))
      {
        conflicted.Add(new GitWorkingFile(entry.FilePath, GitFileState.Conflicted, 0, 0));
        continue;
      }

      if (StagedState(entry.State) is { } stagedState)
      {
        LineCounts counts = stagedCounts.GetValueOrDefault(entry.FilePath);
        staged.Add(new GitWorkingFile(
            entry.FilePath, stagedState, counts.Additions, counts.Deletions, entry.HeadToIndexRenameDetails?.OldFilePath));
      }

      if (WorkdirState(entry.State) is { } workdirState)
      {
        LineCounts counts = workdirCounts.GetValueOrDefault(entry.FilePath);
        GitWorkingFile file = new(
            entry.FilePath, workdirState, counts.Additions, counts.Deletions, entry.IndexToWorkDirRenameDetails?.OldFilePath);
        (workdirState == GitFileState.Untracked ? untracked : unstaged).Add(file);
      }
    }

    return new StatusLists(Sorted(staged), Sorted(unstaged), Sorted(untracked), Sorted(conflicted));
  }

  private static IReadOnlyList<GitWorkingFile> Sorted(List<GitWorkingFile> files)
      => [.. files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)];

  /// <summary>The index-side states in precedence order: a rename outranks the addition it
  ///     also is, because 'renamed' is the fact a reader needs.</summary>
  private static readonly (FileStatus Flag, GitFileState State)[] StagedFlags =
  [
    (FileStatus.RenamedInIndex, GitFileState.Renamed),
    (FileStatus.NewInIndex, GitFileState.Added),
    (FileStatus.DeletedFromIndex, GitFileState.Deleted),
    (FileStatus.TypeChangeInIndex, GitFileState.TypeChanged),
    (FileStatus.ModifiedInIndex, GitFileState.Modified),
  ];

  /// <summary>The working-tree-side states in precedence order.</summary>
  private static readonly (FileStatus Flag, GitFileState State)[] WorkdirFlags =
  [
    (FileStatus.RenamedInWorkdir, GitFileState.Renamed),
    (FileStatus.NewInWorkdir, GitFileState.Untracked),
    (FileStatus.DeletedFromWorkdir, GitFileState.Deleted),
    (FileStatus.TypeChangeInWorkdir, GitFileState.TypeChanged),
    (FileStatus.ModifiedInWorkdir, GitFileState.Modified),
  ];

  private static GitFileState? StagedState(FileStatus state) => Match(state, StagedFlags);

  private static GitFileState? WorkdirState(FileStatus state) => Match(state, WorkdirFlags);

  private static GitFileState? Match(FileStatus state, (FileStatus Flag, GitFileState State)[] flags)
  {
    foreach ((FileStatus flag, GitFileState mapped) in flags)
    {
      if (state.HasFlag(flag))
      {
        return mapped;
      }
    }

    return null;
  }

  private static GitHistoryPage History(Repository repo, string? fromSha, int take)
  {
    bool paged = fromSha is { Length: > 0 };
    Commit? start = paged
        ? repo.Lookup<Commit>(fromSha) ?? throw new LibGit2SharpException($"No such commit: {fromSha}")
        : repo.Head.Tip;
    return start is null
        ? new GitHistoryPage([], false)
        : HistoryFrom(repo, start, skipFirst: paged, take);
  }

  /// <summary>Walks the commits reachable from <paramref name="start"/>, newest first. A paged
  ///     request names the last commit the caller already has, so that commit is skipped and
  ///     the page begins at the one before it.</summary>
  private static GitHistoryPage HistoryFrom(Repository repo, Commit start, bool skipFirst, int take)
  {
    CommitFilter filter = new()
    {
      IncludeReachableFrom = start,
      SortBy = CommitSortStrategies.Topological | CommitSortStrategies.Time,
    };

    List<GitHistoryEntry> entries = [];
    bool hasMore = false;
    bool skipping = skipFirst;
    foreach (Commit commit in repo.Commits.QueryBy(filter))
    {
      if (skipping)
      {
        skipping = false;
        continue;
      }

      if (entries.Count == take)
      {
        hasMore = true;
        break;
      }

      entries.Add(new GitHistoryEntry(
          commit.Sha,
          commit.Sha[..7],
          commit.MessageShort,
          commit.Author.Name,
          commit.Author.When,
          commit.Parents.Count() > 1));
    }

    return new GitHistoryPage(entries, hasMore);
  }

  private static GitCommitDetail CommitDetail(Repository repo, string sha)
  {
    Commit commit = repo.Lookup<Commit>(sha)
        ?? throw new LibGit2SharpException($"No such commit: {sha}");
    Tree? parentTree = commit.Parents.FirstOrDefault()?.Tree;
    using Patch patch = repo.Diff.Compare<Patch>(parentTree, commit.Tree);
    List<GitWorkingFile> files = [.. patch
        .Select(change => new GitWorkingFile(
            change.Path,
            StateOf(change.Status),
            change.LinesAdded,
            change.LinesDeleted,
            change.OldPath))
        .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)];

    return new GitCommitDetail(
        commit.Sha,
        commit.Sha[..7],
        commit.MessageShort,
        commit.Message,
        commit.Author.Name,
        commit.Author.When,
        files);
  }

  private static GitBlame Blame(Repository repo, string path)
  {
    BlameHunkCollection hunks = repo.Blame(path);
    string fullPath = Path.Combine(repo.Info.WorkingDirectory, path);
    string[] content = File.Exists(fullPath) ? File.ReadAllLines(fullPath) : [];
    List<GitBlameLine> lines = [];
    foreach (BlameHunk hunk in hunks)
    {
      for (int i = 0; i < hunk.LineCount; i++)
      {
        int index = hunk.FinalStartLineNumber + i;
        string text = index < content.Length ? content[index] : string.Empty;
        Commit? commit = hunk.FinalCommit;
        lines.Add(new GitBlameLine(
            commit?.Sha ?? string.Empty,
            commit is null ? string.Empty : commit.Sha[..7],
            hunk.FinalSignature?.Name ?? string.Empty,
            index + 1,
            text));
      }
    }

    return new GitBlame(lines);
  }

  private static GitFilePatch WorkingFilePatch(Repository repo, GitPatchScope scope, string path)
  {
    using Patch patch = scope == GitPatchScope.Staged
        ? repo.Diff.Compare<Patch>(repo.Head.Tip?.Tree, DiffTargets.Index, [path])
        : repo.Diff.Compare<Patch>([path], includeUntracked: true);
    return ToFilePatch(path, FindChange(patch, path));
  }

  private static GitFilePatch CommitFilePatch(Repository repo, string sha, string path)
  {
    Commit commit = repo.Lookup<Commit>(sha)
        ?? throw new LibGit2SharpException($"No such commit: {sha}");
    Tree? parentTree = commit.Parents.FirstOrDefault()?.Tree;
    using Patch patch = repo.Diff.Compare<Patch>(parentTree, commit.Tree, [path]);
    return ToFilePatch(path, FindChange(patch, path));
  }

  private static PatchEntryChanges? FindChange(Patch patch, string path)
      => patch.FirstOrDefault(change => string.Equals(change.Path, path, StringComparison.Ordinal));

  /// <summary>Renders one patch entry as structured lines. An entry that is absent means the
  ///     file no longer differs on that side, which is an empty patch rather than a failure.</summary>
  private static GitFilePatch ToFilePatch(string path, PatchEntryChanges? change)
  {
    if (change is null)
    {
      return new GitFilePatch(path, GitFileState.Modified, false, false, 0, 0, []);
    }

    GitFileState state = StateOf(change.Status);
    if (change.IsBinaryComparison)
    {
      return new GitFilePatch(path, state, true, false, change.LinesAdded, change.LinesDeleted, []);
    }

    (List<GitPatchLine> lines, bool truncated) = ParsePatch(change.Patch, MaxPatchLines);
    return new GitFilePatch(path, state, false, truncated, change.LinesAdded, change.LinesDeleted, lines);
  }

  /// <summary>Splits a unified patch into lines that carry the number each line has on both
  ///     sides. Everything before the first hunk header is file bookkeeping and is dropped.
  ///     <para>A line that begins with a backslash is git's 'no newline at end of file'
  ///     marker: it annotates the line before it and is not a line of the file.</para></summary>
  internal static (List<GitPatchLine> Lines, bool Truncated) ParsePatch(string patchText, int maxLines)
  {
    List<GitPatchLine> lines = [];
    int oldLine = 0;
    int newLine = 0;
    bool inHunk = false;

    foreach (string raw in patchText.Split('\n'))
    {
      string line = raw.TrimEnd('\r');
      if (line.Length == 0)
      {
        continue;
      }

      GitPatchLine? rendered = null;
      if (line.StartsWith("@@", StringComparison.Ordinal))
      {
        inHunk = TryParseHunkHeader(line, out oldLine, out newLine);
        rendered = inHunk ? new GitPatchLine(GitPatchLineKind.Hunk, 0, 0, line) : null;
      }
      else if (inHunk)
      {
        rendered = RenderLine(line, ref oldLine, ref newLine);
      }

      if (rendered is null)
      {
        continue;
      }

      if (!Append(lines, rendered, maxLines))
      {
        return (lines, true);
      }
    }

    return (lines, false);
  }

  /// <summary>Turns one patch line into its structured form, advancing the line number of
  ///     whichever side the line occupies. Returns null for a line that is not content - the
  ///     'no newline at end of file' marker and anything else git writes between hunks.</summary>
  private static GitPatchLine? RenderLine(string line, ref int oldLine, ref int newLine)
  {
    switch (line[0])
    {
      case ' ':
        GitPatchLine context = new(GitPatchLineKind.Context, oldLine, newLine, line[1..]);
        oldLine++;
        newLine++;
        return context;
      case '-':
        return new GitPatchLine(GitPatchLineKind.Removed, oldLine++, 0, line[1..]);
      case '+':
        return new GitPatchLine(GitPatchLineKind.Added, 0, newLine++, line[1..]);
      default:
        return null;
    }
  }

  private static bool Append(List<GitPatchLine> lines, GitPatchLine line, int maxLines)
  {
    if (lines.Count >= maxLines)
    {
      return false;
    }

    lines.Add(line);
    return true;
  }

  /// <summary>Reads the starting line numbers out of a hunk header: '@@ -old[,count] +new[,count] @@'.
  ///     The counts are optional and are not needed to number the lines that follow.</summary>
  private static bool TryParseHunkHeader(string line, out int oldStart, out int newStart)
  {
    oldStart = 0;
    newStart = 0;
    if (!line.StartsWith("@@ -", StringComparison.Ordinal))
    {
      return false;
    }

    int i = 4;
    return TryReadRange(line, ref i, out oldStart)
        && Expect(line, ref i, ' ')
        && Expect(line, ref i, '+')
        && TryReadRange(line, ref i, out newStart);
  }

  /// <summary>Reads one side of a hunk header: a line number and its optional line count.</summary>
  private static bool TryReadRange(string line, ref int index, out int start)
  {
    start = 0;
    return TryReadNumber(line, ref index, out start) && SkipOptionalCount(line, ref index);
  }

  private static bool SkipOptionalCount(string line, ref int index)
  {
    if (index >= line.Length || line[index] != ',')
    {
      return true;
    }

    index++;
    return TryReadNumber(line, ref index, out _);
  }

  private static bool Expect(string line, ref int index, char expected)
  {
    if (index >= line.Length || line[index] != expected)
    {
      return false;
    }

    index++;
    return true;
  }

  private static bool TryReadNumber(string line, ref int index, out int value)
  {
    int start = index;
    while (index < line.Length && char.IsAsciiDigit(line[index]))
    {
      index++;
    }

    if (index == start)
    {
      value = 0;
      return false;
    }

    return int.TryParse(line.AsSpan(start, index - start), NumberStyles.None, CultureInfo.InvariantCulture, out value);
  }

  private static void CollectCounts(Patch patch, Dictionary<string, LineCounts> counts)
  {
    foreach (PatchEntryChanges change in patch)
    {
      counts[change.Path] = new LineCounts(change.LinesAdded, change.LinesDeleted);
    }
  }

  private static readonly Dictionary<ChangeKind, GitFileState> ChangeStates = new()
  {
    [ChangeKind.Added] = GitFileState.Added,
    [ChangeKind.Deleted] = GitFileState.Deleted,
    [ChangeKind.Renamed] = GitFileState.Renamed,
    [ChangeKind.Copied] = GitFileState.Copied,
    [ChangeKind.Untracked] = GitFileState.Untracked,
    [ChangeKind.TypeChanged] = GitFileState.TypeChanged,
    [ChangeKind.Conflicted] = GitFileState.Conflicted,
  };

  /// <summary>The file state a change kind reads as. Anything the table does not name - an
  ///     unmodified, ignored or unreadable entry - is a modification, which is the only state
  ///     the view can act on.</summary>
  private static GitFileState StateOf(ChangeKind kind)
      => ChangeStates.GetValueOrDefault(kind, GitFileState.Modified);

  private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

  public void Dispose()
  {
    if (Interlocked.Exchange(ref _disposed, 1) != 0)
    {
      return;
    }

    foreach (Slot slot in _slots.Values)
    {
      slot.Gate.Wait();
      try
      {
        slot.Repository?.Dispose();
        slot.Repository = null;
      }
      finally
      {
        _ = slot.Gate.Release();
      }

      slot.Gate.Dispose();
    }

    _slots.Clear();
  }

  private readonly record struct LineCounts(int Additions, int Deletions);

  /// <summary>One repository's handle and the gate that serialises access to it.</summary>
  private sealed class Slot
  {
    public SemaphoreSlim Gate { get; } = new(1, 1);

    public Repository? Repository { get; set; }
  }

  /// <summary>The working tree's changed files, split by where each change sits.</summary>
  private sealed record StatusLists(
      IReadOnlyList<GitWorkingFile> Staged,
      IReadOnlyList<GitWorkingFile> Unstaged,
      IReadOnlyList<GitWorkingFile> Untracked,
      IReadOnlyList<GitWorkingFile> Conflicted);
}
