using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain.Tests;

/// <summary>An in-memory <see cref="IWorkflowStore"/> that honours the port's contract: the store
///     assigns ids, an edit increments the version, a save whose <c>expectedVersion</c> no longer
///     matches fails with <c>VersionConflict</c> and changes nothing, and a run keeps the
///     definition version it started from.
///     <para>THE FAKE IS THE CONTRACT'S SECOND READER. The SQLite store in step 2 is judged
///     against the same behaviours, so a drift between the two surfaces here first.</para>
///     </summary>
internal sealed class FakeWorkflowStore : IWorkflowStore
{
  private readonly Dictionary<int, WorkflowDefinition> _workflows = [];
  private readonly Dictionary<int, WorkflowRun> _runs = [];
  private readonly Dictionary<int, List<WorkflowNodeState>> _nodes = [];
  private readonly Dictionary<int, List<WorkflowStepState>> _journal = [];
  private readonly Dictionary<int, List<WorkflowRunLogEntry>> _log = [];
  private readonly List<CorruptWorkflowRow> _corrupt = [];
  private int _nextWorkflowId = 1;
  private int _nextRunId = 1;

  /// <summary>Adds a row the next listing reports as unreadable rather than materializes.
  ///     </summary>
  /// <param name="workflowId">The id the corrupt row carries.</param>
  /// <param name="reason">Why it cannot be read.</param>
  public void AddCorruptRow(int workflowId, string reason) =>
      _corrupt.Add(new CorruptWorkflowRow(workflowId, reason));

  /// <summary>How many definitions the store holds, corrupt rows excluded.</summary>
  public int WorkflowCount => _workflows.Count;

  /// <summary>How many runs the store holds.</summary>
  public int RunCount => _runs.Count;

  public Task<Result<WorkflowDefinition>> CreateAsync(WorkflowDefinition draft,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(draft);
    WorkflowDefinition saved = draft with
    {
      Id = _nextWorkflowId++,
      Version = WorkflowDefinition.FirstVersion,
    };
    _workflows[saved.Id] = saved;
    return Task.FromResult(Result.Success(saved));
  }

  public Task<Result<WorkflowDefinition>> GetAsync(int id, CancellationToken ct = default) =>
      Task.FromResult(_workflows.TryGetValue(id, out WorkflowDefinition? found)
          ? Result.Success(found)
          : Result.Failure<WorkflowDefinition>(NotFound(id)));

  public Task<Result<WorkflowCatalog>> ListAsync(WorkflowRunStatus? status,
      CancellationToken ct = default)
  {
    List<WorkflowDefinition> readable = [.. _workflows.Values
        .Where(workflow => status is null || NewestRunStatus(workflow.Id) == status)
        .OrderBy(workflow => workflow.Id)];
    return Task.FromResult(Result.Success(new WorkflowCatalog(readable, [.. _corrupt])));
  }

  public Task<Result<WorkflowDefinition>> UpdateAsync(WorkflowDefinition workflow,
      int expectedVersion, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(workflow);
    if (!_workflows.TryGetValue(workflow.Id, out WorkflowDefinition? current))
    {
      return Task.FromResult(Result.Failure<WorkflowDefinition>(NotFound(workflow.Id)));
    }

    if (current.Version != expectedVersion)
    {
      return Task.FromResult(Result.Failure<WorkflowDefinition>(Conflict(current, expectedVersion)));
    }

    WorkflowDefinition saved = workflow with { Version = current.Version + 1 };
    _workflows[saved.Id] = saved;
    return Task.FromResult(Result.Success(saved));
  }

  public Task<Result<bool>> DeleteAsync(int id, CancellationToken ct = default)
  {
    if (!_workflows.Remove(id))
    {
      return Task.FromResult(Result.Failure<bool>(NotFound(id)));
    }

    foreach (int runId in _runs.Values.Where(run => run.WorkflowId == id).Select(run => run.Id).ToList())
    {
      _ = _runs.Remove(runId);
      _ = _nodes.Remove(runId);
    }

    return Task.FromResult(Result.Success(true));
  }

  public Task<Result<WorkflowRun>> CreateRunAsync(WorkflowRun run, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(run);
    if (!_workflows.ContainsKey(run.WorkflowId))
    {
      return Task.FromResult(Result.Failure<WorkflowRun>(NotFound(run.WorkflowId)));
    }

    WorkflowRun saved = run with { Id = _nextRunId++ };
    _runs[saved.Id] = saved;
    _nodes[saved.Id] = [.. saved.Nodes];
    return Task.FromResult(Result.Success(saved));
  }

  public Task<Result<WorkflowRun>> GetRunAsync(int id, CancellationToken ct = default) =>
      Task.FromResult(_runs.TryGetValue(id, out WorkflowRun? found)
          ? Result.Success(found with { Nodes = [.. _nodes[id]], Journal = JournalOf(id) })
          : Result.Failure<WorkflowRun>(RunNotFound(id)));

  public Task<Result<IReadOnlyList<WorkflowRun>>> ListRunsAsync(int workflowId,
      CancellationToken ct = default)
  {
    IReadOnlyList<WorkflowRun> runs = [.. _runs.Values
        .Where(run => run.WorkflowId == workflowId)
        .OrderByDescending(run => run.Id)
        .Select(run => run with { Nodes = [.. _nodes[run.Id]], Journal = JournalOf(run.Id) })];
    return Task.FromResult(Result.Success(runs));
  }

  public Task<Result<IReadOnlyList<WorkflowRun>>> ListOpenRunsAsync(
      CancellationToken ct = default)
  {
    IReadOnlyList<WorkflowRun> runs = [.. _runs.Values
        .Where(run => run.Status is WorkflowRunStatus.Pending or WorkflowRunStatus.Running
            or WorkflowRunStatus.Paused or WorkflowRunStatus.Failed)
        .OrderByDescending(run => run.Id)
        .Select(run => run with { Nodes = [.. _nodes[run.Id]], Journal = JournalOf(run.Id) })];
    return Task.FromResult(Result.Success(runs));
  }

  public Task<Result<WorkflowRun>> UpdateRunAsync(WorkflowRun run, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(run);
    if (!_runs.ContainsKey(run.Id))
    {
      return Task.FromResult(Result.Failure<WorkflowRun>(RunNotFound(run.Id)));
    }

    _runs[run.Id] = run;
    return Task.FromResult(Result.Success(run));
  }

  public Task<Result<WorkflowNodeState>> RecordNodeAsync(int runId, WorkflowNodeState node,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(node);
    if (!_nodes.TryGetValue(runId, out List<WorkflowNodeState>? states))
    {
      return Task.FromResult(Result.Failure<WorkflowNodeState>(RunNotFound(runId)));
    }

    _ = states.RemoveAll(existing => existing.ActionId == node.ActionId);
    states.Add(node);
    return Task.FromResult(Result.Success(node));
  }

  public Task<Result<IReadOnlyList<WorkflowNodeState>>> ListNodeStatesAsync(int runId,
      CancellationToken ct = default) =>
      Task.FromResult(Result.Success<IReadOnlyList<WorkflowNodeState>>(
          _nodes.TryGetValue(runId, out List<WorkflowNodeState>? states) ? [.. states] : []));

  public Task<Result<WorkflowStepState>> RecordStepAsync(int runId, WorkflowStepState recorded,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(recorded);
    if (!_runs.ContainsKey(runId))
    {
      return Task.FromResult(Result.Failure<WorkflowStepState>(RunNotFound(runId)));
    }

    if (!_journal.TryGetValue(runId, out List<WorkflowStepState>? steps))
    {
      steps = [];
      _journal[runId] = steps;
    }

    _ = steps.RemoveAll(existing => existing.StepId == recorded.StepId);
    steps.Add(recorded);
    return Task.FromResult(Result.Success(recorded));
  }

  public Task<Result<WorkflowJournal>> ReadJournalAsync(int runId, CancellationToken ct = default) =>
      Task.FromResult(Result.Success(_journal.TryGetValue(runId, out List<WorkflowStepState>? steps)
          ? WorkflowJournal.Of(steps)
          : WorkflowJournal.Empty));

  public Task<Result<WorkflowRunLogEntry>> AppendRunLogAsync(int runId, WorkflowRunLogEntry entry,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(entry);
    if (!_runs.ContainsKey(runId))
    {
      return Task.FromResult(Result.Failure<WorkflowRunLogEntry>(RunNotFound(runId)));
    }

    if (!_log.TryGetValue(runId, out List<WorkflowRunLogEntry>? lines))
    {
      lines = [];
      _log[runId] = lines;
    }

    lines.Add(entry);
    return Task.FromResult(Result.Success(entry));
  }

  public Task<Result<IReadOnlyList<WorkflowRunLogEntry>>> ReadRunLogAsync(int runId,
      CancellationToken ct = default) =>
      Task.FromResult(Result.Success<IReadOnlyList<WorkflowRunLogEntry>>(
          _log.TryGetValue(runId, out List<WorkflowRunLogEntry>? lines) ? [.. lines] : []));

  /// <summary>The journal a run has recorded, as the run's own record carries it.</summary>
  /// <param name="runId">The run whose journal to read.</param>
  private WorkflowJournal JournalOf(int runId) =>
      _journal.TryGetValue(runId, out List<WorkflowStepState>? steps)
          ? WorkflowJournal.Of(steps)
          : WorkflowJournal.Empty;

  private WorkflowRunStatus? NewestRunStatus(int workflowId) =>
      _runs.Values.Where(run => run.WorkflowId == workflowId)
          .OrderByDescending(run => run.Id)
          .Select(run => (WorkflowRunStatus?)run.Status)
          .FirstOrDefault();

  private static DomainError NotFound(int id) =>
      new("WorkflowNotFound", $"no workflow #{id} in this workspace.");

  private static DomainError RunNotFound(int id) =>
      new("RunNotFound", $"no workflow run #{id} in this workspace.");

  private static DomainError Conflict(WorkflowDefinition current, int expectedVersion) =>
      new("VersionConflict",
          $"workflow #{current.Id} is at v{current.Version}; expectedVersion was {expectedVersion}.");
}
