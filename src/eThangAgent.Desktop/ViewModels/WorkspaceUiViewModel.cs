using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUi.ACL;
using eThangAgent.WorkspaceUiDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>This workspace's own UI, as the window hosts it.
///     <para>IT COMPILES NOTHING UNTIL THE TAB IS OPENED. A workspace UI is a compiler run
///     and an assembly loaded; a workspace whose UI nobody opened should pay for neither, so
///     the first selection is what compiles it and every later selection is a no-op.</para>
///     <para>THE UI IS AN AVALONIA CONTROL THE WORKSPACE'S OWN SOURCE BUILT. It is compiled
///     against the assemblies this window already runs and handed the workspace's seams
///     directly, so it reads what the desktop's own views read with no port, no token and no
///     second process between them.</para></summary>
internal sealed partial class WorkspaceUiViewModel : ObservableObject, IAsyncDisposable
{
  /// <summary>How long a change under the UI's source waits before it is compiled, so a save
  ///     that writes several files compiles once rather than once per file.</summary>
  private static readonly TimeSpan ChangeSettle = TimeSpan.FromMilliseconds(500);

  /// <summary>What the header says while the UI is being built.</summary>
  private const string Starting = "Starting the workspace UI\u2026";

  private readonly string _workspaceRoot;
  private readonly Func<Result<WorkspaceUiContext>> _context;
  private readonly Action<Action> _marshal;
  private readonly WorkspaceUiPresenceWatcher _presence;
  private WorkspaceUiAssembly? _assembly;
  private WorkspaceUiContext? _services;
  private FileSystemWatcher? _watch;
  private CancellationTokenSource? _pending;
  private bool _activated;
  private bool _disposed;

  /// <summary>Binds to a workspace's UI, compiling it when the tab is first opened.
  ///     </summary>
  /// <param name="workspaceRoot">The absolute workspace root.</param>
  public WorkspaceUiViewModel(string workspaceRoot)
      : this(workspaceRoot, () => Result.Failure<WorkspaceUiContext>(new DomainError(
          "UiServicesUnavailable", "this host offers the workspace UI no services.")))
  {
  }

  /// <summary>Binds to a workspace's UI through a named source of seams, so a test can host
  ///     the tab without a workspace composition.</summary>
  /// <param name="workspaceRoot">The absolute workspace root.</param>
  /// <param name="context">The workspace's seams, resolved when the UI is first loaded.
  ///     </param>
  /// <param name="marshal">How a change observed off the UI thread is delivered to it.
  ///     </param>
  public WorkspaceUiViewModel(string workspaceRoot, Func<Result<WorkspaceUiContext>> context,
      Action<Action>? marshal = null)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
    ArgumentNullException.ThrowIfNull(context);
    _workspaceRoot = workspaceRoot;
    _context = context;
    _marshal = marshal ?? (action => Avalonia.Threading.Dispatcher.UIThread.Post(action));
    _presence = new WorkspaceUiPresenceWatcher(workspaceRoot);
    HasUi = _presence.Present;
    Status = _presence.Present ? Starting : string.Empty;
    _presence.Changed += OnPresenceChanged;
    _presence.Start();
  }

  /// <summary>The control the tab shows, or null until the UI has been built or while its
  ///     source does not compile.</summary>
  [ObservableProperty]
  public partial Control? Content { get; private set; }

  /// <summary>What the tab says while there is no control: that it is starting, or why it
  ///     could not be built. Empty when there is nothing to report, which is the case for a
  ///     workspace with no UI to compile.</summary>
  [ObservableProperty]
  public partial string Status { get; private set; } = string.Empty;

  /// <summary>Whether the UI is on screen, so the tab can show its status instead.</summary>
  public bool HasPage => Content is not null;

  /// <summary>Whether the workspace authors a UI right now: the entry file exists. The tab
  ///     follows this, so a UI written while the window is open is compiled and shown without
  ///     the window being reopened, and one deleted under an open tab gives way to the
  ///     placeholder.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ShowsPlaceholder))]
  public partial bool HasUi { get; private set; }

  /// <summary>Whether the tab shows the placeholder page: the workspace has no entry file, so
  ///     there is no control to show and the tab says what it is for instead.</summary>
  public bool ShowsPlaceholder => !HasUi;

  /// <summary>Compiles the UI and builds its control, once, and shows it.
  ///     <para>THE FIRST SELECTION IS THE LOAD. Every later selection is a no-op, so moving
  ///     between tabs never recompiles the source or rebuilds a control that is still on
  ///     screen.</para></summary>
  /// <returns>A task that settles when the UI is on screen or has refused.</returns>
  public Task ActivateAsync()
  {
    if (_activated || _disposed)
    {
      return Task.CompletedTask;
    }

    if (!HasUi)
    {
      return Task.CompletedTask;
    }

    _activated = true;
    Load();
    Watch();
    return Task.CompletedTask;
  }

  /// <summary>Compiles the source again and shows the result.
  ///     <para>THE OLD CONTROL GOES FIRST. Its types live in the assembly the load context
  ///     holds, so dropping it before unloading is what lets the rebuild replace the UI
  ///     instead of stacking a second copy of it.</para></summary>
  /// <returns>A task that settles when the panel shows the new control or the compiler's
  ///     complaint.</returns>
  [RelayCommand]
  public Task ReloadAsync()
  {
    if (_disposed)
    {
      return Task.CompletedTask;
    }

    Release();
    Load();
    return Task.CompletedTask;
  }

  /// <summary>Compiles the source, loads it and places the control it built.</summary>
  private void Load()
  {
    WorkspaceUiContext? services = _services;
    if (services is null)
    {
      Result<WorkspaceUiContext> resolved = _context();
      if (!resolved.IsSuccess)
      {
        Status = resolved.Error.Message;
        return;
      }

      services = resolved.Value;
      _services = services;
    }

    WorkspaceUiSource source = new(_workspaceRoot,
        Path.Combine(_workspaceRoot, WorkspaceUiConvention.RelativeDirectory),
        Path.Combine(_workspaceRoot, WorkspaceUiConvention.RelativeDirectory,
            WorkspaceUiConvention.EntryFileName));
    Result<WorkspaceUiAssembly> loaded = WorkspaceUiLoader.Load(source, CancellationToken.None);
    if (!loaded.IsSuccess)
    {
      Status = loaded.Error.Message;
      return;
    }

    _assembly = loaded.Value;
    Content = _assembly.Create(services);
    Status = string.Empty;
    OnPropertyChanged(nameof(HasPage));
  }

  /// <summary>Drops the control and unloads the assembly that built it.</summary>
  private void Release()
  {
    Content = null;
    OnPropertyChanged(nameof(HasPage));
    _assembly?.Dispose();
    _assembly = null;
  }

  /// <summary>Watches the UI's source, so an edit made in a conversation shows up in the panel
  ///     without the reader asking for it.</summary>
  private void Watch()
  {
    string directory = Path.Combine(_workspaceRoot, WorkspaceUiConvention.RelativeDirectory);
    if (!Directory.Exists(directory))
    {
      return;
    }

    FileSystemWatcher watch = new(directory)
    {
      IncludeSubdirectories = true,
      NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
    };
    watch.Changed += OnSourceChanged;
    watch.Created += OnSourceChanged;
    watch.Deleted += OnSourceChanged;
    watch.Renamed += OnSourceChanged;
    watch.EnableRaisingEvents = true;

    FileSystemWatcher? previous = Interlocked.Exchange(ref _watch, watch);
    previous?.Dispose();
  }

  /// <summary>A change of presence arrives on the watcher's thread, so it is delivered to
  ///     the UI thread before it touches anything bound to the window.</summary>
  /// <param name="sender">The watcher that raised it.</param>
  /// <param name="e">The change, carrying whether the entry file exists now.</param>
  private void OnPresenceChanged(object? sender, WorkspaceUiPresenceChangedEventArgs e) =>
      _marshal(() => ApplyPresence(e.Present));

  /// <summary>Applies a change of presence: a UI that appeared offers a tab, and one that
  ///     vanished takes its control and its services with it.</summary>
  /// <param name="present">Whether the entry file exists now.</param>
  private void ApplyPresence(bool present)
  {
    if (_disposed || HasUi == present)
    {
      return;
    }

    Status = present ? Starting : string.Empty;
    HasUi = present;
    if (!present)
    {
      _ = StopAsync();
    }
  }

  /// <summary>Stops showing the UI: the control is dropped, the assembly unloaded and the
  ///     workspace's services released, so the next selection starts fresh. The source watch
  ///     goes too, because the directory it was watching is the thing that went away.
  ///     </summary>
  private async Task StopAsync()
  {
    _activated = false;
    Release();
    Unwatch();

    WorkspaceUiContext? services = _services;
    _services = null;
    if (services is not null)
    {
      await services.DisposeAsync().ConfigureAwait(false);
    }
  }

  /// <summary>Coalesces a burst of file events into one rebuild.</summary>
  private void OnSourceChanged(object sender, FileSystemEventArgs e)
  {
    _pending?.Cancel();
    _pending?.Dispose();
    _pending = new CancellationTokenSource();
    CancellationToken token = _pending.Token;

    _ = Task.Run(async () =>
    {
      try
      {
        await Task.Delay(ChangeSettle, token).ConfigureAwait(false);
      }
      catch (OperationCanceledException)
      {
        return;
      }

      await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(ReloadAsync).ConfigureAwait(false);
    }, token);
  }

  /// <summary>Stops watching the UI's source. Called from the presence thread when the UI
  ///     goes away and from disposal, so the field is taken rather than read: exactly one
  ///     caller gets the watcher and the other finds nothing left to stop.</summary>
  private void Unwatch()
  {
    FileSystemWatcher? watch = Interlocked.Exchange(ref _watch, null);
    if (watch is null)
    {
      return;
    }

    watch.EnableRaisingEvents = false;
    watch.Changed -= OnSourceChanged;
    watch.Created -= OnSourceChanged;
    watch.Deleted -= OnSourceChanged;
    watch.Renamed -= OnSourceChanged;
    watch.Dispose();
  }

  /// <inheritdoc />
  public async ValueTask DisposeAsync()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _presence.Changed -= OnPresenceChanged;
    _presence.Dispose();
    Unwatch();
    Release();

    if (_pending is not null)
    {
      await _pending.CancelAsync().ConfigureAwait(false);
      _pending.Dispose();
      _pending = null;
    }

    WorkspaceUiContext? services = _services;
    _services = null;
    if (services is not null)
    {
      await services.DisposeAsync().ConfigureAwait(false);
    }
  }
}
