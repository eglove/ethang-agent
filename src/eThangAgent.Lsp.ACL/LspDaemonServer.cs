using System.Collections.Concurrent;
using System.IO.Pipes;
using eThangAgent.ToolDomain.FileClaims;
using eThangAgent.ToolDomain.Lsp;
using StreamJsonRpc;

namespace eThangAgent.Lsp.ACL;

/// <summary>The workspace's language-server daemon: one named pipe serving every host in a
/// workspace. Each accepted connection is its own <see cref="JsonRpc"/> over the pipe, so
/// framing, request ids, dispatch, and cancellation belong to the library and every
/// connection is served concurrently - one slow query no longer holds the pipe against the
/// others.</summary>
public sealed class LspDaemonServer : IDisposable
{
  private readonly string _pipeName;
  private readonly string _workspaceId;
  private readonly Func<Task> _onConnected;
  private readonly string _daemonInstanceId = Guid.NewGuid().ToString("N");
  private readonly IFileClaimStore _claimStore;
  private readonly ConcurrentDictionary<NamedPipeServerStream, byte> _connections = new();
  private readonly CancellationTokenSource _shutdownCts = new();
  private readonly Lock _gate = new();
  private LspDocumentSync? _forwarder;
  private LspServerSet? _servers;
  private Func<CancellationToken, Task<LspServerSet>>? _serversProvider;
  private Task<LspServerSet>? _startingServers;
  private LspDiagnosticsService? _diagnosticsService;
  private LspSymbolService? _symbolService;
  private Func<CancellationToken, Task>? _restartHook;
  private Task? _ready;

  /// <summary>Cancelled when the last client asks the daemon to stop. A workspace's daemon
  ///     serves every host in that workspace, so it outlives the session that happened to
  ///     start it - otherwise one session's exit destroys the warm server every sibling is
  ///     using, and the next session pays a full solution load again. The stop is a request
  ///     from the departing client, not a timer: nothing polls for idleness.</summary>
  public CancellationToken ShutdownToken => _shutdownCts.Token;

  public LspDaemonServer(string pipeName, string workspaceId, Func<Task> onConnected, IFileClaimStore? claimStore = null)
  {
    _pipeName = pipeName;
    _workspaceId = workspaceId;
    _onConnected = onConnected;
    _claimStore = claimStore ?? new SharedFileClaimStore();
  }

  public string DaemonInstanceId => _daemonInstanceId;

  /// <summary>Attaches the document-sync forwarder (issue #362): watcher.announce
  /// notifications received on the pipe are applied to it after hello.</summary>
  public void AttachForwarder(LspDocumentSync forwarder) => _forwarder = forwarder ?? throw new ArgumentNullException(nameof(forwarder));

  /// <summary>Attaches the workspace's running servers. Every request is then routed by the
  ///     path it names: a watcher announcement reaches each server for the paths its own
  ///     extensions claim, and a diagnostics or symbol request reaches the server claiming
  ///     that document's extension. A path no server claims is answered empty, never as an
  ///     error.</summary>
  public void AttachServers(LspServerSet servers) => _servers = servers ?? throw new ArgumentNullException(nameof(servers));

  /// <summary>Attaches the workspace's running servers as work in progress, so the daemon
  ///     answers its pipe while the servers are still starting. A language server can take far
  ///     longer to initialize than a caller's connect budget, and a daemon that is unreachable
  ///     until then is a workspace with no language server at all.</summary>
  public void AttachServers(Func<CancellationToken, Task<LspServerSet>> servers) =>
      _serversProvider = servers ?? throw new ArgumentNullException(nameof(servers));

  public void AttachDiagnosticsService(LspDiagnosticsService service) => _diagnosticsService = service ?? throw new ArgumentNullException(nameof(service));

  public void AttachSymbolService(LspSymbolService service) => _symbolService = service ?? throw new ArgumentNullException(nameof(service));

  public void AttachRestartHook(Func<CancellationToken, Task> hook) => _restartHook = hook ?? throw new ArgumentNullException(nameof(hook));

  public async Task ServeOnceAsync(CancellationToken ct = default)
  {
    NamedPipeServerStream server = new(_pipeName, PipeDirection.InOut, 8, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    try
    {
      await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
      _ = _connections.TryAdd(server, 0);
      await ServeConnectionAsync(server, ct).ConfigureAwait(false);
    }
    finally
    {
      _ = _connections.TryRemove(server, out _);
      await server.DisposeAsync().ConfigureAwait(false);
    }
  }

  /// <summary>Serves connections until the token cancels. Each accepted connection is
  ///     handed to its own serve loop, so every host in the workspace reaches the same
  ///     daemon store concurrently; a single sequential accept loop would let one long-lived
  ///     host starve every sibling.</summary>
  public async Task ServeUntilClosedAsync(CancellationToken ct = default)
  {
    while (!ct.IsCancellationRequested)
    {
      NamedPipeServerStream server = new(_pipeName, PipeDirection.InOut, 8, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
      try
      {
        await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
      }
      catch (OperationCanceledException) when (ct.IsCancellationRequested)
      {
        await server.DisposeAsync().ConfigureAwait(false);
        return;
      }
      catch (IOException)
      {
        await server.DisposeAsync().ConfigureAwait(false);
        return;
      }

      _ = _connections.TryAdd(server, 0);
      _ = Task.Run(() => ServeConnectionAsync(server, ct), CancellationToken.None);
    }
  }

  /// <summary>Serves one connected host for the life of the connection. The connection is
  ///     live until the host hangs up, so the serve loop is the library's completion.</summary>
  private async Task ServeConnectionAsync(NamedPipeServerStream server, CancellationToken ct)
  {
    try
    {
      using JsonRpc rpc = LspPipeWire.Create(server, new LspDaemonTarget(this));
      await rpc.Completion.WaitAsync(ct).ConfigureAwait(false);
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested)
    {
    }
    catch (IOException)
    {
    }
    catch (ObjectDisposedException)
    {
    }
    // Named decision (CA1031): the serve loop is this connection's fault boundary. Any other
    // failure means the connection is gone, and it must not escape into an unobserved task.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception)
    {
    }
#pragma warning restore CA1031
    finally
    {
      _ = _connections.TryRemove(server, out _);
      await server.DisposeAsync().ConfigureAwait(false);
    }
  }

  /// <summary>The workspace's running servers, waiting for a start that is still in progress.
  ///     A start that fails leaves no servers, which is the same answer as a workspace that
  ///     needed none: an empty result, never a failed request.</summary>
  private async Task<LspServerSet?> ServersAsync(CancellationToken ct)
  {
    LspServerSet? started = CurrentServers();
    if (started is not null)
    {
      return started;
    }

    Task? ready;
    lock (_gate)
    {
      ready = _ready;
    }

    if (ready is not null)
    {
      try
      {
        await ready.WaitAsync(ct).ConfigureAwait(false);
      }
      catch (Exception ex) when (IsExpectedStartFailure(ex))
      {
      }
    }

    started = CurrentServers();
    if (started is not null)
    {
      return started;
    }

    if (_serversProvider is null)
    {
      return null;
    }

    try
    {
      Task<LspServerSet> starting;
      lock (_gate)
      {
        _startingServers ??= _serversProvider(ct);
        starting = _startingServers;
      }

      _servers = await starting.WaitAsync(ct).ConfigureAwait(false);
      _serversProvider = null;
      return _servers;
    }
    catch (Exception ex) when (IsExpectedStartFailure(ex))
    {
      return null;
    }
  }

  /// <summary>The servers this daemon holds right now. A method rather than a field read
  ///     because the readiness task populates them from another thread.</summary>
  private LspServerSet? CurrentServers() => _servers;

  /// <summary>The failures a server start reports as 'no servers', never as a failed request.
  ///     </summary>
  private static bool IsExpectedStartFailure(Exception ex)
    => ex is IOException or InvalidOperationException or TimeoutException
        or System.ComponentModel.Win32Exception or OperationCanceledException;

  /// <summary>The diagnostics for one path: from the server claiming its extension when the
  ///     daemon holds a set, from the single attached service when it holds only that, and
  ///     Unavailable when it holds neither.</summary>
  private async Task<LspDiagnosticsResult> PullDiagnosticsAsync(string path, string uri, CancellationToken ct)
  {
    LspServerSet? servers = await ServersAsync(ct).ConfigureAwait(false);
    if (servers is not null)
    {
      return await servers.GetDiagnosticsAsync(path, ct).ConfigureAwait(false);
    }

    if (_diagnosticsService is null)
    {
      return new LspDiagnosticsResult(LspDiagnosticsState.Unavailable, []);
    }

    return await _diagnosticsService.PullAsync(uri, ct).ConfigureAwait(false);
  }

  /// <summary>Starts the workspace's servers once, off the calling thread: the hello reply
  ///     must reach the host before a start that can take minutes, and every request that
  ///     needs the servers waits on this task instead.</summary>
  private Task StartReadiness()
  {
    lock (_gate)
    {
      return _ready ??= Task.Run(() => RunReadinessAsync(_shutdownCts.Token), CancellationToken.None);
    }
  }

  private async Task RunReadinessAsync(CancellationToken ct)
  {
    try
    {
      await _onConnected().ConfigureAwait(false);
      if (_restartHook is not null)
      {
        await _restartHook(ct).ConfigureAwait(false);
      }
    }
    catch (Exception ex) when (IsExpectedStartFailure(ex))
    {
    }
  }

  public void Dispose()
  {
    foreach (NamedPipeServerStream connection in _connections.Keys)
    {
      connection.Dispose();
    }

    _connections.Clear();
    _servers?.Dispose();
    _servers = null;
    _shutdownCts.Dispose();
  }

  /// <summary>Every request a host makes of the daemon. A method this type does not declare
  ///     is answered by <see cref="JsonRpc"/> with the JSON-RPC method-not-found reply.
  ///     </summary>
  private sealed class LspDaemonTarget(LspDaemonServer server)
  {
    [JsonRpcMethod("hello", UseSingleObjectParameterDeserialization = true)]
    public LspHelloResult Hello(LspHello hello)
    {
      ArgumentNullException.ThrowIfNull(hello);
      if (!string.Equals(hello.WorkspaceId, server._workspaceId, StringComparison.Ordinal))
      {
        throw new LocalRpcException("workspace mismatch") { ErrorCode = LspPipeWire.WorkspaceMismatchErrorCode };
      }

      _ = server.StartReadiness();
      return new LspHelloResult(
          LspProtocol.ProtocolVersion, server._workspaceId, Environment.ProcessId, server._daemonInstanceId);
    }

    [JsonRpcMethod(WatcherAnnouncement.MethodName, UseSingleObjectParameterDeserialization = true)]
    public async Task Announce(WatcherAnnouncement announcement)
    {
      ArgumentNullException.ThrowIfNull(announcement);
      LspServerSet? servers = await server.ServersAsync(CancellationToken.None).ConfigureAwait(false);
      if (servers is not null)
      {
        await servers.ApplyAnnouncementAsync(announcement, CancellationToken.None).ConfigureAwait(false);
        return;
      }

      if (server._forwarder is not null)
      {
        await server._forwarder.ApplyAsync(announcement, CancellationToken.None).ConfigureAwait(false);
      }
    }

    [JsonRpcMethod("file-claim.acquire", UseSingleObjectParameterDeserialization = true)]
    public FileClaimResult Acquire(LspClaimRequest request)
      => server._claimStore.Acquire(server._workspaceId, request.Path, request.SessionId, DateTimeOffset.UtcNow);

    [JsonRpcMethod("file-claim.renew", UseSingleObjectParameterDeserialization = true)]
    public FileClaimResult Renew(LspClaimRequest request)
      => server._claimStore.Renew(server._workspaceId, request.Path, request.SessionId, DateTimeOffset.UtcNow);

    [JsonRpcMethod("file-claim.release", UseSingleObjectParameterDeserialization = true)]
    public bool Release(LspClaimRequest request)
      => server._claimStore.Release(server._workspaceId, request.Path, request.SessionId, DateTimeOffset.UtcNow);

    [JsonRpcMethod("lsp.diagnostics", UseSingleObjectParameterDeserialization = true)]
    public async Task<AdvisoryDiagnosticsResult> Diagnostics(LspPathRequest request)
    {
      ArgumentNullException.ThrowIfNull(request);
      string uri = LspUriMapper.ToUri(request.Path);
      LspDiagnosticsResult result = await server
          .PullDiagnosticsAsync(request.Path, uri, CancellationToken.None).ConfigureAwait(false);
      List<AdvisoryDiagnostic> diagnostics = [];
      foreach (LspDiagnostic diagnostic in result.Diagnostics)
      {
        // The advisory surface numbers lines from one; the language server numbers from zero.
        diagnostics.Add(new AdvisoryDiagnostic(
            diagnostic.StartLine + 1, diagnostic.StartCharacter,
            diagnostic.EndLine + 1, diagnostic.EndCharacter,
            diagnostic.Code, diagnostic.Message));
      }

      return new AdvisoryDiagnosticsResult(
          MapState(result.State), diagnostics, LanguageId: result.LanguageId);
    }

    [JsonRpcMethod("lsp.symbol", UseSingleObjectParameterDeserialization = true)]
    public async Task<LspSymbolResult> Symbol(LspSymbolRequest request)
    {
      ArgumentNullException.ThrowIfNull(request);
      LspServerSet? routing = await server.ServersAsync(CancellationToken.None).ConfigureAwait(false);
      if (routing is not null)
      {
        return await routing.QuerySymbolAsync(
            request.Action, request.Uri, request.SymbolName,
            request.Occurrence, request.Depth, request.NewName, CancellationToken.None).ConfigureAwait(false);
      }

      if (server._symbolService is null)
      {
        return new LspSymbolResult(LspSymbolState.Unavailable, []);
      }

      return await server._symbolService.ExecuteAsync(
          request.Action, request.Uri, request.SymbolName,
          request.Occurrence, request.Depth, request.NewName, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Stops the daemon when the asking connection is its only client. The count is
    ///     read before the answer is sent, so the answer describes the state the caller is
    ///     leaving behind: one connection means this caller, and nobody is left to serve.
    ///     </summary>
    [JsonRpcMethod("daemon.shutdown-if-idle")]
    public async Task<LspShutdownResult> ShutdownIfIdle()
    {
      bool last = server._connections.Count <= 1;
      if (last)
      {
        await server._shutdownCts.CancelAsync().ConfigureAwait(false);
      }

      return new LspShutdownResult(last);
    }

    private static AdvisoryDiagnosticsState MapState(LspDiagnosticsState state)
      => Enum.TryParse(state.ToString(), out AdvisoryDiagnosticsState parsed)
          ? parsed
          : AdvisoryDiagnosticsState.Unavailable;
  }
}
