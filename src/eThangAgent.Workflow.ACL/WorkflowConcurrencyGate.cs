using eThangAgent.WorkflowDomain;

namespace eThangAgent.Workflow.ACL;

/// <summary>How many session nodes of one run may be in flight at once, sized from the workflow's
///     declared limit.
///     <para>THE GATE IS THE LIMIT. A workflow that declares two runs two sessions at a time and
///     never three, because a caller acquires before it launches and releases when the session
///     settles; nothing else counts in-flight work.</para>
///     <para>ONE GATE PER RUN. The limit belongs to the run's definition, so two runs of the same
///     workflow each get their own gate and neither waits on the other.</para>
///     <para>A RELEASED SLOT IS HANDED OVER, NOT ANNOUNCED. Waiters are served in arrival order
///     through a semaphore, so a fan-out of four with a limit of two has two waiting rather than
///     four racing for each free slot.</para></summary>
public sealed class WorkflowConcurrencyGate : IDisposable
{
  private readonly SemaphoreSlim _slots;
  private readonly Counters _counters = new();
  private bool _disposed;

  /// <summary>Builds a gate allowing <paramref name="maxConcurrency"/> sessions at once.</summary>
  /// <param name="maxConcurrency">The limit; at least 1.</param>
  public WorkflowConcurrencyGate(int maxConcurrency)
  {
    MaxConcurrency = WorkflowSessionRequest.RequireConcurrency(maxConcurrency);
    _slots = new SemaphoreSlim(MaxConcurrency, MaxConcurrency);
  }

  /// <summary>The limit this gate enforces.</summary>
  public int MaxConcurrency { get; }

  /// <summary>How many sessions hold a slot right now.</summary>
  public int InFlight => Volatile.Read(ref _counters._inFlight);

  /// <summary>The most sessions that have held a slot at the same time.</summary>
  public int Peak => Volatile.Read(ref _counters._peak);

  /// <summary>Waits for a free slot and takes it.
  ///     <para>THE WAIT IS THE LIMIT. A caller that cannot get a slot yet is queued rather than
  ///     refused, because a fan-out wider than the limit is a workflow that runs its sessions in
  ///     batches, not a workflow that is wrong.</para></summary>
  /// <param name="ct">Cancellation; cancelling the run abandons the wait.</param>
  public async ValueTask<IDisposable> AcquireAsync(CancellationToken ct = default)
  {
    await _slots.WaitAsync(ct).ConfigureAwait(false);
    int now = Interlocked.Increment(ref _counters._inFlight);
    int peak;
    while (now > (peak = Volatile.Read(ref _counters._peak)))
    {
      _ = Interlocked.CompareExchange(ref _counters._peak, now, peak);
    }

    return new Slot(Release);
  }

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _slots.Dispose();
  }

  private void Release()
  {
    _ = Interlocked.Decrement(ref _counters._inFlight);
    if (!_disposed)
    {
      _ = _slots.Release();
    }
  }

  /// <summary>The two counters the gate reports. Mutable by design: they are the state a
  ///     concurrent acquire and release both change.</summary>
  private sealed class Counters
  {
    public int _inFlight;
    public int _peak;
  }

  /// <summary>One taken slot, returned exactly once however the caller leaves.</summary>
  private sealed class Slot(Action release) : IDisposable
  {
    private Action? _release = release;

    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
  }
}
