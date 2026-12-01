namespace eThangAgent.PlanDomain;

/// <summary>Raised when a plan is created.</summary>
public record PlanCreated(int PlanId, string SessionId, DateTimeOffset At);

/// <summary>Raised when a plan's steps change (added, updated, removed).</summary>
public record PlanStepChanged(int PlanId, int Position, string Kind, DateTimeOffset At);

/// <summary>Raised when a plan's status changes.</summary>
public record PlanStatusChanged(int PlanId, PlanStatus From, PlanStatus To, DateTimeOffset At);

/// <summary>Raised when a plan STARTS executing: the moment the harness begins launching a
///     session per step, and the moment the session that wrote the plan is done with it.
///     <para>ITS OWN FACT BECAUSE IT IS ITS OWN ACT. A start is not a status move (the plan is
///     Active before and after) and not a step change, so folding it into either would leave a
///     reader unable to tell 'the plan began' from 'the plan was edited'.</para></summary>
public record PlanStarted(int PlanId, DateTimeOffset At);
