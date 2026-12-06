using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain;

/// <summary>Persistence port for workflow definitions, their runs, and each run's node states.
///     <para>IMPLEMENTATIONS BIND TO A WORKSPACE AT CONSTRUCTION, never workspace-parameterized
///     per call. Expected failures flow as <see cref="DomainError"/>s through
///     <see cref="Result{T}"/> - never exceptions. The codes a caller branches on are
///     <c>WorkflowNotFound</c>, <c>RunNotFound</c>, and <c>VersionConflict</c>.</para>
///     <para>CHECKPOINTS DO NOT CROSS THIS SEAM. The runtime's checkpoint store is its own port
///     in the ACL that owns the runtime; a run carries the checkpoint ID as an opaque string, so
///     no framework type reaches the domain.</para></summary>
public interface IWorkflowStore
{
  /// <summary>Persists a new definition; the store assigns the Id and returns it at
  ///     <see cref="WorkflowDefinition.FirstVersion"/>.</summary>
  /// <param name="draft">The definition to save.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<WorkflowDefinition>> CreateAsync(WorkflowDefinition draft, CancellationToken ct = default);

  /// <summary>Loads a definition by id; fails with <c>WorkflowNotFound</c>.</summary>
  /// <param name="id">The definition id.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<WorkflowDefinition>> GetAsync(int id, CancellationToken ct = default);

  /// <summary>Lists definitions, optionally filtered by the status of their newest run. A row
  ///     that cannot be materialized is SKIPPED and REPORTED in
  ///     <see cref="WorkflowCatalog.Corrupt"/> rather than failing the whole listing.</summary>
  /// <param name="status">Optional run-status filter.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<WorkflowCatalog>> ListAsync(WorkflowRunStatus? status, CancellationToken ct = default);

  /// <summary>Compare-and-swap save: persists <paramref name="workflow"/> only while the stored
  ///     version still equals <paramref name="expectedVersion"/>; the store bumps Version on
  ///     success. Fails with <c>WorkflowNotFound</c> or <c>VersionConflict</c>.</summary>
  /// <param name="workflow">The definition to save.</param>
  /// <param name="expectedVersion">The version the caller read.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<WorkflowDefinition>> UpdateAsync(WorkflowDefinition workflow, int expectedVersion,
      CancellationToken ct = default);

  /// <summary>Removes a definition and every run recorded against it. Fails with
  ///     <c>WorkflowNotFound</c>.</summary>
  /// <param name="id">The definition id.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<bool>> DeleteAsync(int id, CancellationToken ct = default);

  /// <summary>Persists a new run; the store assigns the Id. Fails with <c>WorkflowNotFound</c>
  ///     when the run names a definition that does not exist in this workspace.</summary>
  /// <param name="run">The run to save.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<WorkflowRun>> CreateRunAsync(WorkflowRun run, CancellationToken ct = default);

  /// <summary>Loads a run by id, with its node states; fails with <c>RunNotFound</c>.</summary>
  /// <param name="id">The run id.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<WorkflowRun>> GetRunAsync(int id, CancellationToken ct = default);

  /// <summary>Lists a definition's runs, newest first, each with its node states. An unknown
  ///     definition id answers with an empty list rather than a failure: 'this workflow has no
  ///     runs' and 'this workflow does not exist' are the same answer to the question asked.
  ///     </summary>
  /// <param name="workflowId">The definition id.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<IReadOnlyList<WorkflowRun>>> ListRunsAsync(int workflowId, CancellationToken ct = default);

  /// <summary>Lists every run of this workspace that has not ended - Pending, Running, Paused or
  ///     Failed - newest first, each with its node states.
  ///     <para>THE ANSWER A STARTUP NEEDS. A handover is an ephemeral fact, so a run whose fact
  ///     was published while no cell-owning process was listening - the app was closing, or
  ///     restarting - is left Pending with nothing to wake it. Nothing else in the record can
  ///     name those runs, because a Pending run belongs to a definition the caller does not
  ///     know.</para>
  ///     <para>A FAILED RUN IS LISTED because it is unfinished work: its journal records what
  ///     settled, so it is continued rather than re-run from the beginning.</para></summary>
  /// <param name="ct">Cancellation.</param>
  Task<Result<IReadOnlyList<WorkflowRun>>> ListOpenRunsAsync(CancellationToken ct = default);

  /// <summary>Saves a run's status, checkpoint and session. Fails with <c>RunNotFound</c>.
  ///     </summary>
  /// <param name="run">The run to save.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<WorkflowRun>> UpdateRunAsync(WorkflowRun run, CancellationToken ct = default);

  /// <summary>Records one node's state for a run, replacing any state already recorded for that
  ///     action id. Fails with <c>RunNotFound</c>.</summary>
  /// <param name="runId">The run the node belongs to.</param>
  /// <param name="node">The node state to record.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<WorkflowNodeState>> RecordNodeAsync(int runId, WorkflowNodeState node,
      CancellationToken ct = default);

  /// <summary>Lists a run's node states in the order the run reached them. An unknown run id
  ///     answers with an empty list rather than a failure.</summary>
  /// <param name="runId">The run id.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<IReadOnlyList<WorkflowNodeState>>> ListNodeStatesAsync(int runId,
      CancellationToken ct = default);

  /// <summary>Records one settled call in a run's journal, replacing any row already recorded for
  ///     that step id. Fails with <c>RunNotFound</c>.
  ///     <para>WRITTEN AS EACH CALL SETTLES, never at the end of the run. A process kill loses at
  ///     most the call that was in flight, which is the whole reason the journal is a row store
  ///     rather than a field on the run.</para></summary>
  /// <param name="runId">The run the call belongs to.</param>
  /// <param name="recorded">The call state to record.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<WorkflowStepState>> RecordStepAsync(int runId, WorkflowStepState recorded,
      CancellationToken ct = default);

  /// <summary>Lists a run's journal in the order the script reached its calls. An unknown run id
  ///     answers with an empty journal rather than a failure.</summary>
  /// <param name="runId">The run id.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<WorkflowJournal>> ReadJournalAsync(int runId, CancellationToken ct = default);

  /// <summary>Appends one line to a run's log. Fails with <c>RunNotFound</c>.
  ///     <para>APPENDED, NEVER REPLACED. The journal replaces a row when its call re-runs because
  ///     a replay must see where that call stands now; the log is what a person reads, so a
  ///     second attempt is a second line rather than a correction of the first.</para></summary>
  /// <param name="runId">The run the line belongs to.</param>
  /// <param name="entry">The line to append.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<WorkflowRunLogEntry>> AppendRunLogAsync(int runId, WorkflowRunLogEntry entry,
      CancellationToken ct = default);

  /// <summary>Lists a run's log in the order it was written. An unknown run id answers with an
  ///     empty log rather than a failure.</summary>
  /// <param name="runId">The run id.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<IReadOnlyList<WorkflowRunLogEntry>>> ReadRunLogAsync(int runId,
      CancellationToken ct = default);
}
