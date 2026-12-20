using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>One group of the change list: its heading and the files in it.</summary>
/// <param name="Title">The heading the group renders under.</param>
/// <param name="Files">The rows the group holds.</param>
internal sealed record GitChangeGroupViewModel(string Title, IReadOnlyList<GitChangeRowViewModel> Files);

/// <summary>The workbench's Git view: the branch and its standing against its upstream, the
///     working tree's changed files, the repository's history, and the selected file's patch.
///     <para>REALTIME SOURCE: a <see cref="FileSystemWatcher"/> over the workspace root (working-tree
///     edits) and a second over <c>.git</c> (staging, commits, branch switches). A change
///     anywhere else coalesces into one refresh after <see cref="Debounce"/>.</para>
///     <para>READ-ONLY: nothing here stages, commits, or checks anything out. A workspace that
///     is not a repository renders an empty state naming why, never an error.</para></summary>
internal sealed partial class GitViewViewModel : ObservableObject, IDisposable
{
  /// <summary>Coalescing delay between a filesystem change and the refresh.</summary>
  internal static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(200);

  /// <summary>Directories under the workspace root that never trigger a refresh. A build
  ///     writes thousands of files under bin/obj, and a compile must not become a storm of
  ///     refreshes.
  ///     <para>Matched case-insensitively as whole path SEGMENTS, so 'obj' never excludes a
  ///     directory called 'objects'.</para></summary>
  internal static readonly IReadOnlyList<string> ExcludedDirectories = [".git", "bin", "obj", "node_modules"];

  /// <summary>How many commits one history page carries.</summary>
  internal const int HistoryPageSize = 50;

  /// <summary>Both separator forms, so a watcher path and a relative path are split the same
  ///     way on Windows and elsewhere.</summary>
  private static readonly char[] PathSeparators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

  private readonly string _workspaceRoot;
  private readonly TimeSpan _debounce;
  private readonly IGitRepositoryAccess? _git;
  private readonly Action<Action> _marshal;
  private readonly FileSystemWatcher? _worktreeWatcher;
  private readonly FileSystemWatcher? _gitWatcher;
  private readonly CancellationTokenSource _cancelled = new();
  private readonly Lock _gate = new();
  private bool _refreshing;
  private bool _refreshPending;
  private bool _started;
  private bool _disposed;

  /// <summary>Binds the view to a workspace root and the seams it reads through.</summary>
  /// <param name="workspaceRoot">The workspace the view is bound to.</param>
  /// <param name="git">The repository seam, or null when this host offers none.</param>
  /// <param name="marshal">Runs a render on the UI thread; inline when omitted.</param>
  /// <param name="openFile">Opens a file the diff pane names in the Files tab, or null when
  ///     this host offers none.</param>
  /// <param name="debounce">How long a change waits before it refreshes, or null for
  ///     <see cref="Debounce"/>.</param>
  public GitViewViewModel(string workspaceRoot, IGitRepositoryAccess? git, Action<Action> marshal,
      Func<string, Task>? openFile = null, TimeSpan? debounce = null)
  {
    ArgumentNullException.ThrowIfNull(workspaceRoot);
    _workspaceRoot = workspaceRoot;
    _debounce = debounce ?? Debounce;
    _git = git;
    _marshal = marshal ?? throw new ArgumentNullException(nameof(marshal));
    Diff = new GitDiffViewModel(openFile);
    _worktreeWatcher = TryCreateWatcher(workspaceRoot, OnWorktreeChanged);
    _gitWatcher = TryCreateGitWatcher(workspaceRoot);
  }

  /// <summary>The working tree's changed files, grouped by where each change sits.</summary>
  public ObservableCollection<GitChangeGroupViewModel> ChangeGroups { get; } = [];

  /// <summary>The commits the history list holds, newest first.</summary>
  public ObservableCollection<GitHistoryRowViewModel> Commits { get; } = [];

  /// <summary>The selected commit's changed files.</summary>
  public ObservableCollection<GitChangeRowViewModel> CommitFiles { get; } = [];

  /// <summary>The diff pane's state.</summary>
  public GitDiffViewModel Diff { get; }

  /// <summary>The checked-out branch's bare name, as the repository reported it.</summary>
  public string Branch { get; private set; } = "";

  /// <summary>The branch line: 'master' or 'master \u2192 origin/master' when a tracking branch
  ///     is configured.</summary>
  [ObservableProperty]
  public partial string BranchDisplay { get; private set; } = "";

  /// <summary>How the branch stands against its upstream: '2 ahead', '1 behind', or empty when
  ///     the branch tracks nothing or is level with it.</summary>
  [ObservableProperty]
  public partial string AheadBehindDisplay { get; private set; } = "";

  /// <summary>The dirty summary: 'clean', '2 untracked', '3 changed'.
  ///     A view that says nothing about dirtiness is indistinguishable from a clean tree.</summary>
  [ObservableProperty]
  public partial string DirtyDisplay { get; private set; } = "";

  /// <summary>The HEAD line: the abbreviated hash and the commit subject. Empty for a
  ///     repository with no commits yet.</summary>
  [ObservableProperty]
  public partial string HeadDisplay { get; private set; } = "";

  /// <summary>The header's right-hand status: 'watched \u00b7 workspace', or the reason the view
  ///     has nothing to show.</summary>
  [ObservableProperty]
  public partial string StatusLine { get; private set; } = "";

  /// <summary>Non-null when the workspace is not a git repository (or git could not be asked).
  ///     Renders INSTEAD of the lists - 'not a repo' and 'a clean repo' must never look the
  ///     same.</summary>
  [ObservableProperty]
  public partial string? EmptyReason { get; private set; }

  /// <summary>True when the tree has no changes at all.</summary>
  [ObservableProperty]
  public partial bool IsClean { get; private set; }

  /// <summary>True while the left column lists history rather than the working tree.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(IsChangesMode))]
  public partial bool IsHistoryMode { get; private set; }

  /// <summary>True while the left column lists the working tree's changes.</summary>
  public bool IsChangesMode => !IsHistoryMode;

  /// <summary>True while the repository holds commits older than the loaded page.</summary>
  [ObservableProperty]
  public partial bool HasMoreCommits { get; private set; }

  /// <summary>True when the history list has nothing in it.</summary>
  [ObservableProperty]
  public partial bool IsHistoryEmpty { get; private set; }

  /// <summary>The selected commit's subject, over the file list.</summary>
  [ObservableProperty]
  public partial string CommitHeading { get; private set; } = "";

  /// <summary>The selected commit's author and age, under the subject.</summary>
  [ObservableProperty]
  public partial string CommitDetail { get; private set; } = "";

  /// <summary>True while a commit is selected, so the middle column has a heading to show.</summary>
  [ObservableProperty]
  public partial bool HasCommitSelection { get; private set; }

  /// <summary>The working-tree change the diff pane is showing, or null when none is selected.</summary>
  [ObservableProperty]
  public partial GitChangeRowViewModel? SelectedChange { get; private set; }

  /// <summary>The commit the middle column is showing, or null when none is selected.</summary>
  [ObservableProperty]
  public partial GitHistoryRowViewModel? SelectedCommit { get; private set; }

  /// <summary>Starts the watch and reads the repository. Calling it again re-reads without
  ///     restarting the watch, so selecting the view always shows the repository as it is now.
  ///     <para>The read runs even when the live watch could not start, so a workspace on a
  ///     network drive still shows its status once.</para></summary>
  public void Start()
  {
    if (_disposed)
    {
      return;
    }

    if (!_started)
    {
      _started = true;
      _worktreeWatcher?.EnableRaisingEvents = true;
      _gitWatcher?.EnableRaisingEvents = true;
    }

    RequestRefresh();
  }

  /// <summary>Re-reads the snapshot and re-renders. Concurrent calls collapse into one: a
  ///     refresh already in flight would read the same state, and the watcher fires again for
  ///     anything newer.</summary>
  public async Task RefreshAsync(CancellationToken ct)
  {
    if (_disposed)
    {
      return;
    }

    if (_git is null)
    {
      await ApplyAsync(() =>
      {
        EmptyReason = "git is unavailable in this session.";
        StatusLine = "unavailable";
      }).ConfigureAwait(false);
      return;
    }

    Result<GitRepositorySnapshot> snapshot = await ReadAsync(
        () => _git.GetSnapshotAsync(_workspaceRoot, ct)).ConfigureAwait(false);
    if (!snapshot.IsSuccess)
    {
      await ApplyAsync(() => RenderUnavailable(snapshot.Error)).ConfigureAwait(false);
      return;
    }

    await ApplyAsync(() => RenderSnapshot(snapshot.Value)).ConfigureAwait(false);
    await RefreshSelectionAsync(ct).ConfigureAwait(false);
  }

  /// <summary>Shows the working tree's changes in the left column.</summary>
  public void ShowChanges()
  {
    if (_disposed)
    {
      return;
    }

    IsHistoryMode = false;
  }

  /// <summary>Shows the repository's history in the left column, loading its first page when
  ///     the list is empty.</summary>
  /// <param name="ct">Cancels the read.</param>
  public Task ShowHistoryAsync(CancellationToken ct)
  {
    if (_disposed)
    {
      return Task.CompletedTask;
    }

    IsHistoryMode = true;
    return ReloadHistoryAsync(ct);
  }

  /// <summary>Appends the next page of history to the list.</summary>
  /// <param name="ct">Cancels the read.</param>
  public async Task LoadMoreHistoryAsync(CancellationToken ct)
  {
    if (_disposed || _git is null || !HasMoreCommits || Commits.Count == 0)
    {
      return;
    }

    string from = Commits[^1].Sha;
    Result<GitHistoryPage> page = await ReadAsync(
        () => _git.GetHistoryAsync(_workspaceRoot, from, HistoryPageSize, ct)).ConfigureAwait(false);
    if (!page.IsSuccess)
    {
      return;
    }

    await ApplyAsync(() =>
    {
      foreach (GitHistoryEntry entry in page.Value.Entries)
      {
        Commits.Add(new GitHistoryRowViewModel(entry, DateTimeOffset.Now));
      }

      HasMoreCommits = page.Value.HasMore;
      IsHistoryEmpty = Commits.Count == 0;
    }).ConfigureAwait(false);
  }

  /// <summary>Selects one changed file and renders its patch.</summary>
  /// <param name="row">The row that was clicked.</param>
  /// <param name="ct">Cancels the read.</param>
  public async Task SelectChangeAsync(GitChangeRowViewModel row, CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(row);
    await ApplyAsync(() =>
    {
      foreach (GitChangeGroupViewModel group in ChangeGroups)
      {
        foreach (GitChangeRowViewModel file in group.Files)
        {
          file.IsSelected = ReferenceEquals(file, row);
        }
      }

      foreach (GitChangeRowViewModel file in CommitFiles)
      {
        file.IsSelected = ReferenceEquals(file, row);
      }

      SelectedChange = row;
      if (row.CommitSha is null)
      {
        ClearCommitSelection();
      }
    }).ConfigureAwait(false);

    await LoadChangeDiffAsync(row, ct).ConfigureAwait(false);
  }

  /// <summary>Selects one commit, loads the files it changed, and shows the first of them.</summary>
  /// <param name="row">The commit row that was clicked.</param>
  /// <param name="ct">Cancels the read.</param>
  public async Task SelectCommitAsync(GitHistoryRowViewModel row, CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(row);
    await ApplyAsync(() =>
    {
      foreach (GitHistoryRowViewModel commit in Commits)
      {
        commit.IsSelected = ReferenceEquals(commit, row);
      }

      foreach (GitChangeGroupViewModel group in ChangeGroups)
      {
        foreach (GitChangeRowViewModel file in group.Files)
        {
          file.IsSelected = false;
        }
      }

      SelectedCommit = row;
      SelectedChange = null;
    }).ConfigureAwait(false);

    await LoadCommitAsync(row, ct).ConfigureAwait(false);
  }

  /// <summary>Renders the snapshot. One marshalled block, so a partially applied snapshot is
  ///     never on screen.</summary>
  private void RenderSnapshot(GitRepositorySnapshot snapshot)
  {
    Branch = snapshot.Branch;
    BranchDisplay = snapshot.Upstream is { Length: > 0 } upstream
        ? $"{snapshot.Branch} \u2192 {upstream}"
        : snapshot.Branch;
    AheadBehindDisplay = DescribeAheadBehind(snapshot.AheadBy, snapshot.BehindBy);
    HeadDisplay = snapshot.HeadCommit is { } head
        ? $"{head.Hash} {head.Subject}".TrimEnd()
        : "(no commits yet)";

    int changed = snapshot.Staged.Count + snapshot.Unstaged.Count + snapshot.Conflicted.Count;
    int untracked = snapshot.Untracked.Count;
    DirtyDisplay = DescribeDirty(changed, untracked);
    IsClean = changed == 0 && untracked == 0;
    EmptyReason = null;
    StatusLine = "watched \u00B7 workspace";

    string? selectedKey = SelectedChange is { } selected ? KeyOf(selected) : null;
    ChangeGroups.Clear();
    AddGroup("Conflicted", snapshot.Conflicted, GitPatchScope.Unstaged);
    AddGroup("Staged", snapshot.Staged, GitPatchScope.Staged);
    AddGroup("Unstaged", snapshot.Unstaged, GitPatchScope.Unstaged);
    AddGroup("Untracked", snapshot.Untracked, GitPatchScope.Unstaged);

    SelectedChange = selectedKey is null ? null : FindRow(selectedKey);
    SelectedChange?.IsSelected = true;
  }

  /// <summary>Adds one change group when it has files. An empty group is omitted rather than
  ///     rendered as a heading over nothing.</summary>
  private void AddGroup(string title, IReadOnlyList<GitWorkingFile> files, GitPatchScope scope)
  {
    if (files.Count == 0)
    {
      return;
    }

    ChangeGroups.Add(new GitChangeGroupViewModel(
        title,
        [.. files.Select(file => new GitChangeRowViewModel(file, scope))]));
  }

  /// <summary>Finds the row for a path and scope, so a refresh can keep the selection on the
  ///     file the reader was looking at.</summary>
  private GitChangeRowViewModel? FindRow(string key)
      => ChangeGroups
          .SelectMany(group => group.Files)
          .FirstOrDefault(row => string.Equals(KeyOf(row), key, StringComparison.Ordinal));

  private static string KeyOf(GitChangeRowViewModel row) => $"{row.CommitSha}|{row.Scope}|{row.Path}";

  /// <summary>Renders a workspace that cannot be read as a git repository. The reason is
  ///     NAMED: 'not a git repository' is an empty state a person can act on, while a blank
  ///     pane is indistinguishable from a broken view.</summary>
  private void RenderUnavailable(DomainError error)
  {
    ChangeGroups.Clear();
    Commits.Clear();
    CommitFiles.Clear();
    SelectedChange = null;
    ClearCommitSelection();
    Diff.Clear("DIFF");
    Branch = string.Empty;
    BranchDisplay = string.Empty;
    AheadBehindDisplay = string.Empty;
    DirtyDisplay = string.Empty;
    HeadDisplay = string.Empty;
    IsClean = false;
    EmptyReason = error.Code == "NotAGitRepository"
        ? "This workspace is not a git repository."
        : $"git status unavailable: {error.Message}";
    StatusLine = error.Code == "NotAGitRepository" ? "no repository" : "error";
  }

  /// <summary>Re-reads whatever the diff pane is showing after a refresh.</summary>
  private async Task RefreshSelectionAsync(CancellationToken ct)
  {
    if (SelectedChange is { } row)
    {
      await LoadChangeDiffAsync(row, ct).ConfigureAwait(false);
      return;
    }

    if (IsHistoryMode)
    {
      await ReloadHistoryAsync(ct).ConfigureAwait(false);
      return;
    }

    await ApplyAsync(() => Diff.Clear("DIFF")).ConfigureAwait(false);
  }

  /// <summary>Reads the patch for one row and renders it. The result is matched to the
  ///     selection by file identity rather than row object, because a refresh rebuilds every
  ///     row and a patch that lands after one still belongs to the file the reader picked.</summary>
  private async Task LoadChangeDiffAsync(GitChangeRowViewModel row, CancellationToken ct)
  {
    if (_git is null)
    {
      return;
    }

    string key = KeyOf(row);
    Result<GitFilePatch> patch = row.CommitSha is { Length: > 0 } sha
        ? await ReadAsync(() => _git.GetCommitFilePatchAsync(_workspaceRoot, sha, row.Path, ct)).ConfigureAwait(false)
        : await ReadAsync(() => _git.GetWorkingFilePatchAsync(
            _workspaceRoot, row.Scope ?? GitPatchScope.Unstaged, row.Path, ct)).ConfigureAwait(false);
    await ApplyAsync(() =>
    {
      if (SelectedChange is not { } selected || !string.Equals(KeyOf(selected), key, StringComparison.Ordinal))
      {
        return;
      }

      if (patch.IsSuccess)
      {
        Diff.Show(patch.Value);
      }
      else
      {
        Diff.Fail(row.Path, patch.Error.Message);
      }
    }).ConfigureAwait(false);
  }

  /// <summary>Reads the first page of history and keeps the selection when the commit is still
  ///     there.</summary>
  private async Task ReloadHistoryAsync(CancellationToken ct)
  {
    if (_git is null)
    {
      return;
    }

    Result<GitHistoryPage> page = await ReadAsync(
        () => _git.GetHistoryAsync(_workspaceRoot, null, HistoryPageSize, ct)).ConfigureAwait(false);
    if (!page.IsSuccess)
    {
      await ApplyAsync(() =>
      {
        Commits.Clear();
        HasMoreCommits = false;
        IsHistoryEmpty = true;
      }).ConfigureAwait(false);
      return;
    }

    string? selectedSha = SelectedCommit?.Sha;
    await ApplyAsync(() =>
    {
      Commits.Clear();
      foreach (GitHistoryEntry entry in page.Value.Entries)
      {
        Commits.Add(new GitHistoryRowViewModel(entry, DateTimeOffset.Now));
      }

      HasMoreCommits = page.Value.HasMore;
      IsHistoryEmpty = Commits.Count == 0;
      SelectedCommit = selectedSha is null
          ? null
          : Commits.FirstOrDefault(row => string.Equals(row.Sha, selectedSha, StringComparison.Ordinal));
      SelectedCommit?.IsSelected = true;
    }).ConfigureAwait(false);

    if (SelectedCommit is { } commit)
    {
      await LoadCommitAsync(commit, ct).ConfigureAwait(false);
    }
    else if (Commits.Count > 0)
    {
      await SelectCommitAsync(Commits[0], ct).ConfigureAwait(false);
    }
  }

  /// <summary>Reads one commit's changed files and shows the first of them.</summary>
  private async Task LoadCommitAsync(GitHistoryRowViewModel row, CancellationToken ct)
  {
    if (_git is null)
    {
      return;
    }

    Result<GitCommitDetail> detail = await ReadAsync(
        () => _git.GetCommitAsync(_workspaceRoot, row.Sha, ct)).ConfigureAwait(false);
    if (!detail.IsSuccess)
    {
      await ApplyAsync(() =>
      {
        CommitFiles.Clear();
        CommitHeading = row.Subject;
        CommitDetail = $"commit unavailable: {detail.Error.Message}";
        HasCommitSelection = true;
        Diff.Fail(row.ShortSha, detail.Error.Message);
      }).ConfigureAwait(false);
      return;
    }

    GitCommitDetail commit = detail.Value;
    await ApplyAsync(() =>
    {
      if (!ReferenceEquals(SelectedCommit, row))
      {
        return;
      }

      CommitHeading = commit.Subject;
      CommitDetail = $"{commit.Author} \u00B7 {GitHistoryRowViewModel.RelativeTime(commit.When, DateTimeOffset.Now)}";
      HasCommitSelection = true;
      CommitFiles.Clear();
      foreach (GitWorkingFile file in commit.Files)
      {
        CommitFiles.Add(new GitChangeRowViewModel(file, scope: null, commitSha: commit.Sha));
      }
    }).ConfigureAwait(false);

    if (CommitFiles.Count > 0)
    {
      await SelectChangeAsync(CommitFiles[0], ct).ConfigureAwait(false);
    }
    else
    {
      await ApplyAsync(() => Diff.Clear(commit.Subject)).ConfigureAwait(false);
    }
  }

  /// <summary>Clears the commit selection and the middle column's files.</summary>
  private void ClearCommitSelection()
  {
    foreach (GitHistoryRowViewModel commit in Commits)
    {
      commit.IsSelected = false;
    }

    SelectedCommit = null;
    CommitFiles.Clear();
    CommitHeading = string.Empty;
    CommitDetail = string.Empty;
    HasCommitSelection = false;
  }

  /// <summary>How the branch stands against its upstream, in words.</summary>
  private static string DescribeAheadBehind(int ahead, int behind) => (ahead, behind) switch
  {
    (0, 0) => string.Empty,
    (_, 0) => string.Create(CultureInfo.InvariantCulture, $"{ahead} ahead"),
    (0, _) => string.Create(CultureInfo.InvariantCulture, $"{behind} behind"),
    _ => string.Create(CultureInfo.InvariantCulture, $"{ahead} ahead, {behind} behind"),
  };

  /// <summary>The dirty summary for a change count and an untracked count. Both counts are
  ///     reported when both are non-zero: '2 changed' alone would hide untracked work.</summary>
  private static string DescribeDirty(int changed, int untracked) => (changed, untracked) switch
  {
    (0, 0) => "clean",
    (0, _) => string.Create(CultureInfo.InvariantCulture, $"{untracked} untracked"),
    (_, 0) => string.Create(CultureInfo.InvariantCulture, $"{changed} changed"),
    _ => string.Create(CultureInfo.InvariantCulture, $"{changed} changed, {untracked} untracked"),
  };

  /// <summary>Applies a render on the UI thread and completes once it has run. Every mutation of
  ///     the observable collections goes through here: refreshes complete on pool threads, so a
  ///     read that follows a render must wait for it rather than assume it landed.</summary>
  private Task ApplyAsync(Action render)
  {
    if (_disposed)
    {
      return Task.CompletedTask;
    }

    TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    _marshal(() =>
    {
      try
      {
        if (!_disposed)
        {
          render();
        }
      }
      finally
      {
        _ = completion.TrySetResult();
      }
    });
    return completion.Task;
  }

  /// <summary>Schedules one debounced refresh; overlapping schedules coalesce, so a burst of
  ///     writes costs one read. A signal that arrives while a refresh is running marks one more
  ///     pass to run after it finishes, so the view settles on the repository's latest state
  ///     rather than the state a read happened to see.</summary>
  private void RequestRefresh()
  {
    lock (_gate)
    {
      if (_refreshing)
      {
        _refreshPending = true;
        return;
      }

      _refreshing = true;
      _ = DebouncedRefreshAsync(_cancelled.Token);
    }
  }

  private async Task DebouncedRefreshAsync(CancellationToken ct)
  {
    try
    {
      while (true)
      {
        lock (_gate)
        {
          _refreshPending = false;
        }

        try
        {
          await Task.Delay(_debounce, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
          return;
        }

        await RefreshAsync(ct).ConfigureAwait(false);

        lock (_gate)
        {
          if (!_refreshPending)
          {
            _refreshing = false;
            return;
          }
        }
      }
    }
    finally
    {
      lock (_gate)
      {
        _refreshing = false;
      }
    }
  }

  /// <summary>Runs one seam read, reporting a thrown failure as a failed result so a refresh
  ///     or a click renders the reason instead of dying silently.</summary>
  private static async Task<Result<T>> ReadAsync<T>(Func<Task<Result<T>>> read)
  {
    try
    {
      return await read().ConfigureAwait(false);
    }
#pragma warning disable CA1031 // a seam that throws is reported as a read failure, not left to escape a fire-and-forget call
    catch (Exception ex)
#pragma warning restore CA1031
    {
      return Result.Failure<T>(new DomainError("GitError", ex.Message));
    }
  }

  /// <summary>Creates a watch over a directory, or null when it cannot be watched. Named
  ///     decision (CA1031): a workspace on a network drive or one the process cannot watch
  ///     degrades to the one-shot read <see cref="Start"/> still performs, instead of crashing
  ///     the tab open.</summary>
  private static FileSystemWatcher? TryCreateWatcher(string path, FileSystemEventHandler onChanged)
  {
    if (!Directory.Exists(path))
    {
      return null;
    }

    try
    {
      FileSystemWatcher watcher = new()
      {
        Path = path,
        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName,
        IncludeSubdirectories = true,
        InternalBufferSize = 32 * 1024,
      };
      watcher.Changed += onChanged;
      watcher.Created += onChanged;
      watcher.Deleted += onChanged;
      watcher.Renamed += (sender, e) => onChanged(sender, e);
      watcher.Error += (_, _) => onChanged(watcher, new FileSystemEventArgs(WatcherChangeTypes.All, path, string.Empty));
      return watcher;
    }
    catch (IOException)
    {
      return null;
    }
    catch (UnauthorizedAccessException)
    {
      return null;
    }
  }

  /// <summary>Creates the watch over the repository's own directory, or null when the
  ///     workspace has no <c>.git</c> directory.</summary>
  private FileSystemWatcher? TryCreateGitWatcher(string workspaceRoot)
  {
    string gitDir = Path.Combine(workspaceRoot, ".git");
    return Directory.Exists(gitDir) ? TryCreateWatcher(gitDir, OnGitChanged) : null;
  }

  private void OnWorktreeChanged(object sender, FileSystemEventArgs e)
  {
    if (!IsExcluded(e.FullPath))
    {
      RequestRefresh();
    }
  }

  /// <summary>A write under <c>.git</c> is a staging, a commit, or a branch switch: the
  ///     working tree may not have changed at all, so it refreshes on its own signal.</summary>
  private void OnGitChanged(object sender, FileSystemEventArgs e) => RequestRefresh();

  /// <summary>True when any path SEGMENT below the workspace root is an excluded directory
  ///     name. Segment matching is what keeps 'obj' from excluding a folder called 'objects'.
  ///     </summary>
  /// <param name="fullPath">The path the watcher reported.</param>
  internal bool IsExcluded(string fullPath)
  {
    if (string.IsNullOrEmpty(fullPath))
    {
      return false;
    }

    string relative = Path.GetRelativePath(_workspaceRoot, fullPath);
    return relative.StartsWith("..", StringComparison.Ordinal)
        || relative
            .Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => ExcludedDirectories.Contains(segment, StringComparer.OrdinalIgnoreCase));
  }

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _cancelled.Cancel();
    _worktreeWatcher?.Dispose();
    _gitWatcher?.Dispose();
    _cancelled.Dispose();
  }
}
