using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Composition;

// CA1031: the sweep and debounce catch-alls ARE the named resilience decision - a transient
// read fault may never kill the reload loop.
#pragma warning disable CA1031 // Do not catch general exception types

/// <summary>Watches the configured workflow directories and turns a change into one catalog
///     scan, so the Workflows pane and the model's listing see a new or edited script without
///     anyone polling.
///     <para>DETECTION IS EVENT-DRIVEN, WITH A SWEEP AS THE NET. A <see cref="FileSystemWatcher"/>
///     per directory (debounced) is the primary source; a periodic sweep catches what the
///     watcher misses, because a FileSystemWatcher loses events on a buffer overflow and on an
///     atomic-save rename. The sweep is not a poll of the catalog - it is a poll of the file
///     system for what the kernel failed to report.</para>
///     <para>THE ANNOUNCE DELEGATE RECEIVES THE FRESH CATALOG, so a subscriber never re-reads
///     what this pass just read. An unchanged scan announces nothing.</para>
///     <para>INERT UNTIL <see cref="Start"/>, and idempotent: a second Start is a no-op.</para>
///     </summary>
public sealed class WorkflowDirectoryWatcher(
    WorkflowScriptLocator locator,
    Action<WorkflowScriptCatalog> announce,
    TimeSpan? sweepInterval = null) : IAsyncDisposable
{
  private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(1);

  private readonly WorkflowScriptLocator _locator =
      locator ?? throw new ArgumentNullException(nameof(locator));
  private readonly Action<WorkflowScriptCatalog> _announce =
      announce ?? throw new ArgumentNullException(nameof(announce));
  private readonly TimeSpan _sweepInterval = sweepInterval ?? TimeSpan.FromSeconds(30);
  private readonly CancellationTokenSource _cts = new();
  private readonly List<FileSystemWatcher> _watchers = [];
  private readonly Lock _gate = new();
  private readonly SemaphoreSlim _checkGate = new(1, 1);
  private int _checking;
  private Task? _sweepLoop;
  private bool _started;
  private string _signature = string.Empty;

  /// <summary>True once <see cref="Start"/> has run; exposed for wiring tests.</summary>
  public bool IsStarted { get; private set; }

  /// <summary>Starts the watchers and the sweep. Idempotent.</summary>
  public void Start()
  {
    lock (_gate)
    {
      if (_started)
      {
        return;
      }

      _started = true;
      IsStarted = true;
    }

    foreach (string path in _locator.Directories.Select(directory => directory.Path)
        .Where(Directory.Exists))
    {
      FileSystemWatcher watcher = new(path, "*")
      {
        IncludeSubdirectories = false,
        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
            | NotifyFilters.LastWrite | NotifyFilters.CreationTime | NotifyFilters.Size,
      };
      watcher.Changed += OnChange;
      watcher.Created += OnChange;
      watcher.Deleted += OnChange;
      watcher.Renamed += OnRename;
      watcher.EnableRaisingEvents = true;
      _watchers.Add(watcher);
    }

    _sweepLoop = Task.Run(() => SweepAsync(), CancellationToken.None);
  }

  /// <summary>One scan: announces the catalog when it differs from the last one announced.
  ///     Concurrent callers serialize, and every caller performs its own pass.</summary>
  /// <param name="ct">Cancellation.</param>
  public async Task CheckOnceAsync(CancellationToken ct = default)
  {
    await _checkGate.WaitAsync(ct).ConfigureAwait(false);
    try
    {
      Result<WorkflowScriptCatalog> listed = await _locator.ListAsync(ct).ConfigureAwait(false);
      if (!listed.IsSuccess)
      {
        return;
      }

      string signature = Signature(listed.Value);
      if (string.Equals(signature, _signature, StringComparison.Ordinal))
      {
        return;
      }

      _signature = signature;
      _announce(listed.Value);
    }
    finally
    {
      _ = _checkGate.Release();
    }
  }

  /// <summary>A stable rendering of what a catalog holds, so two scans that found the same
  ///     scripts compare equal.
  ///     <para>THE FINGERPRINTS ARE IN IT, not just the paths: an edit to a script's text is the
  ///     change a reader most needs announced, and a path list would miss it.</para></summary>
  /// <param name="catalog">The catalog to render.</param>
  private static string Signature(WorkflowScriptCatalog catalog) =>
      string.Join('\n', catalog.Scripts.Select(script =>
          $"{script.Path}\u001F{script.Fingerprint}\u001F{script.CompileError}"));

  private void OnChange(object sender, FileSystemEventArgs e) => Schedule();

  private void OnRename(object sender, RenamedEventArgs e) => Schedule();

  /// <summary>Coalesces an event burst into one debounced scan.</summary>
  private void Schedule()
  {
    if (Interlocked.Exchange(ref _checking, 1) != 0)
    {
      return;
    }

    _ = Task.Run(
        async () =>
        {
          try
          {
            await Task.Delay(Debounce, _cts.Token).ConfigureAwait(false);
            await CheckOnceAsync(_cts.Token).ConfigureAwait(false);
          }
          catch (OperationCanceledException)
          {
            // Expected on dispose: the debounce delay is cancelled.
          }
          catch
          {
            // Named decision: a transient fault never kills the debounce.
          }
          finally
          {
            _ = Interlocked.Exchange(ref _checking, 0);
          }
        },
        CancellationToken.None);
  }

  /// <summary>The sweep: a scan on a fixed interval, for what the watcher failed to report.
  ///     </summary>
  private async Task SweepAsync()
  {
    while (!_cts.IsCancellationRequested)
    {
      try
      {
        await Task.Delay(_sweepInterval, _cts.Token).ConfigureAwait(false);
        await CheckOnceAsync(_cts.Token).ConfigureAwait(false);
      }
      catch (OperationCanceledException)
      {
        break;
      }
      catch
      {
        // Named decision: the sweep survives any transient fault.
      }
    }
  }

  /// <summary>Stops the watchers and the sweep. Safe to call from any thread.</summary>
  public async ValueTask DisposeAsync()
  {
    foreach (FileSystemWatcher watcher in _watchers)
    {
      watcher.EnableRaisingEvents = false;
      watcher.Dispose();
    }

    _watchers.Clear();
    _checkGate.Dispose();
    await _cts.CancelAsync().ConfigureAwait(false);
    if (_sweepLoop is { } loop)
    {
      try
      {
        await loop.ConfigureAwait(false);
      }
      catch (OperationCanceledException)
      {
        // Expected on shutdown: the sweep exits via its token.
      }
    }

    _cts.Dispose();
  }
}
#pragma warning restore CA1031 // Do not catch general exception types
