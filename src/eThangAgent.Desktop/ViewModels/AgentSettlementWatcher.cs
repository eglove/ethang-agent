using System.Collections.Concurrent;
using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>Observes a launched session's settlement and answers how its node settled.
///     <para>THE FACT IS THE WAKE, THE RECORD IS THE ANSWER. A settle fact carries metadata only
///     (the family's own contract), so the report a node produces is read from the record once the
///     fact says the session is terminal; the wait itself is a completion source the stream fills,
///     never a poll.</para>
///     <para>THE ONE READ CLOSES THE RACE. A session can settle before the wait is registered, so
///     the record is read once after registering: a session that is already terminal answers from
///     that read instead of waiting for a fact that has already passed.</para>
///     <para>ONE WATCHER PER TAB, over that tab's stream. A session launched in another tab settles
///     on that tab's stream, and the node that launched it is that tab's run.</para></summary>
internal sealed class AgentSettlementWatcher : ISessionSettlementObserver, IAgentEventSubscriber,
    IDisposable
{
  private readonly IAgentStore _agents;
  private readonly ConcurrentDictionary<Guid, TaskCompletionSource<AgentSettledEvent>> _waiting = new();
  private readonly IDisposable _lease;

  /// <summary>Subscribes the watcher to the session's event stream.</summary>
  /// <param name="events">The stream a settlement arrives on.</param>
  /// <param name="agents">The store a settled session's report is read from.</param>
  internal AgentSettlementWatcher(IAgentEvents events, IAgentStore agents)
  {
    ArgumentNullException.ThrowIfNull(events);
    _agents = agents ?? throw new ArgumentNullException(nameof(agents));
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
    catch (OperationCanceledException)
    {
      return Result.Failure<WorkflowSessionOutcome>(new DomainError("SessionNodeCancelled",
          $"the session node's session '{sessionId}' did not settle before the run was cancelled."));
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
