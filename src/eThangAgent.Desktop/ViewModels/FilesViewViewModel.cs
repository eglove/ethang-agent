using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using eThangAgent.Desktop.Shell;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>The workspace's Files view: the file tree on the left, the selected file's viewer on
///     the right, and one search box that looks in file names and file contents.
///     <para>READ-ONLY. Nothing here writes, renames, or deletes. The tree loads a directory's
///     children when it is opened, so an unopened subtree costs nothing.</para>
///     <para>REALTIME SOURCE: a <see cref="FileSystemWatcher"/> over the workspace root. A
///     change coalesces into one refresh after <see cref="Debounce"/>, and only when the change
///     sits in a directory the tree is showing — a build writing thousands of files into a
///     collapsed folder costs nothing.</para></summary>
internal sealed partial class FilesViewViewModel : ObservableObject, IDisposable
{
  /// <summary>Coalescing delay between a filesystem change and the refresh.</summary>
  internal static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(200);

  /// <summary>Coalescing delay between the last keystroke and the search it starts.</summary>
  internal static readonly TimeSpan SearchDebounce = TimeSpan.FromMilliseconds(250);

  /// <summary>How many file-name matches one search lists.</summary>
  internal const int NameMatchLimit = 50;

  private static readonly EnumerationOptions Listing = new()
  {
    MatchType = MatchType.Simple,
    IgnoreInaccessible = true,
    RecurseSubdirectories = false,
  };

  private readonly string _workspaceRoot;
  private readonly IFileSearchAccess? _fileSearch;
  private readonly IContentSearchAccess? _contentSearch;
  private readonly IShellLaunch? _shell;
  private readonly Func<string, Task>? _copy;
  private readonly FileSystemWatcher? _watcher;
  private readonly Action<Action> _marshal;
  private readonly CancellationTokenSource _cancelled = new();
  private readonly Lock _gate = new();
  private readonly ConcurrentDictionary<string, byte> _expanded = new(StringComparer.OrdinalIgnoreCase);
  private IReadOnlyList<string> _allFiles = [];
  private Task _refresh = Task.CompletedTask;
  private CancellationTokenSource? _search;
  private bool _started;
  private bool _disposed;

  /// <summary>Builds the view over a workspace root and the seams it reads through. Every seam
  ///     is optional: a host missing one renders that part's unavailable state rather than a
  ///     blank pane.</summary>
  /// <param name="workspaceRoot">The workspace the view is bound to.</param>
  /// <param name="viewer">The right-hand panel that shows the selected file.</param>
  /// <param name="fileSearch">The file-name search seam.</param>
  /// <param name="contentSearch">The content search seam.</param>
  /// <param name="marshal">Runs a render on the UI thread; inline when omitted.</param>
  /// <param name="shell">The OS shell the context menu opens files through, or null when this
  ///     host offers none.</param>
  /// <param name="copy">Writes text to the clipboard, or null when this host has none.</param>
  public FilesViewViewModel(
      string workspaceRoot,
      FileViewerViewModel viewer,
      IFileSearchAccess? fileSearch = null,
      IContentSearchAccess? contentSearch = null,
      Action<Action>? marshal = null,
      IShellLaunch? shell = null,
      Func<string, Task>? copy = null)
  {
    ArgumentNullException.ThrowIfNull(workspaceRoot);
    ArgumentNullException.ThrowIfNull(viewer);
    _workspaceRoot = workspaceRoot;
    Viewer = viewer;
    _fileSearch = fileSearch;
    _contentSearch = contentSearch;
    _marshal = marshal ?? (render => render());
    _shell = shell;
    _copy = copy;
    _watcher = TryCreateWatcher(workspaceRoot, OnFileSystemChanged);
  }

  /// <summary>The right-hand panel: the selected file, shown by the viewer its type calls for.</summary>
  public FileViewerViewModel Viewer { get; }

  /// <summary>The visible tree, flattened: one row per visible entry, in display order.</summary>
  public ObservableCollection<FileTreeRowViewModel> Rows { get; } = [];

  /// <summary>The files whose relative path matches the search text.</summary>
  public ObservableCollection<FileSearchRowViewModel> NameMatches { get; } = [];

  /// <summary>The lines whose text matches the search text.</summary>
  public ObservableCollection<FileSearchRowViewModel> ContentMatches { get; } = [];

  /// <summary>The text in the search box.</summary>
  [ObservableProperty]
  public partial string SearchQuery { get; set; } = string.Empty;

  /// <summary>True while a search is running.</summary>
  [ObservableProperty]
  public partial bool IsSearching { get; private set; }

  /// <summary>The sentence under the search box: what was found, or why nothing was.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(HasSearchStatus))]
  public partial string SearchStatus { get; private set; } = string.Empty;

  /// <summary>Non-null when the workspace directory cannot be listed.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(HasEmptyReason))]
  public partial string? EmptyReason { get; private set; }

  /// <summary>The header's right-hand status: 'watched \u00B7 workspace', or why it is not.</summary>
  [ObservableProperty]
  public partial string StatusLine { get; private set; } = string.Empty;

  /// <summary>Non-null when the last shell action was refused: what went wrong.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(HasNotice))]
  public partial string? Notice { get; private set; }

  /// <summary>True when a shell action was refused and there is something to say about it.</summary>
  public bool HasNotice => Notice is not null;

  /// <summary>The selected file's absolute path, or null when none is selected.</summary>
  public string? SelectedPath { get; private set; }

  /// <summary>True when the tree has nothing to show and nothing is wrong.</summary>
  public bool IsTreeEmpty => Rows.Count == 0 && EmptyReason is null;

  /// <summary>True when there is a search status sentence to show.</summary>
  public bool HasSearchStatus => SearchStatus.Length > 0;

  /// <summary>True when the workspace directory cannot be listed.</summary>
  public bool HasEmptyReason => EmptyReason is not null;

  /// <summary>True when the search text is not blank, so the results pane replaces the tree.</summary>
  public bool IsSearchingText => SearchQuery.Trim().Length > 0;

  /// <summary>Starts the watch and runs the first read. Idempotent, and never starts for a view
  ///     nobody is looking at.</summary>
  public void Start()
  {
    if (_disposed || _started)
    {
      return;
    }

    _started = true;
    _watcher?.EnableRaisingEvents = true;
    RequestRefresh();
  }

  /// <summary>Re-reads the tree and the file list, keeping every directory that was open open
  ///     and the selection where it was.</summary>
  /// <param name="ct">Cancels the read.</param>
  public async Task RefreshAsync(CancellationToken ct = default)
  {
    if (_disposed)
    {
      return;
    }

    if (!Directory.Exists(_workspaceRoot))
    {
      await ApplyAsync(() =>
      {
        Rows.Clear();
        EmptyReason = $"This workspace directory is missing: {_workspaceRoot}";
        StatusLine = "missing";
      }).ConfigureAwait(false);
      return;
    }

    IReadOnlyList<string> files = await EnumerateAllFilesAsync(ct).ConfigureAwait(false);
    _allFiles = files;
    List<FileTreeRowViewModel> rows = BuildRows();

    await ApplyAsync(() =>
    {
      Rows.Clear();
      foreach (FileTreeRowViewModel row in rows)
      {
        Rows.Add(row);
      }

      EmptyReason = null;
      StatusLine = _watcher is null ? "workspace \u00B7 not watched" : "watched \u00B7 workspace";
      OnPropertyChanged(nameof(IsTreeEmpty));
    }).ConfigureAwait(false);
  }

  /// <summary>Opens or closes a directory row, loading its children the first time it opens.</summary>
  /// <param name="row">The row that was clicked.</param>
  public async Task ToggleAsync(FileTreeRowViewModel row)
  {
    ArgumentNullException.ThrowIfNull(row);
    if (_disposed || !row.IsDirectory)
    {
      return;
    }

    if (_expanded.TryRemove(row.FullPath, out _))
    {
      await ApplyAsync(() => Collapse(row)).ConfigureAwait(false);
      return;
    }

    _ = _expanded.TryAdd(row.FullPath, 0);
    List<FileTreeRowViewModel> children = [];
    AppendChildren(row.FullPath, row.Depth + 1, children);
    await ApplyAsync(() => Expand(row, children)).ConfigureAwait(false);
  }

  /// <summary>Selects a row: a directory opens or closes, a file opens in the viewer.</summary>
  /// <param name="row">The row that was clicked.</param>
  public async Task SelectAsync(FileTreeRowViewModel row)
  {
    ArgumentNullException.ThrowIfNull(row);
    if (_disposed)
    {
      return;
    }

    if (row.IsDirectory)
    {
      await ToggleAsync(row).ConfigureAwait(false);
      return;
    }

    SelectedPath = row.FullPath;
    await ApplyAsync(() =>
    {
      foreach (FileTreeRowViewModel candidate in Rows)
      {
        candidate.IsSelected = ReferenceEquals(candidate, row);
      }
    }).ConfigureAwait(false);

    await Viewer.ShowAsync(row.FullPath).ConfigureAwait(false);
  }

  /// <summary>Opens the file a search result points at, at its line when it names one.</summary>
  /// <param name="row">The result that was clicked.</param>
  public async Task OpenSearchResultAsync(FileSearchRowViewModel row)
  {
    ArgumentNullException.ThrowIfNull(row);
    if (_disposed)
    {
      return;
    }

    SelectedPath = row.FullPath;
    await ApplyAsync(() =>
    {
      foreach (FileTreeRowViewModel candidate in Rows)
      {
        candidate.IsSelected = string.Equals(candidate.FullPath, row.FullPath, StringComparison.OrdinalIgnoreCase);
      }
    }).ConfigureAwait(false);

    await Viewer.ShowAsync(row.FullPath, row.IsContentMatch ? row.Line : null).ConfigureAwait(false);
  }

  /// <summary>Opens a file by path: expands the tree down to it, selects its row, and shows
  ///     it in the viewer at the line when one is named.
  ///     <para>A PATH OUTSIDE THE WORKSPACE IS REFUSED, and so is one that is not there: the
  ///     tree shows the workspace's own files, so a link naming anything else has nothing to
  ///     select.</para></summary>
  /// <param name="fullPath">The absolute path of the file to open.</param>
  /// <param name="line">The 1-based line to reveal, or null to show the top.</param>
  /// <returns>True when the file was opened.</returns>
  public async Task<bool> OpenFileAsync(string fullPath, int? line = null)
  {
    ArgumentException.ThrowIfNullOrEmpty(fullPath);
    if (_disposed || !TryResolveWorkspaceFile(fullPath, out string resolved))
    {
      return false;
    }

    ExpandAncestors(resolved);
    await RefreshAsync(_cancelled.Token).ConfigureAwait(false);
    SelectedPath = resolved;
    await ApplyAsync(() =>
    {
      foreach (FileTreeRowViewModel candidate in Rows)
      {
        candidate.IsSelected = string.Equals(candidate.FullPath, resolved, StringComparison.OrdinalIgnoreCase);
      }
    }).ConfigureAwait(false);

    await Viewer.ShowAsync(resolved, line).ConfigureAwait(false);
    return true;
  }

  /// <summary>Copies a file's workspace-relative path, the form a link uses.</summary>
  /// <param name="fullPath">The absolute path of the file.</param>
  public Task CopyRelativePathAsync(string fullPath)
  {
    ArgumentException.ThrowIfNullOrEmpty(fullPath);
    return CopyAsync(Relative(Path.GetFullPath(fullPath)));
  }

  /// <summary>Copies a file's absolute path.</summary>
  /// <param name="fullPath">The absolute path of the file.</param>
  public Task CopyFullPathAsync(string fullPath)
  {
    ArgumentException.ThrowIfNullOrEmpty(fullPath);
    return CopyAsync(Path.GetFullPath(fullPath));
  }

  /// <summary>Opens Explorer with the file selected.</summary>
  /// <param name="fullPath">The absolute path of the file.</param>
  /// <returns>Success when the shell was asked; a refusal naming why it was not.</returns>
  public Result<bool> OpenInExplorer(string fullPath)
  {
    ArgumentException.ThrowIfNullOrEmpty(fullPath);
    return Report(ShellAct(shell => shell.OpenInExplorer(fullPath)));
  }

  /// <summary>Opens the file with the program Windows associates with its type.</summary>
  /// <param name="fullPath">The absolute path of the file.</param>
  /// <returns>Success when the shell was asked; a refusal naming why it was not.</returns>
  public Result<bool> OpenWithDefaultProgram(string fullPath)
  {
    ArgumentException.ThrowIfNullOrEmpty(fullPath);
    return Report(ShellAct(shell => shell.OpenWithDefaultProgram(fullPath)));
  }

  /// <summary>Runs the search for the text in the search box and renders its results.</summary>
  /// <param name="ct">Cancels the search.</param>
  public async Task SearchAsync(CancellationToken ct = default)
  {
    if (_disposed)
    {
      return;
    }

    string query = SearchQuery.Trim();
    if (query.Length == 0)
    {
      await ApplyAsync(ClearSearch).ConfigureAwait(false);
      return;
    }

    await ApplyAsync(() => IsSearching = true).ConfigureAwait(false);

    List<FileSearchRowViewModel> names = [.. RankNames(query)];
    ContentSearchOutcome content = await SearchContentAsync(query, ct).ConfigureAwait(false);
    if (ct.IsCancellationRequested || _disposed)
    {
      return;
    }

    string? problem = _fileSearch is null
        ? "File-name search is unavailable in this session."
        : content.Problem;
    string status = DescribeSearch(names.Count, content.Rows.Count, content.Truncated, problem);
    await ApplyAsync(() => RenderResults(names, content.Rows, status)).ConfigureAwait(false);
  }

  /// <summary>Searches file contents for a query. A cancelled search returns an empty outcome;
  ///     the caller checks its own token before rendering.</summary>
  private async Task<ContentSearchOutcome> SearchContentAsync(string query, CancellationToken ct)
  {
    if (_contentSearch is null)
    {
      return new ContentSearchOutcome([], false, "Content search is unavailable in this session.");
    }

    try
    {
      Result<ContentSearchResult> result = await _contentSearch
          .SearchAsync(_workspaceRoot, query, ContentSearchLimits.Default, ct)
          .ConfigureAwait(false);
      if (!result.IsSuccess)
      {
        return new ContentSearchOutcome([], false, $"Content search failed: {result.Error.Message}");
      }

      List<FileSearchRowViewModel> rows =
      [
        .. result.Value.Matches.Select(match =>
            new FileSearchRowViewModel(match.Path, Relative(match.Path), match.Line, match.Text)),
      ];
      return new ContentSearchOutcome(rows, result.Value.IsTruncated, null);
    }
    catch (OperationCanceledException)
    {
      return new ContentSearchOutcome([], false, null);
    }
  }

  /// <summary>Puts a search's results on screen.</summary>
  private void RenderResults(
      IReadOnlyList<FileSearchRowViewModel> names, IReadOnlyList<FileSearchRowViewModel> contents, string status)
  {
    NameMatches.Clear();
    foreach (FileSearchRowViewModel row in names)
    {
      NameMatches.Add(row);
    }

    ContentMatches.Clear();
    foreach (FileSearchRowViewModel row in contents)
    {
      ContentMatches.Add(row);
    }

    IsSearching = false;
    SearchStatus = status;
  }

  /// <summary>Runs the search after the reader stops typing. Each keystroke cancels the wait the
  ///     previous one started, so a burst of typing costs one search.</summary>
  partial void OnSearchQueryChanged(string value)
  {
    OnPropertyChanged(nameof(IsSearchingText));
    if (_disposed)
    {
      return;
    }

    CancellationTokenSource? previous = _search;
    CancellationTokenSource current = new();
    _search = current;
    if (previous is not null)
    {
      previous.Cancel();
      previous.Dispose();
    }

    _ = DebouncedSearchAsync(current.Token);
  }

  /// <summary>Waits out the typing pause and then searches.</summary>
  private async Task DebouncedSearchAsync(CancellationToken ct)
  {
    try
    {
      await Task.Delay(SearchDebounce, ct).ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
      return;
    }

    await SearchAsync(ct).ConfigureAwait(false);
  }

  /// <summary>What one content search produced: its rows, whether the match cap stopped it, and
  ///     anything that kept the search from running.</summary>
  private sealed record ContentSearchOutcome(
      IReadOnlyList<FileSearchRowViewModel> Rows, bool Truncated, string? Problem);

  /// <summary>Clears the results and the status sentence.</summary>
  private void ClearSearch()
  {
    NameMatches.Clear();
    ContentMatches.Clear();
    IsSearching = false;
    SearchStatus = string.Empty;
  }

  /// <summary>The sentence under the search box: what was found, and anything that stopped the
  ///     search being complete.</summary>
  internal static string DescribeSearch(int nameCount, int contentCount, bool truncated, string? problem)
  {
    if (problem is not null)
    {
      return problem;
    }

    if (nameCount == 0 && contentCount == 0)
    {
      return "No matches.";
    }

    string files = nameCount == 1
        ? "1 file"
        : string.Create(CultureInfo.InvariantCulture, $"{nameCount} files");
    string lines = contentCount == 1
        ? "1 line"
        : string.Create(CultureInfo.InvariantCulture, $"{contentCount} lines");
    string found = $"{files} \u00B7 {lines}";
    return truncated
        ? $"Showing the first {ContentSearchLimits.Default.MaxMatches.ToString("N0", CultureInfo.InvariantCulture)} matching lines \u2014 narrow the search to see the rest."
        : found;
  }

  /// <summary>The file-name matches for a query, ranked: an exact name, a name prefix, a name
  ///     substring, then a path substring. The cap applies to the matches, so an unrelated path
  ///     never takes a row a match would have had.</summary>
  private IEnumerable<FileSearchRowViewModel> RankNames(string query) =>
      _allFiles
          .Select(path => (Path: path, Rank: NameRank(path, query)))
          .Where(candidate => candidate.Rank >= 0)
          .OrderBy(candidate => candidate.Rank)
          .ThenBy(candidate => candidate.Path.Length)
          .ThenBy(candidate => candidate.Path, StringComparer.Ordinal)
          .Take(NameMatchLimit)
          .Select(candidate => new FileSearchRowViewModel(
              Path.Combine(_workspaceRoot, candidate.Path),
              candidate.Path,
              0,
              string.Empty));

  /// <summary>0 exact file name, 1 file name prefix, 2 file name substring, 3 path substring,
  ///     -1 no match.</summary>
  private static int NameRank(string path, string query)
  {
    int separator = path.LastIndexOf('/', StringComparison.Ordinal);
    string fileName = separator < 0 ? path : path[(separator + 1)..];
    return path switch
    {
      _ when fileName.Equals(query, StringComparison.OrdinalIgnoreCase) => 0,
      _ when fileName.StartsWith(query, StringComparison.OrdinalIgnoreCase) => 1,
      _ when fileName.Contains(query, StringComparison.OrdinalIgnoreCase) => 2,
      _ when path.Contains(query, StringComparison.OrdinalIgnoreCase) => 3,
      _ => -1,
    };
  }

  /// <summary>Every file under the root as a workspace-relative path with '/' separators, or an
  ///     empty list when the seam is missing or the walk failed.</summary>
  private async Task<IReadOnlyList<string>> EnumerateAllFilesAsync(CancellationToken ct)
  {
    if (_fileSearch is null)
    {
      return [];
    }

    Result<IReadOnlyList<string>> result = await _fileSearch
        .EnumerateFilesAsync(_workspaceRoot, "*", recurse: true, ct)
        .ConfigureAwait(false);
    return result.IsSuccess
        ? [.. result.Value.Select(Relative)]
        : [];
  }

  /// <summary>Builds the visible tree: the root's children, with every directory that was open
  ///     before open again.</summary>
  private List<FileTreeRowViewModel> BuildRows()
  {
    List<FileTreeRowViewModel> rows = [];
    AppendChildren(_workspaceRoot, 0, rows);
    return rows;
  }

  /// <summary>Appends a directory's children to the flat list, recursing into the directories
  ///     that are open.</summary>
  private void AppendChildren(string directory, int depth, List<FileTreeRowViewModel> rows)
  {
    foreach (FileTreeEntry entry in ListEntries(directory))
    {
      FileTreeRowViewModel row = new(entry.FullPath, entry.Name, entry.IsDirectory, depth, entry.HasChildren)
      {
        IsSelected = SelectedPath is not null
            && string.Equals(entry.FullPath, SelectedPath, StringComparison.OrdinalIgnoreCase),
      };
      rows.Add(row);
      if (entry.IsDirectory && _expanded.ContainsKey(entry.FullPath))
      {
        row.IsExpanded = true;
        AppendChildren(entry.FullPath, depth + 1, rows);
      }
    }
  }

  /// <summary>One directory's entries: directories first, then files, each sorted by name.
  ///     Nothing is hidden — the tree is the workspace as it is.</summary>
  internal static IReadOnlyList<FileTreeEntry> ListEntries(string directory)
  {
    try
    {
      List<FileTreeEntry> entries = [];
      foreach (string path in Directory.GetDirectories(directory, "*", Listing)
          .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
      {
        entries.Add(new FileTreeEntry(path, Path.GetFileName(path), true, HasAnyEntry(path)));
      }

      foreach (string path in Directory.GetFiles(directory, "*", Listing)
          .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
      {
        entries.Add(new FileTreeEntry(path, Path.GetFileName(path), false, false));
      }

      return entries;
    }
    catch (IOException)
    {
      return [];
    }
    catch (UnauthorizedAccessException)
    {
      return [];
    }
  }

  /// <summary>True when a directory holds at least one entry, so its row carries a twisty only
  ///     when there is something to open.</summary>
  private static bool HasAnyEntry(string directory)
  {
    try
    {
      using IEnumerator<string> entries = Directory.EnumerateFileSystemEntries(directory, "*", Listing).GetEnumerator();
      return entries.MoveNext();
    }
    catch (IOException)
    {
      return false;
    }
    catch (UnauthorizedAccessException)
    {
      return false;
    }
  }

  /// <summary>Inserts a directory's children under its row and marks it open.</summary>
  private void Expand(FileTreeRowViewModel row, List<FileTreeRowViewModel> children)
  {
    int index = Rows.IndexOf(row);
    if (index < 0)
    {
      return;
    }

    row.IsExpanded = true;
    for (int offset = 0; offset < children.Count; offset++)
    {
      Rows.Insert(index + 1 + offset, children[offset]);
    }
  }

  /// <summary>Removes everything under a directory's row and marks it closed.</summary>
  private void Collapse(FileTreeRowViewModel row)
  {
    int index = Rows.IndexOf(row);
    if (index < 0)
    {
      return;
    }

    row.IsExpanded = false;
    int next = index + 1;
    while (next < Rows.Count && Rows[next].Depth > row.Depth)
    {
      Rows.RemoveAt(next);
    }
  }

  /// <summary>Schedules one debounced refresh; overlapping schedules coalesce.</summary>
  private void RequestRefresh()
  {
    lock (_gate)
    {
      if (!_refresh.IsCompleted)
      {
        return;
      }

      _refresh = DebouncedRefreshAsync(_cancelled.Token);
    }
  }

  private async Task DebouncedRefreshAsync(CancellationToken ct)
  {
    try
    {
      await Task.Delay(Debounce, ct).ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
      return;
    }

    await RefreshFromDiskAsync(ct).ConfigureAwait(false);
  }

  /// <summary>What a settled filesystem change does: re-read the tree, re-read the open file,
  ///     and re-run the search when one is showing.</summary>
  /// <param name="ct">Cancels the reads.</param>
  public async Task RefreshFromDiskAsync(CancellationToken ct = default)
  {
    await RefreshAsync(ct).ConfigureAwait(false);
    await ReloadOpenFileAsync().ConfigureAwait(false);
    if (SearchQuery.Trim().Length > 0)
    {
      await SearchAsync(ct).ConfigureAwait(false);
    }
  }

  /// <summary>Re-reads the file on screen when it changed underneath the reader, and leaves
  ///     it alone when it did not: the viewer marshals its own loads, so the reload is awaited
  ///     rather than started and left behind.</summary>
  private async Task ReloadOpenFileAsync()
  {
    if (Viewer.CurrentPath is not { } path || !File.Exists(path))
    {
      return;
    }

    await Viewer.ReloadIfChangedAsync().ConfigureAwait(false);
  }

  /// <summary>A filesystem change refreshes the tree only when it sits in a directory the tree
  ///     is showing: the root, or a directory that is open.</summary>
  private void OnFileSystemChanged(object sender, FileSystemEventArgs e)
  {
    if (_disposed || !AffectsVisibleTree(e.FullPath))
    {
      return;
    }

    RequestRefresh();
  }

  /// <summary>True when a change at this path can alter what the tree shows.</summary>
  internal bool AffectsVisibleTree(string fullPath)
  {
    if (string.IsNullOrEmpty(fullPath))
    {
      return true;
    }

    string? directory = Path.GetDirectoryName(fullPath);
    return directory is null
        || string.Equals(directory, _workspaceRoot, StringComparison.OrdinalIgnoreCase)
        || _expanded.ContainsKey(directory);
  }

  /// <summary>Applies a render on the UI thread and completes once it has run.</summary>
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

  /// <summary>The absolute path a file names, or false when it leaves the workspace or is
  ///     not there.</summary>
  /// <param name="fullPath">The path the caller asked to open.</param>
  /// <param name="resolved">The absolute path inside the workspace.</param>
  private bool TryResolveWorkspaceFile(string fullPath, out string resolved)
  {
    resolved = string.Empty;
    try
    {
      string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_workspaceRoot));
      string candidate = Path.GetFullPath(Path.IsPathRooted(fullPath)
          ? fullPath
          : Path.Combine(root, fullPath));
      if (!candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
          || !File.Exists(candidate))
      {
        return false;
      }

      resolved = candidate;
      return true;
    }
    catch (ArgumentException)
    {
      return false;
    }
    catch (NotSupportedException)
    {
      return false;
    }
    catch (PathTooLongException)
    {
      return false;
    }
  }

  /// <summary>Marks every directory between the workspace root and the file open, so the tree
  ///     shows the file's row after the next read.</summary>
  /// <param name="fullPath">The absolute path of the file.</param>
  private void ExpandAncestors(string fullPath)
  {
    string? directory = Path.GetDirectoryName(fullPath);
    while (directory is not null
        && directory.Length > _workspaceRoot.Length
        && directory.StartsWith(_workspaceRoot, StringComparison.OrdinalIgnoreCase))
    {
      _ = _expanded.TryAdd(directory, 0);
      directory = Path.GetDirectoryName(directory);
    }
  }

  /// <summary>Writes text to the clipboard, or does nothing when this host has none.</summary>
  /// <param name="text">The text to copy.</param>
  private Task CopyAsync(string text) => _copy is null ? Task.CompletedTask : _copy(text);

  /// <summary>Shows a shell refusal in the view, and clears it when the act succeeded.</summary>
  /// <param name="result">What the shell act answered.</param>
  private Result<bool> Report(Result<bool> result)
  {
    Notice = result.IsSuccess ? null : result.Error.Message;
    return result;
  }

  /// <summary>Runs one shell act, refusing when this host wired no shell.</summary>
  /// <param name="act">What to ask the shell.</param>
  private Result<bool> ShellAct(Func<IShellLaunch, Result<bool>> act) =>
      _shell is null
          ? Result.Failure<bool>(new DomainError("ShellUnavailable",
              "this host offers no OS shell."))
          : act(_shell);

  /// <summary>A path relative to the workspace root, with '/' separators.</summary>
  private string Relative(string fullPath) =>
      Path.GetRelativePath(_workspaceRoot, fullPath).Replace('\\', '/');

  /// <summary>Creates a watch over the workspace root, or null when it cannot be watched. A
  ///     workspace on a network drive degrades to the one-shot read <see cref="Start"/> performs.
  ///     </summary>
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

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _cancelled.Cancel();
    _watcher?.Dispose();
    _cancelled.Dispose();
    _search?.Cancel();
    _search?.Dispose();
    _search = null;
    Viewer.Dispose();
  }
}
