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
  private MessageWriteSignal? _outgoingSignal;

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
      Task? written = _outgoingSignal?.ArmNextMessage();
      Task<JsonElement> pending = rpc.InvokeWithParameterObjectAsync<JsonElement>(method, parameters, deadline.Token);
      if (written is not null)
      {
        await written.WaitAsync(deadline.Token).ConfigureAwait(false);
      }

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
    Task? written = _outgoingSignal?.ArmNextMessage();
    Task pending = rpc.NotifyWithParameterObjectAsync(method, document.RootElement.Clone());
    if (written is not null)
    {
      await written.WaitAsync(ct).ConfigureAwait(false);
    }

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
      Stream outgoing = _output;
      if (_scriptedMode)
      {
        _outgoingSignal = new MessageWriteSignal(_output);
        outgoing = _outgoingSignal;
      }

      HeaderDelimitedMessageHandler handler = new(outgoing, inbound, formatter);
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

  /// <summary>A pass-through over the outgoing stream in scripted mode: it recognises a
  ///     complete Content-Length framed message and completes the armed task, so the scripted
  ///     peer answers only after the client's message has actually been written.</summary>
  private sealed class MessageWriteSignal(Stream inner) : Stream
  {
    private readonly Stream _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly Lock _gate = new();
    private readonly StringBuilder _header = new();
    private TaskCompletionSource? _armed;
    private int _remaining = -1;

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => _inner.CanSeek;
    public override bool CanWrite => _inner.CanWrite;
    public override long Length => _inner.Length;

    public override long Position
    {
      get => _inner.Position;
      set => _inner.Position = value;
    }

    /// <summary>Arms a task that completes when the next complete message reaches the inner
    ///     stream. Arm before starting the send so the write cannot slip past the wait.</summary>
    public Task ArmNextMessage()
    {
      lock (_gate)
      {
        _armed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return _armed.Task;
      }
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
      _inner.Write(buffer, offset, count);
      Observe(buffer.AsSpan(offset, count));
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
      _inner.Write(buffer);
      Observe(buffer);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
      await _inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
      Observe(buffer.Span);
    }

    public override void Flush() => _inner.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);
    public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    public override void SetLength(long value) => _inner.SetLength(value);

    protected override void Dispose(bool disposing)
    {
      if (disposing)
      {
        _inner.Dispose();
      }

      base.Dispose(disposing);
    }

    private void Observe(ReadOnlySpan<byte> buffer)
    {
      lock (_gate)
      {
        int index = 0;
        while (index < buffer.Length)
        {
          if (_remaining >= 0)
          {
            int take = Math.Min(_remaining, buffer.Length - index);
            _remaining -= take;
            index += take;
            if (_remaining == 0)
            {
              Complete();
            }

            continue;
          }

          _ = _header.Append((char)buffer[index]);
          index++;
          if (_header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
          {
            _remaining = ContentLength(_header.ToString());
            _header.Clear();
            if (_remaining <= 0)
            {
              _remaining = -1;
              Complete();
            }
          }
        }
      }
    }

    private void Complete()
    {
      _remaining = -1;
      TaskCompletionSource? armed = _armed;
      _armed = null;
      _ = armed?.TrySetResult();
    }

    private static int ContentLength(string header)
    {
      foreach (string line in header.Split("\r\n"))
      {
        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(line["Content-Length:".Length..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int length))
        {
          return length;
        }
      }

      return 0;
    }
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
