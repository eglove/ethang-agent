namespace eThangAgent.Workflow.ACL;

/// <summary>One run's cooperative pause state: whether a pause has been asked for, and the gate a
///     script's next call boundary waits on.
///     <para>PAUSE IS COOPERATIVE AND LANDS BETWEEN CALLS, NEVER MID-CALL. A cancelled token would
///     abort the call in flight - a session half-launched, a shell half-run - which is a cancel,
///     not a pause. This gate is consulted before each call begins, so a pause stops the script at
///     a boundary its journal already describes exactly.</para>
///     <para>THE GATE IS RELEASED, NOT CANCELLED. A resumed run re-executes the script from the
///     top; the gate must therefore be open again by the time the second execution reaches its
///     first call, or the resume would pause on its own first step.</para></summary>
public sealed class WorkflowRunScope : IDisposable
{
  private readonly CancellationTokenSource _cancelled = new();
  private int _pauseRequested;
  private bool _disposed;

  /// <summary>The run's cancellation token: cancelling a run cancels its in-flight sessions and
  ///     its script's synchronous surfaces.</summary>
  public CancellationToken Token => _cancelled.Token;

  /// <summary>True when a pause has been asked for and not yet released.</summary>
  public bool IsPauseRequested => Volatile.Read(ref _pauseRequested) == 1;

  /// <summary>Asks the run to stop at its next call boundary, leaving it resumable.</summary>
  public void RequestPause() => _ = Interlocked.Exchange(ref _pauseRequested, 1);

  /// <summary>Releases a requested pause, so a resumed execution may run its calls again.
  ///     </summary>
  public void ReleasePause() => _ = Interlocked.Exchange(ref _pauseRequested, 0);

  /// <summary>Stops the run: its in-flight sessions and its script's synchronous surfaces end.
  ///     </summary>
  public void Cancel() => _cancelled.Cancel();

  /// <summary>Ends the call boundary a pause is checked at, or returns when the run may continue.
  ///     <para>IT THROWS RATHER THAN BLOCKING. A blocked call boundary would hold a pool thread
  ///     and could never be resumed into the same script frame; unwinding leaves the journal as
  ///     the last settled call left it, which is exactly where a replay picks up.</para>
  ///     </summary>
  public void ThrowIfPaused()
  {
    if (IsPauseRequested)
    {
      throw new WorkflowPausedException();
    }
  }

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _cancelled.Dispose();
  }
}
