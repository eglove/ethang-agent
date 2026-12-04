namespace eThangAgent.WorkflowDomain;

/// <summary>Raised when a workflow definition is created.</summary>
/// <param name="WorkflowId">The definition that was created.</param>
/// <param name="SessionId">The session that authored it.</param>
/// <param name="At">When it happened.</param>
public sealed record WorkflowCreated(int WorkflowId, string? SessionId, DateTimeOffset At);

/// <summary>Raised when a definition is edited, carrying the version the edit produced.
///     <para>THE VERSION IS THE FACT, not an incidental field: a run advances at its next node
///     boundary only when the version it started from is no longer the version stored, so a
///     reader that cannot see the new version cannot act on the edit.</para></summary>
/// <param name="WorkflowId">The definition that changed.</param>
/// <param name="FromVersion">The version it was at.</param>
/// <param name="ToVersion">The version the edit produced.</param>
/// <param name="At">When it happened.</param>
public sealed record WorkflowEdited(int WorkflowId, int FromVersion, int ToVersion, DateTimeOffset At);

/// <summary>Raised when a definition is deleted, with every run recorded against it.</summary>
/// <param name="WorkflowId">The definition that was removed.</param>
/// <param name="At">When it happened.</param>
public sealed record WorkflowDeleted(int WorkflowId, DateTimeOffset At);

/// <summary>Raised when a run's status changes.</summary>
/// <param name="RunId">The run that moved.</param>
/// <param name="WorkflowId">The definition it executes.</param>
/// <param name="From">The status it was at.</param>
/// <param name="To">The status it moved to.</param>
/// <param name="At">When it happened.</param>
public sealed record WorkflowRunStatusChanged(int RunId, int WorkflowId, WorkflowRunStatus From,
    WorkflowRunStatus To, DateTimeOffset At);

/// <summary>Raised when a node's status changes.</summary>
/// <param name="RunId">The run the node belongs to.</param>
/// <param name="ActionId">The node that moved.</param>
/// <param name="From">The status it was at.</param>
/// <param name="To">The status it moved to.</param>
/// <param name="At">When it happened.</param>
public sealed record WorkflowNodeStatusChanged(int RunId, string ActionId, WorkflowNodeStatus From,
    WorkflowNodeStatus To, DateTimeOffset At);
