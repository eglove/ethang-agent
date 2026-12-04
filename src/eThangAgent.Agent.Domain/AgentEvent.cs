namespace eThangAgent.AgentDomain;

/// <summary>Base of the agent event family (source spec Section 7). Metadata only
///     (D5): ids, timestamps, counts, enums, and short labels — never message or report
///     content, which belongs to transcripts. In-process delivery is synchronous
///     in-order fan-out, at-most-once, ephemeral (D1).</summary>
public abstract record AgentEvent(AgentId Id, DateTimeOffset At);

/// <summary>The runtime accepted a Start (initial or watchdog retry).</summary>
public sealed record AgentStartedEvent(AgentId Id, DateTimeOffset At, string ModelId, int Attempts)
    : AgentEvent(Id, At);

/// <summary>Emitted at the loop's existing beat points; label is a short phase tag
///     ("turn-start" / "iteration" / "tool:NAME"), never content.</summary>
public sealed record AgentProgressEvent(AgentId Id, DateTimeOffset At, AgentPhase Phase, string Label)
    : AgentEvent(Id, At);

/// <summary>The supervisor's idle timer crossed its threshold.</summary>
public sealed record AgentIdleAlertEvent(AgentId Id, DateTimeOffset At, TimeSpan IdleAge, string LastPhase)
    : AgentEvent(Id, At);

/// <summary>Budget accumulators crossed a soft threshold (D8: resources, never time).</summary>
public sealed record AgentBudgetAlertEvent(AgentId Id, DateTimeOffset At, string BudgetKind,
    double Consumed, double? Ceiling, double BurnRatePerMinute)
    : AgentEvent(Id, At);

/// <summary>The run settled terminally; ReportBytes is a size hint, never the report.</summary>
public sealed record AgentSettledEvent(AgentId Id, DateTimeOffset At, AgentStatus TerminalStatus,
    AgentFailureReason? Reason, int ReportBytes)
    : AgentEvent(Id, At);

/// <summary>A message landed in a mailbox. Size in bytes; content stays out (D5).
///     <para><paramref name="MessageId"/> is the delivered message's identity (issue #92):
///     the id the DRAIN fact names back, which is what releases the app's pinned steering
///     echo and clears the tab's unread badge. <see cref="Guid.Empty"/> means the publisher
///     could not carry an identity, so that message stays unaddressable.</para>
///     <para>THE URGENCY FIELD IS GONE (issue #316). It existed so a receiver could grade a
///     peer's message; with the human as the only sender there is one class of steering, and
///     the field could only ever carry that one value.</para>
///     <para>THE ONLY PUBLISHER IS THE ROOT STEER ACCEPTANCE PATH (issue #316 D6): the human
///     is the only remaining sender, so this fact means "a steering message this session sent
///     has been queued for the agent", published on ACCEPTANCE and never on a refused post.</para></summary>
public sealed record MessageDeliveredEvent(AgentId Id, DateTimeOffset At, string Direction, int Size,
    Guid MessageId = default)
    : AgentEvent(Id, At);

/// <summary>The owning loop drained its mailbox at a safe point (W4.4). Content stays out
///     (D5). Mailbox-lifecycle, not progress.
///     <para><paramref name="MessageIds"/> names exactly which messages the drain consumed
///     (issue #92): this is the fact that turns "enqueued" into "received". The count is
///     derived, never carried beside the ids, so the two can never disagree.</para></summary>
public sealed record MailboxDrainedEvent(AgentId Id, DateTimeOffset At, IReadOnlyList<Guid> MessageIds)
    : AgentEvent(Id, At)
{
  /// <summary>The number of messages taken — derived from the ids, never a second fact.</summary>
  public int Count => MessageIds.Count;
}

/// <summary>A durable PLAN record changed (issue #8 follow-up): created, a step added/
///     updated/removed, or a status moved. This is what makes the workbench's Plans view
///     INSTANT - one subscribable for every reader of plan work.
///     <para><paramref name="Id"/> is the AUTHORING agent: the agent whose run wrote
///     the plan. A watcher filtering on plan work therefore sees which agent did it.
///     <paramref name="Change"/> is a short tag (created | steps | status) and
///     <paramref name="Status"/> names the new status
///     for a status change, null otherwise - metadata only (D5), never plan content.</para>
///     <para>Published by the Composition's <c>PlanChangePublisher</c> over the Plan
///     Domain's own events: the Plan Domain cannot reference this assembly, so the
///     translation lives at the composition root (the same shape the state-change
///     adapter uses).</para>
///     <para><paramref name="StepChange"/> names WHAT a step change was
///     (added | moved | updated | removed), and is null for every other change. The tag
///     alone says a plan's steps moved, which is true of a step being ADDED and of a step
///     being marked Done - two facts a chain reader must never confuse, because only the
///     second is a completion.</para></summary>
public sealed record PlanChangedEvent(AgentId Id, DateTimeOffset At, int PlanId, string Change, string? Status,
    string? StepChange = null)
    : AgentEvent(Id, At);

/// <summary>A durable CHAIN record changed (issue #312): created, a step claimed/settled/
///     reopened, or a status moved (including a PARK, which is the fact a human must see).
///     <para>WHY A SECOND DURABLE-RECORD FACT BESIDE <see cref="PlanChangedEvent"/>: a plan is
///     the design and a chain is its execution, so they are different artifacts with different
///     lifetimes (#312 D5). One event carrying both would force every reader to ask which record
///     it was looking at, and the rail renders them as two views.</para>
///     <para><paramref name="Id"/> is the AUTHORING agent, exactly as the plan fact's is.
///     <paramref name="Change"/> is a short tag (created | step | status) and <paramref name="Status"/>
///     names the new chain status for a status move, null otherwise - metadata only (D5).</para>
///     <para>THE PARK REASON AND THE PARKED STEP ARE DELIBERATELY NOT CARRIED. They are on the
///     record, and the record is what a reader renders: duplicating them here would give a view
///     two sources for one sentence, and the one that arrives first would win by accident. The
///     fact says something moved; the store says what it moved to.</para>
///     <para>Published by the Composition's <c>ChainChangePublisher</c> over the Agent Domain's
///     own events - the <see cref="PlanChangedEvent"/> shape, for the same reason: the fact must
///     ride the stream the ChildHost already forwards, or a chain the model writes in the host
///     process would never reach the app.</para></summary>
public sealed record ChainChangedEvent(AgentId Id, DateTimeOffset At, int ChainId, string Change, string? Status)
    : AgentEvent(Id, At);

/// <summary>A DURABLE STATE KEY changed (issue #318): a set, an append, or a delete.
///     <para>WHY A FACT ON THIS STREAM RATHER THAN A BUS SUBSCRIPTION: <c>IStateChangeBus</c>
///     is IN-PROCESS and session-scoped, and every production turn runs in the ChildHost
///     process - so a rail view subscribing the APP container's bus subscribes to a bus that
///     nobody publishes on, and it would stay silently stale forever while every unit test
///     passed. That is the exact defect <see cref="PlanChangedEvent"/> and
///     <see cref="ChainChangedEvent"/> exist to close, and the ledger view needs the same
///     treatment for the same reason.</para>
///     <para><paramref name="Id"/> is the AUTHORING agent, as the plan and chain facts'
///     is. <paramref name="Key"/> is the namespaced key (e.g. <c>sci.my-plan/ledger</c>) and
///     <paramref name="Change"/> is a short tag (set | append | delete) - metadata only
///     (D5), NEVER the stored value. A view told a key moved re-reads it; the record says
///     what it now holds.</para>
///     <para>THE VALUE IS DELIBERATELY ABSENT for the same reason the chain fact omits its park
///     reason: a ledger can be a hundred kilobytes, and shipping it on every append would put
///     the whole record on the wire to announce that one line joined it.</para></summary>
public sealed record StateChangedEvent(AgentId Id, DateTimeOffset At, string Key, string Change)
    : AgentEvent(Id, At);

/// <summary>A RUNNING child's provider stream went silent past the stall threshold.
///     Informational: the child is still running; consumers (waits, UI) decide.
///     LastActivityKind is "content" or "reasoning" — the last stream fragment type seen.</summary>
public sealed record AgentStreamStalledEvent(AgentId Id, DateTimeOffset At, TimeSpan QuietFor, string LastActivityKind)
    : AgentEvent(Id, At);

/// <summary>A durable WORKFLOW record changed: a run was handed over, resumed, a node moved, or a
///     run's status moved.
///     <para>THE WORKFLOW DOMAIN'S OWN EVENTS CANNOT RIDE THIS STREAM. It references neither this
///     assembly nor the runtime, so the translation lives at the composition root - the same split
///     <see cref="PlanChangedEvent"/> and <see cref="StateChangedEvent"/> honour.</para>
///     <para>IT IS ALSO THE HANDOVER. A conversation host cannot open a session cell, so a run it
///     is asked to start is published here and executed by the app, which is the only process
///     that can. <paramref name="Change"/> is a short tag (started | resumed | node | status |
///     checkpoint) and <paramref name="Status"/> names a run status when one moved - metadata
///     only, never node content.</para></summary>
/// <param name="Id">The agent whose turn raised the fact.</param>
/// <param name="At">When it happened.</param>
/// <param name="WorkflowId">The definition the run executes.</param>
/// <param name="RunId">The run the fact belongs to, or null when the fact names only a workflow.
///     </param>
/// <param name="Change">What kind of change this is.</param>
/// <param name="Status">The run status the change produced, or null.</param>
/// <param name="ActionId">The node the fact belongs to, or null for a run-level fact.</param>
public sealed record WorkflowChangedEvent(AgentId Id, DateTimeOffset At, int WorkflowId, int? RunId,
    string Change, string? Status, string? ActionId = null)
    : AgentEvent(Id, At);

public interface IAgentEventSubscriber
{
  /// <summary>Called synchronously for every published event. Implementations must be
  ///     fast and fault-free: a throwing subscriber is contained and logged, never
  ///     propagated into the child loop.</summary>
  void OnEvent(AgentEvent evt);
}

/// <summary>The runtime's event stream: children publish lifecycle, liveness, progress,
///     and budget events; subscribers observe instead of polling (P4).</summary>
public interface IAgentEvents
{
  /// <summary>Subscribes until the returned lease is disposed. No replay (D1).</summary>
  IDisposable Subscribe(IAgentEventSubscriber subscriber);

  /// <summary>Publishes to every current subscriber in subscription order. Subscriber
  ///     faults are contained at the stream, never surfaced into publishers.</summary>
  void Publish(AgentEvent evt);
}
