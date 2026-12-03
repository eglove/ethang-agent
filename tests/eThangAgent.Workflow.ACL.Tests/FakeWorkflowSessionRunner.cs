using System.Collections.Concurrent;
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Workflow.ACL.Tests;

/// <summary>A session runner that answers from a script rather than launching anything.
///     <para>IT RECORDS EVERY REQUEST AND THE PEAK NUMBER IN FLIGHT, because the observed-
///     concurrency case is about what the gate did to real overlapping calls and not about what a
///     counter was told.</para>
///     <para>A SESSION HOLDS UNTIL THE TEST RELEASES IT when the test asks for that: the fan-out
///     case needs four launches to be genuinely concurrent, and a runner that answered instantly
///     would never overlap.</para></summary>
internal sealed class FakeWorkflowSessionRunner : IWorkflowSessionRunner
{
  private readonly ConcurrentQueue<WorkflowSessionRequest> _requests = new();
  private int _inFlight;
  private int _peak;
  private int _issued;

  /// <summary>What a settled session reports.</summary>
  public string Report { get; init; } = "done";

  /// <summary>How a settled session reports its status.</summary>
  public WorkflowNodeStatus Status { get; init; } = WorkflowNodeStatus.Succeeded;

  /// <summary>A failure to launch, or null when the launch succeeds.</summary>
  public DomainError? LaunchError { get; init; }

  /// <summary>Held open by the test: a launch waits for this before it settles.</summary>
  public TaskCompletionSource? Hold { get; init; }

  /// <summary>How long a session stays in flight, so overlapping launches are observable.
  ///     </summary>
  public TimeSpan Dwell { get; init; }

  /// <summary>Every request the provider made, in arrival order.</summary>
  public IReadOnlyList<WorkflowSessionRequest> Requests => [.. _requests];

  /// <summary>The most sessions this runner ever had in flight at once.</summary>
  public int PeakInFlight => Volatile.Read(ref _peak);

  public async Task<Result<WorkflowSessionOutcome>> RunAsync(WorkflowSessionRequest request,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(request);
    _requests.Enqueue(request);
    int now = Interlocked.Increment(ref _inFlight);
    int peak;
    while (now > (peak = Volatile.Read(ref _peak)))
    {
      _ = Interlocked.CompareExchange(ref _peak, now, peak);
    }

    try
    {
      if (Hold is not null)
      {
        await Hold.Task.WaitAsync(ct).ConfigureAwait(false);
      }

      if (Dwell > TimeSpan.Zero)
      {
        await Task.Delay(Dwell, ct).ConfigureAwait(false);
      }

      if (LaunchError is not null)
      {
        return Result.Failure<WorkflowSessionOutcome>(LaunchError);
      }

      int id = Interlocked.Increment(ref _issued);
      return Result.Success(WorkflowSessionOutcome.Of("session-" + id.ToString(System.Globalization.CultureInfo.InvariantCulture), Status, Report));
    }
    finally
    {
      _ = Interlocked.Decrement(ref _inFlight);
    }
  }
}
