using System.Collections.Concurrent;
using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Composition;

/// <summary>Launches a harness session for a workflow's session node through the session-request
///     seam and answers once the launched session settles.
///     <para>THE LAUNCH IS A REQUEST, THE SETTLEMENT IS AN EVENT. The launch travels to the process
///     that owns the cell and answers with the new session's id; the settle arrives on this
///     container's own event stream, which is where a launched session's facts are republished.
///     Nothing polls: the wait is a completion source the stream fills.</para>
///     <para>THE ONE READ CLOSES THE RACE. A session can settle before this call registers its
///     wait, so the record is read once after registering; a session that is already terminal
///     answers from that read instead of waiting for a fact that has already passed.</para>
///     <para>IT IS THE FALLBACK LAUNCHER. A desktop tab installs its own runner, which waits on
///     the cell it opened; a container with a live turn and no tab uses this one.</para></summary>
public sealed class WorkflowSessionRunner : IWorkflowSessionRunner, IDisposable
{
  private readonly IAgentLaunchCommand _launch;
  private readonly IAgentStore _agents;
  private readonly ConcurrentDictionary<Guid, TaskCompletionSource<AgentSettledEvent>> _waiting = new();
  private readonly IDisposable _lease;
  private bool _disposed;

  /// <summary>Builds the runner over the launch port and the event stream it observes.
  ///     </summary>
  /// <param name="launch">The port a session is started through.</param>
  /// <param name="events">The stream a settlement arrives on.</param>
  /// <param name="agents">The store a settled session's report is read from.</param>
  public WorkflowSessionRunner(IAgentLaunchCommand launch, IAgentEvents events, IAgentStore agents)
  {
    _launch = launch ?? throw new ArgumentNullException(nameof(launch));
    _agents = agents ?? throw new ArgumentNullException(nameof(agents));
    ArgumentNullException.ThrowIfNull(events);
    _lease = events.Subscribe(new SettleWatcher(this));
  }

  /// <inheritdoc />
  public async Task<Result<WorkflowSessionOutcome>> RunAsync(WorkflowSessionRequest request,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(request);
    Result<AgentId> started = await _launch
        .StartAsync(new AgentLaunchRequest(request.Prompt, AgentLaunchPlacement.Background,
            request.Label, request.Choice), ct)
        .ConfigureAwait(false);
    if (!started.IsSuccess)
    {
      return Result.Failure<WorkflowSessionOutcome>(started.Error);
    }

    Result<Settled> settled = await AwaitAsync(started.Value, ct).ConfigureAwait(false);
    if (!settled.IsSuccess)
    {
      return Result.Failure<WorkflowSessionOutcome>(settled.Error);
    }

    WorkflowNodeStatus status = settled.Value.Status == AgentStatus.Completed
        ? WorkflowNodeStatus.Succeeded
        : WorkflowNodeStatus.Failed;
    return Result.Success(WorkflowSessionOutcome.Of(started.Value.ToString(), status,
        settled.Value.Report ?? Describe(settled.Value.Status)));
  }

  /// <summary>Waits for one session to settle, answering from the record when it already has.
  ///     </summary>
  /// <param name="id">The session to wait for.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<Settled>> AwaitAsync(AgentId id, CancellationToken ct)
  {
    TaskCompletionSource<AgentSettledEvent> waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
    _waiting[id.Value] = waiter;
    try
    {
      Result<AgentRecord> current = await _agents.GetAsync(id, ct).ConfigureAwait(false);
      if (current.IsSuccess && IsTerminal(current.Value.Status))
      {
        return Result.Success(new Settled(current.Value.Status, current.Value.FinalReport));
      }

      AgentSettledEvent fact = await waiter.Task.WaitAsync(ct).ConfigureAwait(false);
      Result<AgentRecord> record = await _agents.GetAsync(id, ct).ConfigureAwait(false);
      return Result.Success(new Settled(fact.TerminalStatus,
          record.IsSuccess ? record.Value.FinalReport : null));
    }
    catch (OperationCanceledException)
    {
      return Result.Failure<Settled>(new DomainError("SessionNodeCancelled",
          $"the session node's session '{id}' did not settle before the run was cancelled."));
    }
    finally
    {
      _ = _waiting.TryRemove(id.Value, out _);
    }
  }

  /// <summary>True when a session can no longer change.</summary>
  /// <param name="status">The status to check.</param>
  private static bool IsTerminal(AgentStatus status) =>
      status is AgentStatus.Completed or AgentStatus.Failed or AgentStatus.Interrupted;

  /// <summary>What a session that reported nothing says for itself.</summary>
  /// <param name="status">How it settled.</param>
  private static string Describe(AgentStatus status) =>
      "the session settled as " + status + " and reported nothing.";

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _lease.Dispose();
  }

  /// <summary>One settled session: how it ended and what it said.</summary>
  private sealed record Settled(AgentStatus Status, string? Report);

  /// <summary>Completes the wait of whichever session settled.</summary>
  private sealed class SettleWatcher(WorkflowSessionRunner owner) : IAgentEventSubscriber
  {
    public void OnEvent(AgentEvent evt)
    {
      if (evt is AgentSettledEvent settled
          && owner._waiting.TryRemove(settled.Id.Value, out TaskCompletionSource<AgentSettledEvent>? waiter))
      {
        _ = waiter.TrySetResult(settled);
      }
    }
  }
}
