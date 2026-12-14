using System.Globalization;
using System.Net.Http.Headers;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUi.ACL;
using eThangAgent.WorkspaceUiDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>This workspace's own UI, as the window hosts it.
///     <para>IT STARTS NOTHING UNTIL THE TAB IS OPENED. A workspace UI is a browser engine, a
///     compiler and an HTTP listener; a workspace whose UI nobody opened should pay for none of
///     them, so the server starts on the tab's first selection and not before.</para>
///     <para>THE PAGE IS AN ORDINARY CLIENT OF THE HARNESS. It is served from the harness's own
///     loopback origin and calls the same <c>/v1</c> surface any other client calls, so the
///     panel is a browser pointed at the harness rather than a bridge into it - and the same UI
///     opens in a browser with nothing changed.</para></summary>
internal sealed partial class WorkspaceUiViewModel : ObservableObject, IAsyncDisposable
{
  /// <summary>How long a change under the UI's source waits before it is compiled, so a save
  ///     that writes several files compiles once rather than once per file.</summary>
  private static readonly TimeSpan ChangeSettle = TimeSpan.FromMilliseconds(500);

  private readonly string _workspaceRoot;
  private readonly Func<CancellationToken, Task<Result<WorkspaceUiEndpoint>>> _start;
  private readonly Action<Action> _marshal;
  private readonly WorkspaceUiPresenceWatcher _presence;
  private readonly HttpClient _http = new();
  private WorkspaceUiEndpoint? _endpoint;
  private FileSystemWatcher? _watch;
  private CancellationTokenSource? _pending;
  private int _revision;
  private bool _activated;
  private bool _disposed;

  /// <summary>Binds to a workspace's UI, starting the server when the tab is first opened.
  ///     </summary>
  /// <param name="workspaceRoot">The absolute workspace root.</param>
  public WorkspaceUiViewModel(string workspaceRoot)
      : this(workspaceRoot, (ct) => WorkspaceUiProcess.StartAsync(workspaceRoot, ct))
  {
  }

  /// <summary>Binds to a workspace's UI through a named starter, so a test can host the tab
  ///     without opening a listener.</summary>
  /// <param name="workspaceRoot">The absolute workspace root.</param>
  /// <param name="start">How the server is started.</param>
  /// <param name="marshal">How a change observed off the UI thread is delivered to it.
  ///     </param>
  public WorkspaceUiViewModel(string workspaceRoot,
      Func<CancellationToken, Task<Result<WorkspaceUiEndpoint>>> start,
      Action<Action>? marshal = null)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
    ArgumentNullException.ThrowIfNull(start);
    _workspaceRoot = workspaceRoot;
    _start = start;
    _marshal = marshal ?? (action => Avalonia.Threading.Dispatcher.UIThread.Post(action));
    _presence = new WorkspaceUiPresenceWatcher(workspaceRoot);
    HasUi = _presence.Present;
    _presence.Changed += OnPresenceChanged;
    _presence.Start();
  }

  /// <summary>The address the panel shows, or null until the server is listening.</summary>
  [ObservableProperty]
  public partial Uri? PageAddress { get; private set; }

  /// <summary>What the tab says while there is no page: that it is starting, or why it could
  ///     not.</summary>
  [ObservableProperty]
  public partial string Status { get; private set; } = "Starting the workspace UI\u2026";

  /// <summary>Whether the page is on screen, so the tab can show its status instead.</summary>
  public bool HasPage => PageAddress is not null;

  /// <summary>Whether the workspace authors a UI right now: the entry file exists. The tab
  ///     strip follows this, so a UI written while the window is open gets its tab without the
  ///     window being reopened, and one deleted under an open tab takes the tab with it.</summary>
  [ObservableProperty]
  public partial bool HasUi { get; private set; }

  /// <summary>Starts the server, once, and points the panel at it.
  ///     <para>THE FIRST SELECTION IS THE START. Every later selection is a no-op, so moving
  ///     between tabs never restarts a browser engine or recompiles the source.</para>
  ///     </summary>
  /// <returns>A task that settles when the server is listening or has refused.</returns>
  public async Task ActivateAsync()
  {
    if (_activated || _disposed)
    {
      return;
    }

    if (!HasUi)
    {
      Status = "This workspace has no UI: it needs a .ethang/ui/main.ts.";
      return;
    }

    _activated = true;
    Result<WorkspaceUiEndpoint> started = await _start(CancellationToken.None)
        .ConfigureAwait(true);
    if (!started.IsSuccess)
    {
      Status = started.Error.Message;
      return;
    }

    _endpoint = started.Value;
    Status = string.Empty;
    PageAddress = _endpoint.PageAddress;
    OnPropertyChanged(nameof(HasPage));
    Watch();
  }

  /// <summary>Compiles the source again and shows the result.
  ///     <para>THE COMPILE COMES FIRST. A reload that raced the compile would show the previous
  ///     module, which is exactly the state the author asked to leave behind.</para>
  ///     </summary>
  /// <returns>A task that settles when the panel has been pointed at the new module.</returns>
  [RelayCommand]
  public async Task ReloadAsync()
  {
    if (_endpoint is not { } endpoint)
    {
      return;
    }

    using HttpRequestMessage request = new(HttpMethod.Post,
        new Uri(endpoint.PageAddress, "rebuild"));
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", endpoint.BearerToken);

    try
    {
      using HttpResponseMessage response = await _http.SendAsync(request, CancellationToken.None)
          .ConfigureAwait(true);
    }
    catch (HttpRequestException)
    {
      // A rebuild that could not be asked for leaves the panel on the module it already has,
      // which is a working page rather than a broken one.
    }

    _revision++;
    PageAddress = Bump(endpoint.PageAddress, _revision);
    OnPropertyChanged(nameof(HasPage));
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

    _watch = new FileSystemWatcher(directory)
    {
      IncludeSubdirectories = true,
      NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
    };
    _watch.Changed += OnSourceChanged;
    _watch.Created += OnSourceChanged;
    _watch.Deleted += OnSourceChanged;
    _watch.Renamed += OnSourceChanged;
    _watch.EnableRaisingEvents = true;
  }

  /// <summary>A change of presence arrives on the watcher's thread, so it is delivered to
  ///     the UI thread before it touches anything bound to the window.</summary>
  /// <param name="sender">The watcher that raised it.</param>
  /// <param name="e">The change, carrying whether the entry file exists now.</param>
  private void OnPresenceChanged(object? sender, WorkspaceUiPresenceChangedEventArgs e) =>
      _marshal(() => ApplyPresence(e.Present));

  /// <summary>Applies a change of presence: a UI that appeared offers a tab, and one that
  ///     vanished takes its server and its page with it.</summary>
  /// <param name="present">Whether the entry file exists now.</param>
  private void ApplyPresence(bool present)
  {
    if (_disposed || HasUi == present)
    {
      return;
    }

    HasUi = present;
    Status = "Starting the workspace UI\u2026";
    if (!present)
    {
      _ = StopAsync();
    }
  }

  /// <summary>Stops serving the UI: the server is released, the page is dropped and the
  ///     next selection starts a fresh one. The source watch goes too, because the directory
  ///     it was watching is the thing that went away.</summary>
  private async Task StopAsync()
  {
    _activated = false;
    _revision = 0;
    PageAddress = null;
    OnPropertyChanged(nameof(HasPage));
    Unwatch();

    WorkspaceUiEndpoint? endpoint = _endpoint;
    _endpoint = null;
    if (endpoint?.Server is { } server)
    {
      await server.DisposeAsync().ConfigureAwait(false);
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

  /// <summary>The page's address with a revision, so the panel navigates instead of ignoring a
  ///     URL it is already showing.</summary>
  /// <param name="address">The address the server reported.</param>
  /// <param name="revision">The revision to carry.</param>
  /// <returns>The address to load.</returns>
  private static Uri Bump(Uri address, int revision)
  {
    UriBuilder builder = new(address)
    {
      Query = address.Query.TrimStart('?') + "&r="
          + revision.ToString(CultureInfo.InvariantCulture),
    };
    return builder.Uri;
  }

  /// <summary>Stops watching the UI's source.</summary>
  private void Unwatch()
  {
    if (_watch is null)
    {
      return;
    }

    _watch.EnableRaisingEvents = false;
    _watch.Changed -= OnSourceChanged;
    _watch.Created -= OnSourceChanged;
    _watch.Deleted -= OnSourceChanged;
    _watch.Renamed -= OnSourceChanged;
    _watch.Dispose();
    _watch = null;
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

    if (_pending is not null)
    {
      await _pending.CancelAsync().ConfigureAwait(false);
      _pending.Dispose();
      _pending = null;
    }

    _http.Dispose();

    if (_endpoint?.Server is { } server)
    {
      await server.DisposeAsync().ConfigureAwait(false);
    }

    _endpoint = null;
  }
}
