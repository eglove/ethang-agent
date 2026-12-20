using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using StreamJsonRpc;

namespace eThangAgent.Lsp.ACL;

/// <summary>Outcome of one JSON-RPC request: success with raw result JSON, or a
/// labeled failure (Timeout / Unsupported / Error). Never blocks indefinitely.</summary>
public sealed record LspRequestResult(bool IsSuccess, string? ResultJson, string? ErrorCode, string? ErrorMessage)
{
  public static LspRequestResult Success(string json) => new(true, json, null, null);
  public static LspRequestResult Timeout(string method) => new(false, null, "Timeout", "server did not respond to " + method);
  public static LspRequestResult Unsupported(string method) => new(false, null, "Unsupported", "capability not advertised for " + method);
  public static LspRequestResult Error(string code, string message) => new(false, null, code, message);
}

/// <summary>JSON-RPC 2.0 over the language server's stdio (issue #353). Framing, request
/// ids, response correlation, server-to-client dispatch, and cancellation are
/// <see cref="JsonRpc"/>'s; this type is the language-server shape of that seam.
/// <para>THE WIRE IS Content-Length FRAMED AND THE SERIALIZER IS System.Text.Json, so the
/// ACL keeps one serializer and no second JSON stack.</para>
/// <para>SERVER REQUESTS ARE ANSWERED FROM <see cref="LspClientTarget"/>: workspace/configuration
/// with one null per requested item, client/registerCapability recorded and acknowledged,
/// and every method the target does not declare with the JSON-RPC method-not-found reply.
/// The session continues after an unimplemented server request.</para></summary>
public sealed class LspJsonRpcTransport
{
  private readonly Stream _input;
  private readonly Stream _output;
  private readonly TimeSpan _timeout;
  private readonly LspClientTarget _target = new();
  private readonly Lock _gate = new();

  /// <summary>The inbound stream a scripted peer writes into. Only a transport whose
  ///     caller scripted messages reads from it; every other transport reads the real
  ///     inbound stream directly, so production pays nothing for the test seam.</summary>
  private readonly Pipe _scriptedInbound = new();
  private readonly Queue<string> _scripted = new();
  private JsonRpc? _rpc;
  private volatile bool _closed;
  private bool _scriptedMode;

  public LspJsonRpcTransport(Stream input, Stream output, TimeSpan timeout)
  {
    _input = input ?? throw new ArgumentNullException(nameof(input));
    _output = output ?? throw new ArgumentNullException(nameof(output));
    _timeout = timeout;
  }

  /// <summary>The methods the server registered dynamically after initialize. A server
  /// that registers textDocument/diagnostic here advertises no static diagnosticProvider,
  /// so the registration is the only evidence the method is available.</summary>
  public IReadOnlyCollection<string> DynamicRegistrations => _target.Registrations();

  /// <summary>Registers a handler for server-to-client notifications (e.g. publishDiagnostics).</summary>
  public void OnNotification(Action<string> handler) => _target.NotificationHandler = handler ?? throw new ArgumentNullException(nameof(handler));

  /// <summary>Test hook: the peer sends <paramref name="json"/> once the client has written
  ///     its next message, so a scripted answer is always in flight against the request it
  ///     answers rather than racing it.</summary>
  public void EnqueueIncomingForTest(string json)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(json);
    lock (_scripted)
    {
      _scriptedMode = true;
      _scripted.Enqueue(json);
    }
  }

  /// <summary>Test hook: the peer is connected and sends nothing, so a request waits out its
  ///     budget instead of failing on a closed connection.</summary>
  public void UseSilentPeerForTest()
  {
    lock (_scripted)
    {
      _scriptedMode = true;
    }
  }

  /// <summary>Sends one request and reports its outcome. A server that does not answer
  ///     within the transport's timeout is reported as Timeout; a JSON-RPC error response
  ///     as Error carrying the server's code and message.</summary>
  public async Task<LspRequestResult> SendRequestAsync(string method, string paramsJson, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(method);
    ArgumentNullException.ThrowIfNull(paramsJson);
    if (_closed)
    {
      return LspRequestResult.Error("Closed", "the language server connection is closed");
    }

    JsonRpc rpc = EnsureRpc();
    using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
    deadline.CancelAfter(_timeout);
    try
    {
      using JsonDocument document = JsonDocument.Parse(paramsJson);
      JsonElement parameters = document.RootElement.Clone();
      Task<JsonElement> pending = rpc.InvokeWithParameterObjectAsync<JsonElement>(method, parameters, deadline.Token);
      await FlushScriptedAsync().ConfigureAwait(false);
      // The deadline bounds the CALLER's wait, not the connection's. A cancelled invoke also
      // asks the server to stop, and a server that never answers that asks forever, so the
      // wait is bounded here as well and the abandoned invoke is left to settle on its own.
      JsonElement result = await pending.WaitAsync(deadline.Token).ConfigureAwait(false);
      return LspRequestResult.Success(RawText(result));
    }
    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
    {
      return LspRequestResult.Timeout(method);
    }
    catch (RemoteInvocationException ex)
    {
      return LspRequestResult.Error(ex.ErrorCode.ToString(CultureInfo.InvariantCulture), ex.Message);
    }
    catch (ConnectionLostException)
    {
      return LspRequestResult.Error("Closed", "the language server connection is closed");
    }
  }

  /// <summary>Sends one notification. The caller's token is honoured up to the write; a
  ///     notification carries no answer, so there is nothing to cancel afterwards.</summary>
  public async Task SendNotificationAsync(string method, string paramsJson, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(method);
    ArgumentNullException.ThrowIfNull(paramsJson);
    ct.ThrowIfCancellationRequested();
    JsonRpc rpc = EnsureRpc();
    using JsonDocument document = JsonDocument.Parse(paramsJson);
    Task pending = rpc.NotifyWithParameterObjectAsync(method, document.RootElement.Clone());
    await FlushScriptedAsync().ConfigureAwait(false);
    await pending.ConfigureAwait(false);
  }

  /// <summary>Stops the connection and fails whatever is still waiting on it.</summary>
  public void Close()
  {
    JsonRpc? rpc;
    lock (_gate)
    {
      if (_closed)
      {
        return;
      }

      _closed = true;
      rpc = _rpc;
      _rpc = null;
    }

    rpc?.Dispose();
  }

  /// <summary>The raw JSON one result element stands for, or <c>null</c> when the server
  ///     answered without a result member.</summary>
  private static string RawText(JsonElement result)
    => result.ValueKind == JsonValueKind.Undefined ? "null" : result.GetRawText();

  /// <summary>Creates the connection once, on the first message that needs one. The
  ///     inbound stream is chosen here because a scripted peer is scripted before the
  ///     first request and never after it.</summary>
  private JsonRpc EnsureRpc()
  {
    lock (_gate)
    {
      ObjectDisposedException.ThrowIf(_closed, this);
      if (_rpc is not null)
      {
        return _rpc;
      }

      // The JsonRpc owns the handler and the formatter, so disposing it disposes both.
#pragma warning disable CA2000 // Ownership transfers to the JsonRpc below.
      SystemTextJsonFormatter formatter = new()
      {
        JsonSerializerOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true },
      };
      Stream inbound = _scriptedMode ? _scriptedInbound.Reader.AsStream() : _input;
      HeaderDelimitedMessageHandler handler = new(_output, inbound, formatter);
      JsonRpc rpc = new LspJsonRpc(handler, _target)
      {
        // Handlers run on the thread pool: a server request must never be marshalled onto
        // whatever context happened to open the connection.
        SynchronizationContext = null,
      };
#pragma warning restore CA2000
      rpc.StartListening();
      _rpc = rpc;
      return rpc;
    }
  }

  /// <summary>Delivers the messages a scripted peer owes the client, stopping after the
  ///     first response so each answer stays paired with the request it belongs to.</summary>
  private async Task FlushScriptedAsync()
  {
    if (!_scriptedMode)
    {
      return;
    }

    while (true)
    {
      string? message;
      lock (_scripted)
      {
        message = _scripted.Count > 0 ? _scripted.Dequeue() : null;
      }

      if (message is null)
      {
        return;
      }

      await WriteScriptedAsync(message).ConfigureAwait(false);
      if (IsResponse(message))
      {
        return;
      }
    }
  }

  private async Task WriteScriptedAsync(string json)
  {
    byte[] body = Encoding.UTF8.GetBytes(json);
    string header = "Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n";
    PipeWriter writer = _scriptedInbound.Writer;
    _ = await writer.WriteAsync(Encoding.ASCII.GetBytes(header)).ConfigureAwait(false);
    _ = await writer.WriteAsync(body).ConfigureAwait(false);
    _ = await writer.FlushAsync().ConfigureAwait(false);
  }

  /// <summary>The connection, with request ids numbered from one. A language server treats
  ///     the id as opaque, so numbering from one costs nothing and keeps a scripted peer's
  ///     answer paired with the request it was written for.</summary>
  private sealed class LspJsonRpc(IJsonRpcMessageHandler handler, object target) : JsonRpc(handler, target)
  {
    private long _next;

    protected override RequestId CreateNewRequestId() => new(Interlocked.Increment(ref _next));
  }

  /// <summary>True when the message answers a request rather than asking one or reporting
  ///     an event: it carries an id and a result or error, and names no method.</summary>
  private static bool IsResponse(string json)
  {
    using JsonDocument document = JsonDocument.Parse(json);
    JsonElement root = document.RootElement;
    return !root.TryGetProperty("method", out JsonElement _)
        && root.TryGetProperty("id", out JsonElement _)
        && (root.TryGetProperty("result", out JsonElement _) || root.TryGetProperty("error", out JsonElement _));
  }
}
