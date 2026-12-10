using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Serialization;
using eThangAgent.ToolDomain.FileClaims;
using eThangAgent.ToolDomain.Lsp;
using StreamJsonRpc;

namespace eThangAgent.Lsp.ACL;

public static class LspProtocol
{
  public const int ProtocolVersion = 1;
}

/// <summary>The hello a host sends when it connects to a workspace daemon.</summary>
public sealed record LspHello(string WorkspaceId, string AppInstanceId);

/// <summary>The daemon's answer to hello: the protocol it speaks, the workspace it serves,
/// and the identity of the process that answered.</summary>
public sealed record LspHelloResult(int ProtocolVersion, string WorkspaceId, int DaemonPid, string DaemonInstanceId);

/// <summary>One file claim operation: the path and the session asking for it.</summary>
public sealed record LspClaimRequest(string Path, string SessionId);

/// <summary>One path-scoped query: the advisory diagnostics pull.</summary>
public sealed record LspPathRequest(string Path);

/// <summary>One symbol query: the action, the document, the symbol, and the walk depth.</summary>
#pragma warning disable CA1056 // Named decision: LSP file URIs are opaque strings on the wire; the ACL owns URI mapping.
public sealed record LspSymbolRequest(
    string Action, string Uri, string SymbolName, int Occurrence, int Depth, string NewName);
#pragma warning restore CA1056

/// <summary>The daemon's answer to a stop request: true when it accepted and is exiting.
/// </summary>
public sealed record LspShutdownResult(bool Shutdown);

/// <summary>One host's connection to a workspace's language-server daemon. Every query,
/// claim, and watcher announcement rides it; framing, request ids, and cancellation
/// belong to <see cref="JsonRpc"/>.</summary>
public sealed class LspPipeClient : IDisposable
{
  /// <summary>How long one request may wait for its reply before the caller is told it
  /// timed out. Independent of the caller's own budget, so a request that outlives its
  /// caller cannot hold a pending entry for the life of the connection.</summary>
  private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

  private readonly NamedPipeClientStream _pipe;
  private readonly JsonRpc _rpc;
  private volatile bool _broken;
  private int _disposed;

  private LspPipeClient(NamedPipeClientStream pipe, JsonRpc rpc)
  {
    _pipe = pipe;
    _rpc = rpc;
  }

  public string WorkspaceId { get; private set; } = string.Empty;

  public int ProtocolVersion { get; private set; }

  /// <summary>True once this client can no longer reach its daemon: the server has hung
  ///     up, or a write or read on the pipe has failed. The owner discards a broken client
  ///     and reconnects instead of reusing it.</summary>
  public bool IsBroken
  {
    get
    {
      if (_broken || _rpc.Completion.IsCompleted)
      {
        return true;
      }

      try
      {
        return !_pipe.IsConnected;
      }
      catch (ObjectDisposedException)
      {
        return true;
      }
    }
  }

  public static async Task<LspPipeClient> ConnectAsync(string pipeName, string workspaceId, string appInstanceId, CancellationToken ct = default)
  {
    NamedPipeClientStream pipe = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
    await pipe.ConnectAsync(ct).ConfigureAwait(false);
    JsonRpc rpc = LspPipeWire.Create(pipe);
    LspPipeClient client = new(pipe, rpc);
    try
    {
      LspHelloResult hello = await rpc
          .InvokeWithParameterObjectAsync<LspHelloResult>("hello", new LspHello(workspaceId, appInstanceId), ct)
          .ConfigureAwait(false);
      client.WorkspaceId = hello.WorkspaceId;
      client.ProtocolVersion = hello.ProtocolVersion;
      return client;
    }
    catch (RemoteInvocationException ex) when (ex.ErrorCode == LspPipeWire.WorkspaceMismatchErrorCode)
    {
      client.Dispose();
      throw new LspWorkspaceMismatchException("workspace-mismatch");
    }
    catch (RemoteInvocationException ex)
    {
      client.Dispose();
      throw new InvalidOperationException("hello error: " + ex.ErrorCode.ToString(CultureInfo.InvariantCulture), ex);
    }
    catch
    {
      client.Dispose();
      throw;
    }
  }

  /// <summary>Acquires a file claim in the daemon's shared store (issue #363).</summary>
  public Task<FileClaimResult> AcquireClaimAsync(string path, string sessionId, CancellationToken ct = default)
    => RequestAsync<FileClaimResult>("file-claim.acquire", new LspClaimRequest(path, sessionId), ct);

  /// <summary>Renews the caller's own file claim in the daemon store (issue #363).</summary>
  public Task<FileClaimResult> RenewClaimAsync(string path, string sessionId, CancellationToken ct = default)
    => RequestAsync<FileClaimResult>("file-claim.renew", new LspClaimRequest(path, sessionId), ct);

  /// <summary>Releases the caller's own file claim in the daemon store (issue #363).</summary>
  public Task<bool> ReleaseClaimAsync(string path, string sessionId, CancellationToken ct = default)
    => RequestAsync<bool>("file-claim.release", new LspClaimRequest(path, sessionId), ct);

  /// <summary>Queries advisory diagnostics for one file from the daemon.</summary>
  public Task<AdvisoryDiagnosticsResult> GetDiagnosticsAsync(string path, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(path);
    return RequestAsync<AdvisoryDiagnosticsResult>("lsp.diagnostics", new LspPathRequest(path), ct);
  }

  /// <summary>Issues one lsp.symbol query and returns the daemon's answer.</summary>
  public Task<LspSymbolResult> SymbolAsync(string action, string uri, string symbolName, int occurrence, int depth, string newName = "", CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(action);
    return RequestAsync<LspSymbolResult>("lsp.symbol", new LspSymbolRequest(action, uri, symbolName, occurrence, depth, newName), ct);
  }

  /// <summary>Asks the daemon to stop when this is its last client. Answers true when the
  ///     daemon accepted and is exiting, false when other hosts still hold it. A daemon that
  ///     cannot answer is already gone, which is the outcome the caller wanted.</summary>
  public async Task<bool> ShutdownIfIdleAsync(CancellationToken ct = default)
  {
    try
    {
      LspShutdownResult result = await RequestAsync<LspShutdownResult>("daemon.shutdown-if-idle", null, ct).ConfigureAwait(false);
      return result.Shutdown;
    }
    catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException or InvalidOperationException)
    {
      return false;
    }
  }

  /// <summary>Sends one watcher.announce notification over the pipe.</summary>
  public async Task SendWatcherAnnouncementAsync(WatcherAnnouncement announcement, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(announcement);
    ct.ThrowIfCancellationRequested();
    await _rpc.NotifyWithParameterObjectAsync(WatcherAnnouncement.MethodName, announcement).ConfigureAwait(false);
  }

  public void Dispose()
  {
    if (Interlocked.Exchange(ref _disposed, 1) != 0)
    {
      return;
    }

    _broken = true;
    _rpc.Dispose();
    _pipe.Dispose();
  }

  /// <summary>One request, bounded by the caller's budget and by this client's own reply
  ///     deadline. A daemon that does not answer is reported as a timeout; a daemon that
  ///     answers with an error is reported as the failure it is.</summary>
  private async Task<T> RequestAsync<T>(string method, object? parameters, CancellationToken ct)
  {
    if (IsBroken)
    {
      throw new IOException("the daemon connection is broken");
    }

    using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
    deadline.CancelAfter(RequestTimeout);
    try
    {
      Task<T> pending = parameters is null
          ? _rpc.InvokeAsync<T>(method)
          : _rpc.InvokeWithParameterObjectAsync<T>(method, parameters, deadline.Token);
      return await pending.WaitAsync(deadline.Token).ConfigureAwait(false);
    }
    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
    {
      throw new TimeoutException(method + " timed out");
    }
    catch (ConnectionLostException ex)
    {
      // A lost connection is the declared IOException a caller already handles, not a
      // library-specific type leaking out of the ACL.
      throw new IOException("the daemon connection was lost", ex);
    }
    catch (RemoteInvocationException ex)
    {
      throw new InvalidOperationException(method + " error: " + ex.ErrorCode.ToString(CultureInfo.InvariantCulture), ex);
    }
  }
}
