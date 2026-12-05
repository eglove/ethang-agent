using System.Collections.Concurrent;
using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>Observes a launched session's settlement and answers how its node settled.
///     <para>THE TURN IS THE SETTLEMENT. A node's session is a ROOT session: its row stays Running
///     between turns by design, and no <see cref="AgentSettledEvent"/> is ever published for it -
///     that fact belongs to child runs. So the question 'is this node's work over' is answered by
///     the turn the node launched, which the cell reports when it ends.</para>
///     <para>THE ROW IS STILL THE REPORT'S SOURCE. A settled turn writes the terminal row, so the
///     report is read from the record once the turn is over - the turn fact carries no content.
///     </para>
///     <para>A SESSION THIS TAB DOES NOT SHOW FALLS BACK TO THE STREAM. An agent running in its
///     own host settles through <see cref="AgentSettledEvent"/>, and a cell that has not been
///     appended yet is resolved by the same lookup once it is.</para>
///     <para>ONE WATCHER PER TAB, over that tab's stream. A session launched in another tab settles
///     on that tab's stream, and the node that launched it is that tab's run.</para></summary>
internal sealed class AgentSettlementWatcher : ISessionSettlementObserver, IAgentEventSubscriber,
    IDisposable
{
  private readonly IAgentStore _agents;
  private readonly Func<AgentId, AgentSessionViewModel?> _viewModelFor;
  private readonly ConcurrentDictionary<Guid, TaskCompletionSource<AgentSettledEvent>> _waiting = new();
  private readonly IDisposable _lease;

  /// <summary>Subscribes the watcher to the session's event stream.</summary>
  /// <param name="events">The stream a host agent's settlement arrives on.</param>
  /// <param name="agents">The store a settled session's report is read from.</param>
  /// <param name="viewModelFor">Resolves the cell rendering one session, whose launching turn is
  ///     what a container session's settlement IS. Null answers for a session this tab does not
  ///     show, which falls back to the stream.</param>
  internal AgentSettlementWatcher(IAgentEvents events, IAgentStore agents,
      Func<AgentId, AgentSessionViewModel?> viewModelFor)
  {
    ArgumentNullException.ThrowIfNull(events);
    _agents = agents ?? throw new ArgumentNullException(nameof(agents));
    _viewModelFor = viewModelFor ?? throw new ArgumentNullException(nameof(viewModelFor));
    _lease = events.Subscribe(this);
  }

  public void OnEvent(AgentEvent evt)
  {
    if (evt is AgentSettledEvent settled
        && _waiting.TryRemove(settled.Id.Value, out TaskCompletionSource<AgentSettledEvent>? waiter))
    {
      _ = waiter.TrySetResult(settled);
    }
  }

  /// <inheritdoc />
  public async Task<Result<WorkflowSessionOutcome>> AwaitAsync(AgentId sessionId,
      CancellationToken ct = default)
  {
    try
    {
      // A CONTAINER SESSION SETTLES ON ITS TURN. The source is armed at construction, so a turn
      // that already ended answers here rather than leaving this wait for a fact that has passed.
      if (_viewModelFor(sessionId) is { } cell)
      {
        TurnOutcome turn = await cell.LaunchedTurnOutcome.WaitAsync(ct).ConfigureAwait(true);
        Result<AgentRecord> record = await _agents.GetAsync(sessionId, ct).ConfigureAwait(true);
        string? report = record.IsSuccess ? record.Value.FinalReport : null;
        return Result.Success(WorkflowSessionOutcome.Of(sessionId.ToString(),
            turn.Succeeded ? WorkflowNodeStatus.Succeeded : WorkflowNodeStatus.Failed,
            report ?? turn.Text));
      }

      return await AwaitSettledEventAsync(sessionId, ct).ConfigureAwait(true);
    }
    catch (OperationCanceledException)
    {
      return Result.Failure<WorkflowSessionOutcome>(new DomainError("SessionNodeCancelled",
          $"the session node's session '{sessionId}' did not settle before the run was cancelled."));
    }
  }

  /// <summary>Waits on the stream for a session this tab does not render: a host agent, whose
  ///     settlement is the fact its own host publishes.</summary>
  /// <param name="sessionId">The session to wait for.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<WorkflowSessionOutcome>> AwaitSettledEventAsync(AgentId sessionId,
      CancellationToken ct)
  {
    TaskCompletionSource<AgentSettledEvent> waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
    _waiting[sessionId.Value] = waiter;
    try
    {
      Result<AgentRecord> current = await _agents.GetAsync(sessionId, ct).ConfigureAwait(true);
      if (current.IsSuccess && IsTerminal(current.Value.Status))
      {
        return Outcome(sessionId, current.Value.Status, current.Value.FinalReport);
      }

      AgentSettledEvent fact = await waiter.Task.WaitAsync(ct).ConfigureAwait(true);
      Result<AgentRecord> record = await _agents.GetAsync(sessionId, ct).ConfigureAwait(true);
      return Outcome(sessionId, fact.TerminalStatus,
          record.IsSuccess ? record.Value.FinalReport : null);
    }
    finally
    {
      _ = _waiting.TryRemove(sessionId.Value, out _);
    }
  }

  /// <summary>True when a session can no longer change.</summary>
  /// <param name="status">The status to check.</param>
  private static bool IsTerminal(AgentStatus status) =>
      status is AgentStatus.Completed or AgentStatus.Failed or AgentStatus.Interrupted;

  /// <summary>The node outcome one settled session reports.</summary>
  /// <param name="sessionId">The session that ran the node.</param>
  /// <param name="status">How it settled.</param>
  /// <param name="report">What it reported, or null.</param>
  private static Result<WorkflowSessionOutcome> Outcome(AgentId sessionId, AgentStatus status,
      string? report) =>
      Result.Success(WorkflowSessionOutcome.Of(sessionId.ToString(),
          status == AgentStatus.Completed ? WorkflowNodeStatus.Succeeded : WorkflowNodeStatus.Failed,
          report ?? ("the session settled as " + status + " and reported nothing.")));

  public void Dispose() => _lease.Dispose();
}
