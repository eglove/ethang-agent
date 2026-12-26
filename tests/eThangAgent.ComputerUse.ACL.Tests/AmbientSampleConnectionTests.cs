using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>The ambient watcher samples a window on its own broker connection: a slow
///     capture must never queue ahead of a model-issued action on the shared connection,
///     and a lost sample connection must not cost the session its broker.</summary>
[Trait("Category", "Process")]
public class AmbientSampleConnectionTests
{
  private static readonly TimeSpan CaptureDelay = TimeSpan.FromMilliseconds(900);

  private static Process SpawnDummy(string exePath, string pipeName, string token)
  {
    _ = exePath;
    _ = pipeName;
    _ = token;
    return Process.Start(new ProcessStartInfo("where.exe", "where.exe")
    {
      UseShellExecute = false,
      CreateNoWindow = true,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
    })!;
  }

  private static JsonElement SampleParameters() => JsonSerializer.SerializeToElement(new
  {
    app_ref = new { pid = 1 },
    include_screenshot = false,
    snapshot_mode = "force_full",
    raster_sample = false,
    sample = true,
  });

  [Fact]
  public async Task PrimaryRequest_IsNotDelayed_ByASlowSampleCapture()
  {
    CancellationToken ct = TestContext.Current.CancellationToken;
    string pipeName = "ethang-sample-" + Guid.NewGuid().ToString("N");
    SequentialPipeBroker server = new(pipeName) { CaptureDelay = CaptureDelay };
    await using (server.ConfigureAwait(true))
    {
      BrokerSupervisor supervisor = new("unused-host.exe", pipeName, "sample-ws", SpawnDummy);
      try
      {
        BrokerReply warm = await supervisor.RequestEnvelopeAsync("list_windows", null, ct).ConfigureAwait(true);
        Assert.Null(warm.Error);

        // The watcher's sample is in flight and the broker is holding it.
        Task<BrokerReply> sample = supervisor.RequestSampleEnvelopeAsync("capture_app", SampleParameters(), ct);
        await WaitForAsync(() => server.CapturesStarted >= 1, ct).ConfigureAwait(true);

        Stopwatch clock = Stopwatch.StartNew();
        BrokerReply primary = await supervisor.RequestEnvelopeAsync("list_windows", null, ct).ConfigureAwait(true);
        clock.Stop();
        Assert.Null(primary.Error);
        Assert.True(clock.ElapsedMilliseconds < 300,
            string.Create(CultureInfo.InvariantCulture, $"a primary request waited {clock.ElapsedMilliseconds} ms behind the sample capture"));

        BrokerReply sampled = await sample.ConfigureAwait(true);
        Assert.Null(sampled.Error);
        Assert.Equal(2, server.ConnectionCount);
      }
      finally
      {
        await supervisor.DisposeAsync().ConfigureAwait(true);
      }
    }
  }

  [Fact]
  public async Task SampleConnectionLost_Reconnects_AndThePrimaryConnectionSurvives()
  {
    CancellationToken ct = TestContext.Current.CancellationToken;
    string pipeName = "ethang-sample-drop-" + Guid.NewGuid().ToString("N");
    SequentialPipeBroker server = new(pipeName)
    {
      CaptureDelay = TimeSpan.FromMilliseconds(10),
      CloseAfterFirstCapture = true,
    };
    await using (server.ConfigureAwait(true))
    {
      BrokerSupervisor supervisor = new("unused-host.exe", pipeName, "sample-drop-ws", SpawnDummy);
      try
      {
        BrokerReply warm = await supervisor.RequestEnvelopeAsync("list_windows", null, ct).ConfigureAwait(true);
        Assert.Null(warm.Error);
        int generation = supervisor.ConnectionGeneration;

        BrokerReply first = await supervisor.RequestSampleEnvelopeAsync("capture_app", SampleParameters(), ct).ConfigureAwait(true);
        Assert.Null(first.Error);

        // The broker closed the sample connection after answering: the next sample reconnects.
        BrokerReply second = await supervisor.RequestSampleEnvelopeAsync("capture_app", SampleParameters(), ct).ConfigureAwait(true);
        Assert.Null(second.Error);

        BrokerReply primary = await supervisor.RequestEnvelopeAsync("list_windows", null, ct).ConfigureAwait(true);
        Assert.Null(primary.Error);
        Assert.Equal(generation, supervisor.ConnectionGeneration);
        Assert.Equal(3, server.ConnectionCount);
      }
      finally
      {
        await supervisor.DisposeAsync().ConfigureAwait(true);
      }
    }
  }

  private static async Task WaitForAsync(Func<bool> condition, CancellationToken ct)
  {
    Stopwatch clock = Stopwatch.StartNew();
    while (!condition())
    {
      Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "the broker never saw the sample capture");
      await Task.Delay(10, ct).ConfigureAwait(true);
    }
  }
}

/// <summary>An in-process broker that serves each connection SEQUENTIALLY, exactly as the
///     real serve loop does: one frame answered before the next is read. A capture_app
///     frame is held for the configured delay, so a request that shares its connection
///     queues behind it.</summary>
internal sealed class SequentialPipeBroker : IAsyncDisposable
{
  private readonly string _pipeName;
  private readonly CancellationTokenSource _cts = new();
  private readonly Lock _gate = new();
  private readonly List<Task> _connections = [];
  private readonly Task _acceptLoop;
  private int _connectionCount;
  private int _capturesStarted;

  public SequentialPipeBroker(string pipeName)
  {
    _pipeName = pipeName;
    _acceptLoop = Task.Run(AcceptLoopAsync, _cts.Token);
  }

  public TimeSpan CaptureDelay { get; init; } = TimeSpan.FromMilliseconds(900);

  public bool CloseAfterFirstCapture { get; init; }

  public int ConnectionCount => Volatile.Read(ref _connectionCount);

  public int CapturesStarted => Volatile.Read(ref _capturesStarted);

  private async Task AcceptLoopAsync()
  {
    while (!_cts.IsCancellationRequested)
    {
      NamedPipeServerStream? server = await AcceptOneAsync().ConfigureAwait(false);
      if (server is null)
      {
        return;
      }

      _ = Interlocked.Increment(ref _connectionCount);
      Task connection = Task.Run(() => ServeAsync(server), _cts.Token);
      lock (_gate)
      {
        _connections.Add(connection);
      }
    }
  }

  /// <summary>Waits for one client on a fresh pipe instance, or null when the broker is
  ///     being disposed.</summary>
  private async Task<NamedPipeServerStream?> AcceptOneAsync()
  {
    NamedPipeServerStream server = new(_pipeName, PipeDirection.InOut,
        NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    try
    {
      await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
      return server;
    }
    catch (OperationCanceledException)
    {
      await server.DisposeAsync().ConfigureAwait(false);
      return null;
    }
    catch (IOException)
    {
      await server.DisposeAsync().ConfigureAwait(false);
      return null;
    }
  }

  private async Task ServeAsync(NamedPipeServerStream server)
  {
    try
    {
      string auth = await ReadLineAsync(server).ConfigureAwait(false);
      await WriteLineAsync(server, Reply(IdOf(auth), new { ok = true })).ConfigureAwait(false);
      string hello = await ReadLineAsync(server).ConfigureAwait(false);
      await WriteLineAsync(server, Reply(IdOf(hello), new { protocol = 2, platform = "windows" })).ConfigureAwait(false);

      while (!_cts.IsCancellationRequested)
      {
        string line = await ReadLineAsync(server).ConfigureAwait(false);
        using JsonDocument doc = JsonDocument.Parse(line);
        int id = doc.RootElement.GetProperty("id").GetInt32();
        string method = doc.RootElement.GetProperty("method").GetString() ?? "";
        if (method == "capture_app")
        {
          _ = Interlocked.Increment(ref _capturesStarted);
          await Task.Delay(CaptureDelay, _cts.Token).ConfigureAwait(false);
        }

        await WriteLineAsync(server, Reply(id, new { snapshot_mode = "full", elements = Array.Empty<object>() })).ConfigureAwait(false);
        if (CloseAfterFirstCapture && method == "capture_app")
        {
          server.Disconnect();
          return;
        }
      }
    }
    catch (OperationCanceledException)
    {
      // disposed
    }
    catch (IOException)
    {
      // client hung up
    }
    catch (ObjectDisposedException)
    {
      // disposed mid-serve
    }
    finally
    {
      await server.DisposeAsync().ConfigureAwait(false);
    }
  }

  private static string Reply(int id, object result) => JsonSerializer.Serialize(new { id, result });

  private static int IdOf(string frame)
  {
    using JsonDocument doc = JsonDocument.Parse(frame);
    return doc.RootElement.GetProperty("id").GetInt32();
  }

  private async Task<string> ReadLineAsync(NamedPipeServerStream server)
  {
    List<byte> lineBytes = [];
    byte[] one = new byte[1];
    while (true)
    {
      int read = await server.ReadAsync(one, _cts.Token).ConfigureAwait(false);
      if (read == 0)
      {
        throw new IOException("client hung up");
      }

      if (one[0] == (byte)'\n')
      {
        return Encoding.UTF8.GetString([.. lineBytes]);
      }

      lineBytes.Add(one[0]);
    }
  }

  private async Task WriteLineAsync(NamedPipeServerStream server, string text)
  {
    byte[] bytes = Encoding.UTF8.GetBytes(text + "\n");
    await server.WriteAsync(bytes, _cts.Token).ConfigureAwait(false);
    await server.FlushAsync(_cts.Token).ConfigureAwait(false);
  }

  public async ValueTask DisposeAsync()
  {
    await _cts.CancelAsync().ConfigureAwait(false);
    Task[] pending;
    lock (_gate)
    {
      pending = [.. _connections];
    }

    try
    {
      await _acceptLoop.ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
      // disposed
    }

    foreach (Task connection in pending)
    {
      try
      {
        await connection.ConfigureAwait(false);
      }
      catch (OperationCanceledException)
      {
        // disposed
      }
    }

    _cts.Dispose();
  }
}
