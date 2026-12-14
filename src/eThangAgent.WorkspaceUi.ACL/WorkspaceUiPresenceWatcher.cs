using eThangAgent.WorkspaceUiDomain;

namespace eThangAgent.WorkspaceUi.ACL;

/// <summary>Reports whether a workspace authors a UI, and reports it again when that changes.
///     <para>THE ENTRY FILE IS THE WHOLE ANSWER. A workspace has a UI when
///     <c>.ethang/ui/main.ts</c> exists and none otherwise, so the watcher holds one shallow
///     watch over the deepest directory of that chain that exists yet and moves it down as the
///     author creates the directories. Watching the workspace root recursively would put a
///     handle over every file a build writes; this holds one handle over one directory.
///     </para>
///     <para>DETECTION IS EVENT-DRIVEN, WITH A SWEEP AS THE NET. A filesystem watcher is not
///     armed the instant it is enabled and loses events on a buffer overflow, so a whole
///     directory tree written in one go can outrun it. One existence test every couple of
///     seconds is what makes the answer right regardless, and the events are what make it
///     immediate.</para></summary>
public sealed class WorkspaceUiPresenceWatcher : IDisposable
{
  /// <summary>How often the answer is re-read when no event arrived for it.</summary>
  private static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(2);

  private readonly Lock _gate = new();
  private readonly string _workspaceRoot;
  private readonly string _entryPath;
  private readonly CancellationTokenSource _sweep = new();
  private FileSystemWatcher? _watch;
  private string? _watched;
  private bool _started;
  private bool _disposed;

  /// <summary>Binds to one workspace and reads whether it authors a UI right now.</summary>
  /// <param name="workspaceRoot">The absolute workspace root.</param>
  public WorkspaceUiPresenceWatcher(string workspaceRoot)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
    _workspaceRoot = workspaceRoot;
    _entryPath = Path.Combine(workspaceRoot, WorkspaceUiConvention.RelativeDirectory,
        WorkspaceUiConvention.EntryFileName);
    Present = File.Exists(_entryPath);
  }

  /// <summary>Whether the entry file exists right now.</summary>
  public bool Present { get; private set; }

  /// <summary>Raised when the answer changes. Delivered on a background thread, so the
  ///     subscriber marshals it to its own.</summary>
  public event EventHandler<WorkspaceUiPresenceChangedEventArgs>? Changed;

  /// <summary>Starts watching. Idempotent: a second call is a no-op.</summary>
  public void Start()
  {
    ObjectDisposedException.ThrowIf(_disposed, this);
    lock (_gate)
    {
      if (_started)
      {
        return;
      }

      _started = true;
      Retarget();
    }

    _ = Task.Run(() => SweepAsync(_sweep.Token), CancellationToken.None);
  }

  /// <summary>Re-reads the answer on a slow clock, so an event the watcher missed still
  ///     reaches the subscriber.</summary>
  private async Task SweepAsync(CancellationToken ct)
  {
    using PeriodicTimer timer = new(SweepInterval);
    try
    {
      while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
      {
        Resync();
      }
    }
    catch (OperationCanceledException)
    {
      // Expected on dispose: the timer's wait is cancelled.
    }
  }

  /// <summary>The deepest directory of the chain that exists, which is the one whose
  ///     entries decide the next change.</summary>
  private string? WatchTarget()
  {
    string[] chain =
    [
      Path.Combine(_workspaceRoot, WorkspaceUiConvention.RelativeDirectory),
      Path.Combine(_workspaceRoot, WorkspaceUiConvention.RootDirectoryName),
      _workspaceRoot,
    ];
    return chain.FirstOrDefault(Directory.Exists);
  }

  /// <summary>Moves the watch onto the deepest existing directory, when that changed.
  ///     </summary>
  private void Retarget()
  {
    if (_disposed)
    {
      return;
    }

    string? target = WatchTarget();
    if (string.Equals(target, _watched, StringComparison.OrdinalIgnoreCase))
    {
      return;
    }

    Release();
    _watched = target;
    if (target is null)
    {
      return;
    }

    try
    {
      FileSystemWatcher watcher = new(target, "*")
      {
        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
        IncludeSubdirectories = false,
      };
      watcher.Created += OnEntryChanged;
      watcher.Deleted += OnEntryChanged;
      watcher.Renamed += OnEntryRenamed;
      watcher.Error += OnWatchError;
      watcher.EnableRaisingEvents = true;
      _watch = watcher;
    }
    // Named decision (CA1031): a workspace on a drive the process cannot watch degrades to
    // the answer it was constructed with instead of failing the window that opened it.
#pragma warning disable CA1031 // an unwatchable directory is not a failure of the workspace
    catch (Exception)
#pragma warning restore CA1031
    {
      _watched = null;
    }
  }

  private void OnEntryChanged(object sender, FileSystemEventArgs e) => Resync();

  private void OnEntryRenamed(object sender, RenamedEventArgs e) => Resync();

  /// <summary>A watch that overflowed has missed events, so the answer is re-read rather
  ///     than trusted.</summary>
  private void OnWatchError(object sender, ErrorEventArgs e) => Resync();

  /// <summary>Re-reads the answer and raises it when it changed, then moves the watch onto
  ///     whatever directory now exists deepest.</summary>
  private void Resync()
  {
    bool present;
    lock (_gate)
    {
      if (_disposed)
      {
        return;
      }

      Retarget();
      present = File.Exists(_entryPath);
      if (present == Present)
      {
        return;
      }

      Present = present;
    }

    Changed?.Invoke(this, new WorkspaceUiPresenceChangedEventArgs(present));
  }

  /// <summary>Stops watching the directory the watch is on.</summary>
  private void Release()
  {
    if (_watch is null)
    {
      return;
    }

    FileSystemWatcher watcher = _watch;
    _watch = null;
    watcher.EnableRaisingEvents = false;
    watcher.Created -= OnEntryChanged;
    watcher.Deleted -= OnEntryChanged;
    watcher.Renamed -= OnEntryRenamed;
    watcher.Error -= OnWatchError;
    watcher.Dispose();
  }

  /// <inheritdoc />
  public void Dispose()
  {
    lock (_gate)
    {
      if (_disposed)
      {
        return;
      }

      _disposed = true;
      Release();
    }

    _sweep.Cancel();
    _sweep.Dispose();
  }
}

/// <summary>What a presence change carries: whether the entry file exists now.</summary>
/// <param name="present">Whether the entry file exists now.</param>
public sealed class WorkspaceUiPresenceChangedEventArgs(bool present) : EventArgs
{
  /// <summary>Whether the entry file exists now.</summary>
  public bool Present { get; } = present;
}
