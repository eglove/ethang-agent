using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Workflow.ACL.Tests;

/// <summary>An in-memory journal, so a test observes the replay engine rather than the database.
///     <para>IT IS THE SHARED FIXTURE for every case whose subject is what the engine records,
///     because a resume is a second engine over the journal the first one wrote.</para></summary>
internal sealed class InMemoryJournalStore : IWorkflowStore
{
  /// <summary>The journal as it now stands.</summary>
  public WorkflowJournal Journal { get; private set; } = WorkflowJournal.Empty;

  public Task<Result<WorkflowStepState>> RecordStepAsync(int runId, WorkflowStepState recorded,
      CancellationToken ct = default)
  {
    Journal = Journal.Record(recorded);
    return Task.FromResult(Result.Success(recorded));
  }

  public Task<Result<WorkflowJournal>> ReadJournalAsync(int runId, CancellationToken ct = default) =>
      Task.FromResult(Result.Success(Journal));

  public Task<Result<WorkflowRunLogEntry>> AppendRunLogAsync(int runId, WorkflowRunLogEntry entry,
      CancellationToken ct = default) => throw new NotSupportedException();

  public Task<Result<IReadOnlyList<WorkflowRunLogEntry>>> ReadRunLogAsync(int runId,
      CancellationToken ct = default) =>
      Task.FromResult(Result.Success<IReadOnlyList<WorkflowRunLogEntry>>([]));

  public Task<Result<WorkflowDefinition>> CreateAsync(WorkflowDefinition draft,
      CancellationToken ct = default) => throw new NotSupportedException();

  public Task<Result<WorkflowDefinition>> GetAsync(int id, CancellationToken ct = default) =>
      throw new NotSupportedException();

  public Task<Result<WorkflowCatalog>> ListAsync(WorkflowRunStatus? status,
      CancellationToken ct = default) => throw new NotSupportedException();

  public Task<Result<WorkflowDefinition>> UpdateAsync(WorkflowDefinition workflow,
      int expectedVersion, CancellationToken ct = default) => throw new NotSupportedException();

  public Task<Result<bool>> DeleteAsync(int id, CancellationToken ct = default) =>
      throw new NotSupportedException();

  public Task<Result<WorkflowRun>> CreateRunAsync(WorkflowRun run, CancellationToken ct = default) =>
      throw new NotSupportedException();

  public Task<Result<WorkflowRun>> GetRunAsync(int id, CancellationToken ct = default) =>
      throw new NotSupportedException();

  public Task<Result<IReadOnlyList<WorkflowRun>>> ListRunsAsync(int workflowId,
      CancellationToken ct = default) => throw new NotSupportedException();

  public Task<Result<IReadOnlyList<WorkflowRun>>> ListOpenRunsAsync(
      CancellationToken ct = default) => throw new NotSupportedException();

  public Task<Result<WorkflowRun>> UpdateRunAsync(WorkflowRun run, CancellationToken ct = default) =>
      throw new NotSupportedException();

  public Task<Result<WorkflowNodeState>> RecordNodeAsync(int runId, WorkflowNodeState node,
      CancellationToken ct = default) => throw new NotSupportedException();

  public Task<Result<IReadOnlyList<WorkflowNodeState>>> ListNodeStatesAsync(int runId,
      CancellationToken ct = default) => throw new NotSupportedException();
}
