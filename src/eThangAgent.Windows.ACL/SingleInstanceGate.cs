using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace eThangAgent.Windows.ACL;

/// <summary>The text a signalling process sent to the process that owns the name.</summary>
/// <param name="payload">The payload the signaller passed.</param>
public sealed class SignalledEventArgs(string payload) : EventArgs
{
  /// <summary>The payload the signaller passed.</summary>
  public string Payload { get; } = payload;
}

/// <summary>Ownership of one name across processes, with a one-way message channel to the
///     owner.
///     <para>A MUTEX ALONE IS NOT ENOUGH: it answers 'is this name taken' but carries no
///     payload, so a second launch could not tell the first which window to raise. A PIPE
///     ALONE IS NOT ENOUGH: two processes racing to create one can both succeed in turn, so
///     'the pipe existed' is not ownership. The mutex decides who owns the name and the pipe
///     carries what the owner needs to hear.</para>
///     <para>Ownership survives a crash: a mutex abandoned by a dead process is acquired by
///     the next caller rather than blocking it forever, which is the behavior a launcher
///     needs after a hard kill.</para></summary>
public sealed class SingleInstanceGate : IDisposable
{
  /// <summary>The names this process currently owns.
  ///     <para>THE MUTEX CANNOT ANSWER THIS BY ITSELF: a mutex is reentrant for the thread
  ///     that already holds it, so a second acquisition on the same thread succeeds and one
  ///     process would believe it owns a name twice. The set answers within the process; the
  ///     mutex answers across processes.</para></summary>
  private static readonly HashSet<string> Owned = [];

  private static readonly Lock OwnedLock = new();

  private readonly Mutex _mutex;
  private readonly string _name;
  private readonly string _pipeName;
  private readonly CancellationTokenSource _cts = new();
  private readonly Task _server;
  private int _disposed;

  /// <summary>Raised with the payload a signalling process sent. Delivered on a background
  ///     thread; a UI consumer marshals it to its own thread.</summary>
  public event EventHandler<SignalledEventArgs>? Signalled;

  private SingleInstanceGate(Mutex mutex, string name, string pipeName)
  {
    _mutex = mutex;
    _name = name;
    _pipeName = pipeName;
    // THE PIPE IS LISTENING BEFORE OWNERSHIP IS HANDED OUT. A signaller may arrive the
    // instant the gate exists, and TrySignal's short window assumes an owner that is
    // running is listening. Creating the instance on a worker thread leaves a window where
    // the owner holds the name and has no pipe, so the signal is lost and the launch it
    // came from starts a second window on the same workspace - the one thing this gate
    // exists to prevent. Creating it HERE puts the kernel object in place before TryAcquire
    // returns, whatever the thread pool is doing.
    // OWNERSHIP TRANSFERS TO THE SERVER LOOP, which disposes it in its own `await using`.
#pragma warning disable CA2000 // Ownership is transferred to ServeAsync, which disposes it.
    NamedPipeServerStream? ready = Listen();
#pragma warning restore CA2000
    _server = Task.Run(() => ServeAsync(ready, _cts.Token), _cts.Token);
  }

  /// <summary>The first listening instance, or null when the pipe cannot be created - the
  ///     loop then creates its own, exactly as it did before readiness was guaranteed.
  ///     <para>A PIPE THAT CANNOT BE CREATED IS NOT A FAILED ACQUISITION: the name is owned
  ///     either way, and a signal that finds no pipe reports itself as no owner, which is the
  ///     answer the caller already handles. The name can also exist already, created by a
  ///     process this one may not open, which is the same answer for the same reason.</para>
  ///     </summary>
  private NamedPipeServerStream? Listen()
  {
    try
    {
      return CreateServer();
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

  /// <summary>One listening instance of this gate's pipe.</summary>
  private NamedPipeServerStream CreateServer() =>
      new(_pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

  /// <summary>The pipe name a signaller connects to for <paramref name="name"/>.</summary>
  /// <param name="name">The instance name.</param>
  public static string PipeNameFor(string name) => name + ".signal";

  /// <summary>Takes ownership of <paramref name="name"/>, or returns null when another
  ///     process already owns it.</summary>
  /// <param name="name">The instance name; two callers using one name contend.</param>
  public static SingleInstanceGate? TryAcquire(string name)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(name);
    lock (OwnedLock)
    {
      if (!Owned.Add(name))
      {
        return null;
      }
    }

#pragma warning disable CA2000 // Ownership passes to the gate below; a null result created nothing.
    Mutex? mutex = OpenMutex(name);
#pragma warning restore CA2000
    if (mutex is null)
    {
      lock (OwnedLock)
      {
        _ = Owned.Remove(name);
      }

      return null;
    }

    bool owned;
    try
    {
      owned = mutex.WaitOne(0);
    }
    catch (AbandonedMutexException)
    {
      // The previous owner died without releasing: the name is free and now ours.
      owned = true;
    }

    if (!owned)
    {
      mutex.Dispose();
      lock (OwnedLock)
      {
        _ = Owned.Remove(name);
      }

      return null;
    }

    return new SingleInstanceGate(mutex, name, PipeNameFor(name));
  }

  /// <summary>A mutex on <paramref name="name"/>, or null when the name exists and this
  ///     process may not open it. The caller owns what is returned.</summary>
  /// <param name="name">The instance name.</param>
  private static Mutex? OpenMutex(string name)
  {
    try
    {
      return new Mutex(initiallyOwned: false, name);
    }
    // THE NAME EXISTS AND THIS PROCESS MAY NOT OPEN IT: the owner runs with a security
    // context this one cannot reach, so the name is owned by a process this one cannot
    // contend with and cannot take over.
    catch (UnauthorizedAccessException)
    {
      return null;
    }
  }

  /// <summary>Sends <paramref name="payload"/> to whichever process owns
  ///     <paramref name="name"/>. Returns false when no process answers, which is the
  ///     ordinary case when nothing holds the name.</summary>
  /// <param name="name">The instance name.</param>
  /// <param name="payload">The text the owner receives.</param>
  /// <param name="timeout">How long to wait for the owner to accept the connection.</param>
  public static bool TrySignal(string name, string payload, TimeSpan timeout)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(name);
    ArgumentNullException.ThrowIfNull(payload);
    // The owner recreates its pipe between connections, so a signaller can arrive in the
    // gap. A short retry window covers that without making a genuinely absent owner wait.
    DateTime deadline = DateTime.UtcNow + timeout;
    while (DateTime.UtcNow < deadline)
    {
      try
      {
        using NamedPipeClientStream client = new(".", PipeNameFor(name),
            PipeDirection.Out, PipeOptions.None);
        client.Connect((int)Math.Max(1, (deadline - DateTime.UtcNow).TotalMilliseconds));
        byte[] bytes = Encoding.UTF8.GetBytes(payload + "\n");
        client.Write(bytes, 0, bytes.Length);
        client.Flush();
        return true;
      }
      // A CONNECT TIMEOUT MEANS THE OWNER IS THERE AND BUSY, so the wait continues inside the
      // window: on Windows a name nobody owns fails at once with "file not found", never with a
      // timeout, so a timeout is evidence of an owner that has not reached its accept yet - the
      // opposite of what an absent owner looks like. Returning false here reported a live owner
      // as absent, which is the one answer that lets a second window open on the same workspace.
      catch (TimeoutException)
      {
        // Keep waiting: the owner is present and has not reached its accept yet.
      }
      catch (IOException)
      {
        // The owner is between connections; try again inside the window.
      }
      // THE PIPE EXISTS AND THIS PROCESS MAY NOT WRITE TO IT: the owner runs with a security
      // context this one cannot reach, so no signal can be delivered inside the window and
      // no retry can change that.
      catch (UnauthorizedAccessException)
      {
        return false;
      }
    }

    return false;
  }

  /// <summary>The name a workspace's instance takes: derived only from the normalized root,
  ///     so two processes opening one directory contend and two directories never do.
  /// </summary>
  /// <param name="normalizedRoot">The workspace's normalized directory path.</param>
  public static string NameFor(string normalizedRoot)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(normalizedRoot);
    byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(
        normalizedRoot.ToUpperInvariant()));
    return "eThangAgent.ws." + Convert.ToHexString(hash)[..16];
  }

  private async Task ServeAsync(NamedPipeServerStream? ready, CancellationToken ct)
  {
    NamedPipeServerStream? listening = ready;
    while (!ct.IsCancellationRequested)
    {
      NamedPipeServerStream? server = listening;
      listening = null;
      try
      {
        // Named decision (CA2007): the server's lifetime is the loop's, and its disposal
        // must not be deferred to a continuation.
#pragma warning disable CA2007
        server ??= CreateServer();
        await using (server)
        {
          await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
          using StreamReader reader = new(server, Encoding.UTF8);
          string? payload = await reader.ReadLineAsync(ct).ConfigureAwait(false);
          if (!string.IsNullOrEmpty(payload))
          {
            Signalled?.Invoke(this, new SignalledEventArgs(payload));
          }
        }
#pragma warning restore CA2007
      }
      catch (OperationCanceledException)
      {
        return;
      }
      catch (IOException)
      {
        // A connection that broke mid-read is not fatal: the next launch may still signal.
      }
      // THE PIPE CANNOT BE CREATED AT ALL: the name exists and this process may not open it,
      // so there is nothing to listen on and no later attempt can change that.
      catch (UnauthorizedAccessException)
      {
        return;
      }
    }
  }

  public void Dispose()
  {
    if (Interlocked.Exchange(ref _disposed, 1) != 0)
    {
      return;
    }

    lock (OwnedLock)
    {
      _ = Owned.Remove(_name);
    }

    _cts.Cancel();
    _cts.Dispose();
    try
    {
      _mutex.ReleaseMutex();
    }
    catch (ApplicationException)
    {
      // Not owned on this thread: the release is best effort, and the process exit
      // releases it anyway.
    }

    _mutex.Dispose();
    // The server task observes the cancelled token; awaiting it here would block a
    // teardown that must not wait on a pipe.
    _ = _server.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
  }
}
