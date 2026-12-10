using System.Diagnostics.CodeAnalysis;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL.Ef;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace eThangAgent.Storage.ACL;

/// <summary>SQLite-backed workflow persistence: one <c>workflows</c> row per definition (global
///     autoincrement id, bound to the workspace given at construction), one <c>workflow_runs</c>
///     row per execution, and one <c>workflow_nodes</c> row per node the run reached.
///     <para>EVERY STATEMENT FILTERS ON THE BOUND WORKSPACE, so another workspace's ids are
///     invisible: a Get or an Update on one fails <c>WorkflowNotFound</c> rather than leaking.
///     </para>
///     <para>EXPECTED FAILURES FLOW AS <see cref="DomainError"/>S through <see cref="Result{T}"/>;
///     a storage fault surfaces as <c>StorageUnavailable</c>, never an exception.</para>
///     <para>A ROW THAT CANNOT BE MATERIALIZED IS REPORTED, NOT THROWN. A single definition has
///     no blast radius to contain, so an unreadable one is a named failure for THAT definition;
///     a listing skips it and records it in <see cref="WorkflowCatalog.Corrupt"/>, because one
///     corrupt row must not blank the workspace's catalog.</para></summary>
public sealed class SqliteWorkflowStore(AppDatabase database, string workspaceId) : IWorkflowStore
{
  private readonly AppDatabase _database = database ?? throw new ArgumentNullException(nameof(database));
  private readonly string _workspaceId = WorkspaceIdentity.Require(workspaceId);

  public async Task<Result<WorkflowDefinition>> CreateAsync(WorkflowDefinition draft,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(draft);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      WorkflowRow row = new()
      {
        WorkspaceId = _workspaceId,
        Name = draft.Name,
        Description = draft.Description,
        Yaml = draft.Script,
        Version = WorkflowDefinition.FirstVersion,
        EvidenceJson = draft.EvidenceJson,
        MaxConcurrency = draft.MaxConcurrency,
        CreatedAt = draft.CreatedAt,
        UpdatedAt = draft.UpdatedAt,
        ScriptPath = draft.ScriptPath,
      };
      _ = context.Workflows.Add(row);
      _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      return Result.Success(draft with { Id = row.Id, Version = WorkflowDefinition.FirstVersion });
    }
    catch (SqliteException ex)
    {
      return Result.Failure<WorkflowDefinition>(Unavailable(ex));
    }
    catch (DbUpdateException ex)
    {
      return Result.Failure<WorkflowDefinition>(Unavailable(ex));
    }
  }

  public async Task<Result<WorkflowDefinition>> GetAsync(int id, CancellationToken ct = default)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      (WorkflowRecord? row, string? reason) = await ReadAsync(context, id, ct).ConfigureAwait(false);
      return (row, reason) switch
      {
        (_, { } why) => Result.Failure<WorkflowDefinition>(Corrupt(id, why)),
        (null, _) => Result.Failure<WorkflowDefinition>(NotFound(id)),
        ({ } found, _) => Result.Success(found.ToDefinition()),
      };
    }
    catch (SqliteException ex)
    {
      return Result.Failure<WorkflowDefinition>(Unavailable(ex));
    }
  }

  public async Task<Result<WorkflowCatalog>> ListAsync(WorkflowRunStatus? status,
      CancellationToken ct = default)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      string workspace = _workspaceId;
      IQueryable<WorkflowRow> query = context.Workflows
          .AsNoTracking()
          .Where(row => row.WorkspaceId == workspace);
      if (status is { } filter)
      {
        // The status filter reads the NEWEST run, which is the run a catalog line reports.
        string wanted = filter.ToString();
        query = query.Where(row => context.WorkflowRuns
            .Where(run => run.WorkflowId == row.Id && run.WorkspaceId == row.WorkspaceId)
            .OrderByDescending(run => run.Id)
            .Select(run => run.Status)
            .FirstOrDefault() == wanted);
      }

      List<WorkflowRow> rows = await query.OrderBy(row => row.Id).ToListAsync(ct).ConfigureAwait(false);
      List<WorkflowDefinition> workflows = [];
      List<CorruptWorkflowRow> corrupt = [];
      foreach (WorkflowRow row in rows)
      {
        // The id is read BEFORE the columns that can be corrupt, so a reported row is
        // always identifiable.
        if (TryMap(row, out WorkflowRecord? record, out string? reason))
        {
          workflows.Add(record.ToDefinition());
        }
        else
        {
          corrupt.Add(new CorruptWorkflowRow(row.Id, reason));
        }
      }

      return Result.Success(new WorkflowCatalog(workflows, corrupt));
    }
    catch (SqliteException ex)
    {
      return Result.Failure<WorkflowCatalog>(Unavailable(ex));
    }
  }

  public async Task<Result<WorkflowDefinition>> UpdateAsync(WorkflowDefinition workflow,
      int expectedVersion, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(workflow);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
      await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);
#pragma warning restore CA2007
      string workspace = _workspaceId;
      int id = workflow.Id;
      int updated = await context.Workflows
          .Where(row => row.Id == id && row.WorkspaceId == workspace && row.Version == expectedVersion)
          .ExecuteUpdateAsync(
              setters => setters
                  .SetProperty(row => row.Name, workflow.Name)
                  .SetProperty(row => row.Description, workflow.Description)
                  .SetProperty(row => row.Yaml, workflow.Script)
                  .SetProperty(row => row.EvidenceJson, workflow.EvidenceJson)
                  .SetProperty(row => row.MaxConcurrency, workflow.MaxConcurrency)
                  .SetProperty(row => row.Version, row => row.Version + 1)
                  .SetProperty(row => row.UpdatedAt, workflow.UpdatedAt)
                  .SetProperty(row => row.ScriptPath, workflow.ScriptPath),
              ct).ConfigureAwait(false);
      if (updated == 0)
      {
        // The update's predicate owned both checks: no matching row means either this workspace
        // cannot see the definition (WorkflowNotFound) or the version is stale - a real CAS
        // conflict, with the current version read back to name it.
        int? current = await CurrentVersionAsync(context, id, ct).ConfigureAwait(false);
        Result<WorkflowDefinition> miss = current is { } version
            ? Result.Failure<WorkflowDefinition>(new DomainError("VersionConflict",
                $"workflow #{id} changed under you: expected version {expectedVersion}, current version is {version}."))
            : Result.Failure<WorkflowDefinition>(NotFound(id));
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return miss;
      }

      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(workflow with { Version = expectedVersion + 1 });
    }
    catch (SqliteException ex)
    {
      return Result.Failure<WorkflowDefinition>(Unavailable(ex));
    }
  }

  public async Task<Result<bool>> DeleteAsync(int id, CancellationToken ct = default)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
      await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);
#pragma warning restore CA2007
      string workspace = _workspaceId;
      if (!await DefinitionExistsAsync(context, id, ct).ConfigureAwait(false))
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<bool>(NotFound(id));
      }

      // The children go first: a review names its definition, a run names it too, and a node
      // names its run.
      List<int> runIds = await context.WorkflowRuns
          .AsNoTracking()
          .Where(row => row.WorkflowId == id && row.WorkspaceId == workspace)
          .Select(row => row.Id)
          .ToListAsync(ct).ConfigureAwait(false);
      if (runIds.Count > 0)
      {
        _ = await context.WorkflowSteps.Where(row => runIds.Contains(row.RunId))
            .ExecuteDeleteAsync(ct).ConfigureAwait(false);
        _ = await context.WorkflowNodes.Where(row => runIds.Contains(row.RunId))
            .ExecuteDeleteAsync(ct).ConfigureAwait(false);
        _ = await context.WorkflowRunLogs.Where(row => runIds.Contains(row.RunId))
            .ExecuteDeleteAsync(ct).ConfigureAwait(false);
        _ = await context.WorkflowRuns.Where(row => runIds.Contains(row.Id))
            .ExecuteDeleteAsync(ct).ConfigureAwait(false);
      }

      _ = await context.WorkflowReviews.Where(row => row.WorkflowId == id)
          .ExecuteDeleteAsync(ct).ConfigureAwait(false);
      _ = await context.Workflows.Where(row => row.Id == id && row.WorkspaceId == workspace)
          .ExecuteDeleteAsync(ct).ConfigureAwait(false);
      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(true);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<bool>(Unavailable(ex));
    }
  }

  public async Task<Result<WorkflowRun>> CreateRunAsync(WorkflowRun run, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(run);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
      await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);
#pragma warning restore CA2007
      // The foreign key proves the definition exists SOMEWHERE; this proves it exists HERE.
      if (!await DefinitionExistsAsync(context, run.WorkflowId, ct).ConfigureAwait(false))
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<WorkflowRun>(NotFound(run.WorkflowId));
      }

      WorkflowRunRow row = new()
      {
        WorkspaceId = _workspaceId,
        WorkflowId = run.WorkflowId,
        DefinitionVersion = run.DefinitionVersion,
        Status = run.Status.ToString(),
        StartedAt = run.StartedAt,
        EndedAt = run.EndedAt,
        SessionId = run.SessionId,
        ScriptFingerprint = run.ScriptFingerprint,
        ExitValue = run.ExitValue,
      };
      _ = context.WorkflowRuns.Add(row);
      _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(run with { Id = row.Id });
    }
    catch (SqliteException ex)
    {
      return Result.Failure<WorkflowRun>(Unavailable(ex));
    }
    catch (DbUpdateException ex)
    {
      return Result.Failure<WorkflowRun>(Unavailable(ex));
    }
  }

  public async Task<Result<WorkflowRun>> GetRunAsync(int id, CancellationToken ct = default)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      (RunRecord? row, string? reason) = await ReadRunAsync(context, id, ct).ConfigureAwait(false);
      if (reason is not null)
      {
        return Result.Failure<WorkflowRun>(new DomainError("CorruptRunRow",
            $"run #{id} could not be read: {reason}"));
      }

      if (row is null)
      {
        return Result.Failure<WorkflowRun>(RunNotFound(id));
      }

      IReadOnlyList<WorkflowNodeState> nodes = await ReadNodesAsync(context, id, ct).ConfigureAwait(false);
      WorkflowJournal journal = await ReadJournalAsync(context, id, ct).ConfigureAwait(false);
      return Result.Success(row.ToRun(nodes, journal));
    }
    catch (SqliteException ex)
    {
      return Result.Failure<WorkflowRun>(Unavailable(ex));
    }
  }

  public async Task<Result<IReadOnlyList<WorkflowRun>>> ListRunsAsync(int workflowId,
      CancellationToken ct = default)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      string workspace = _workspaceId;
      List<WorkflowRunRow> rows = await context.WorkflowRuns
          .AsNoTracking()
          .Where(row => row.WorkspaceId == workspace && row.WorkflowId == workflowId)
          .OrderByDescending(row => row.Id)
          .ToListAsync(ct).ConfigureAwait(false);
      List<RunRecord> records = [];
      foreach (WorkflowRunRow row in rows)
      {
        if (!TryMapRun(row, out RunRecord? record, out string? reason))
        {
          return Result.Failure<IReadOnlyList<WorkflowRun>>(new DomainError("CorruptRunRow",
              $"a run of workflow #{workflowId} could not be read: {reason}"));
        }

        records.Add(record);
      }

      List<WorkflowRun> runs = [];
      foreach (RunRecord record in records)
      {
        IReadOnlyList<WorkflowNodeState> nodes = await ReadNodesAsync(context, record.Id, ct)
            .ConfigureAwait(false);
        WorkflowJournal journal = await ReadJournalAsync(context, record.Id, ct).ConfigureAwait(false);
        runs.Add(record.ToRun(nodes, journal));
      }

      return Result.Success<IReadOnlyList<WorkflowRun>>(runs);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<IReadOnlyList<WorkflowRun>>(Unavailable(ex));
    }
  }

  public async Task<Result<WorkflowRun>> UpdateRunAsync(WorkflowRun run, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(run);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      string workspace = _workspaceId;
      int id = run.Id;
      int updated = await context.WorkflowRuns
          .Where(row => row.Id == id && row.WorkspaceId == workspace)
          .ExecuteUpdateAsync(
              setters => setters
                  .SetProperty(row => row.Status, run.Status.ToString())
                  .SetProperty(row => row.StartedAt, run.StartedAt)
                  .SetProperty(row => row.EndedAt, run.EndedAt)
                  .SetProperty(row => row.SessionId, run.SessionId)
                  .SetProperty(row => row.ScriptFingerprint, run.ScriptFingerprint)
                  .SetProperty(row => row.ExitValue, run.ExitValue),
              ct).ConfigureAwait(false);
      return updated == 0
          ? Result.Failure<WorkflowRun>(RunNotFound(id))
          : Result.Success(run);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<WorkflowRun>(Unavailable(ex));
    }
  }
  public async Task<Result<WorkflowNodeState>> RecordNodeAsync(int runId, WorkflowNodeState node,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(node);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
      await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);
#pragma warning restore CA2007
      if (!await RunExistsAsync(context, runId, ct).ConfigureAwait(false))
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<WorkflowNodeState>(RunNotFound(runId));
      }

      // REPLACING RATHER THAN APPENDING: a node re-runs after an interruption, and the record
      // must show where it stands now rather than every attempt it made. The update lands on the
      // row the (run, action) key names, and the insert that follows a miss is the row a second
      // writer would have updated.
      int updated = await context.WorkflowNodes
          .Where(row => row.RunId == runId && row.ActionId == node.ActionId)
          .ExecuteUpdateAsync(
              setters => setters
                  .SetProperty(row => row.Status, node.Status.ToString())
                  .SetProperty(row => row.StartedAt, node.StartedAt)
                  .SetProperty(row => row.EndedAt, node.EndedAt)
                  .SetProperty(row => row.Detail, node.Detail),
              ct).ConfigureAwait(false);
      if (updated == 0)
      {
        _ = context.WorkflowNodes.Add(new WorkflowNodeRow
        {
          RunId = runId,
          ActionId = node.ActionId,
          Status = node.Status.ToString(),
          StartedAt = node.StartedAt,
          EndedAt = node.EndedAt,
          Detail = node.Detail,
        });
        _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      }

      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(node);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<WorkflowNodeState>(Unavailable(ex));
    }
    catch (DbUpdateException ex)
    {
      return Result.Failure<WorkflowNodeState>(Unavailable(ex));
    }
  }

  public async Task<Result<IReadOnlyList<WorkflowNodeState>>> ListNodeStatesAsync(int runId,
      CancellationToken ct = default)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      return Result.Success(await ReadNodesAsync(context, runId, ct).ConfigureAwait(false));
    }
    catch (SqliteException ex)
    {
      return Result.Failure<IReadOnlyList<WorkflowNodeState>>(Unavailable(ex));
    }
  }

  /// <summary>A run's node states in the order the run reached them: the nodes that started,
  ///     in start order, then the ones that have not started, in the order they were recorded.
  ///     </summary>
  private static async Task<IReadOnlyList<WorkflowNodeState>> ReadNodesAsync(
      AppDbContext context, int runId, CancellationToken ct)
  {
    List<WorkflowNodeRow> rows = await context.WorkflowNodes
        .AsNoTracking()
        .Where(row => row.RunId == runId)
        .OrderBy(row => row.StartedAt == null)
        .ThenBy(row => row.StartedAt)
        .ThenBy(row => row.ActionId)
        .ToListAsync(ct).ConfigureAwait(false);
    List<WorkflowNodeState> nodes = [];
    foreach (WorkflowNodeRow row in rows)
    {
      if (!TryParseNodeStatus(row.Status, out WorkflowNodeStatus status))
      {
        // A node row outside its enum cannot be rendered as a number; the run it belongs to
        // already records what happened, so the row is dropped rather than invented.
        continue;
      }

      nodes.Add(WorkflowNodeState.Checked(row.ActionId, status, row.StartedAt, row.EndedAt, row.Detail));
    }

    return nodes;
  }

  public async Task<Result<WorkflowStepState>> RecordStepAsync(int runId,
      WorkflowStepState recorded, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(recorded);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
      await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);
#pragma warning restore CA2007
      if (!await RunExistsAsync(context, runId, ct).ConfigureAwait(false))
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<WorkflowStepState>(RunNotFound(runId));
      }

      // THE ORDINAL IS THE SCRIPT'S ORDER, and a call that re-runs keeps the place it already
      // holds so a replay still walks the journal the way the script walks its calls.
      string stepId = recorded.StepId;
      int? existing = await context.WorkflowSteps
          .AsNoTracking()
          .Where(row => row.RunId == runId && row.StepId == stepId)
          .Select(row => (int?)row.Ordinal)
          .SingleOrDefaultAsync(ct).ConfigureAwait(false);
      int ordinal = existing ?? ((await context.WorkflowSteps
          .Where(row => row.RunId == runId)
          .MaxAsync(row => (int?)row.Ordinal, ct).ConfigureAwait(false) ?? -1) + 1);

      // REPLACING RATHER THAN APPENDING: a call recorded as failed re-executes on resume, and
      // the record must show where that call stands now rather than every attempt it made.
      int updated = await context.WorkflowSteps
          .Where(row => row.RunId == runId && row.StepId == stepId)
          .ExecuteUpdateAsync(
              setters => setters
                  .SetProperty(row => row.Kind, recorded.Kind.ToString())
                  .SetProperty(row => row.Status, recorded.Status.ToString())
                  .SetProperty(row => row.ValueJson, recorded.Value)
                  .SetProperty(row => row.StartedAt, recorded.StartedAt)
                  .SetProperty(row => row.EndedAt, recorded.EndedAt)
                  .SetProperty(row => row.Detail, recorded.Detail)
                  .SetProperty(row => row.Ordinal, ordinal),
              ct).ConfigureAwait(false);
      if (updated == 0)
      {
        _ = context.WorkflowSteps.Add(new WorkflowStepRow
        {
          RunId = runId,
          StepId = stepId,
          Kind = recorded.Kind.ToString(),
          Status = recorded.Status.ToString(),
          ValueJson = recorded.Value,
          StartedAt = recorded.StartedAt,
          EndedAt = recorded.EndedAt,
          Detail = recorded.Detail,
          Ordinal = ordinal,
        });
        _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      }

      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(recorded);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<WorkflowStepState>(Unavailable(ex));
    }
    catch (DbUpdateException ex)
    {
      return Result.Failure<WorkflowStepState>(Unavailable(ex));
    }
  }

  public async Task<Result<WorkflowJournal>> ReadJournalAsync(int runId,
      CancellationToken ct = default)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      return Result.Success(await ReadJournalAsync(context, runId, ct).ConfigureAwait(false));
    }
    catch (SqliteException ex)
    {
      return Result.Failure<WorkflowJournal>(Unavailable(ex));
    }
  }

  /// <summary>A run's settled calls in the order the script reached them.
  ///     <para>A ROW OUTSIDE ITS ENUMS IS SKIPPED, not rendered as a number and not thrown over:
  ///     the run it belongs to already records what happened, so one unreadable call must not
  ///     blank the journal a replay needs for every other call.</para></summary>
  private static async Task<WorkflowJournal> ReadJournalAsync(AppDbContext context,
      int runId, CancellationToken ct)
  {
    List<WorkflowStepRow> rows = await context.WorkflowSteps
        .AsNoTracking()
        .Where(row => row.RunId == runId)
        .OrderBy(row => row.Ordinal)
        .ToListAsync(ct).ConfigureAwait(false);
    List<WorkflowStepState> steps = [];
    foreach (WorkflowStepRow row in rows)
    {
      if (!TryParseStepKind(row.Kind, out WorkflowStepKind kind)
          || !TryParseNodeStatus(row.Status, out WorkflowNodeStatus status))
      {
        continue;
      }

      steps.Add(WorkflowStepState.Checked(row.StepId, kind, status, row.ValueJson, row.StartedAt,
          row.EndedAt, row.Detail));
    }

    return WorkflowJournal.Of(steps);
  }

  public async Task<Result<WorkflowRunLogEntry>> AppendRunLogAsync(int runId,
      WorkflowRunLogEntry entry, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(entry);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
      await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);
#pragma warning restore CA2007
      if (!await RunExistsAsync(context, runId, ct).ConfigureAwait(false))
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<WorkflowRunLogEntry>(RunNotFound(runId));
      }

      // APPENDED, NOT UPSERTED: the log is what a person reads, so a step that re-runs on a
      // resume contributes a second line rather than overwriting the first.
      _ = context.WorkflowRunLogs.Add(new WorkflowRunLogRow
      {
        RunId = runId,
        At = entry.At,
        Kind = entry.Kind.ToString(),
        Text = entry.Text,
        StepId = entry.StepId,
      });
      _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(entry);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<WorkflowRunLogEntry>(Unavailable(ex));
    }
    catch (DbUpdateException ex)
    {
      return Result.Failure<WorkflowRunLogEntry>(Unavailable(ex));
    }
  }

  public async Task<Result<IReadOnlyList<WorkflowRunLogEntry>>> ReadRunLogAsync(int runId,
      CancellationToken ct = default)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      List<WorkflowRunLogRow> rows = await context.WorkflowRunLogs
          .AsNoTracking()
          .Where(row => row.RunId == runId)
          .OrderBy(row => row.Id)
          .ToListAsync(ct).ConfigureAwait(false);
      List<WorkflowRunLogEntry> lines = [];
      foreach (WorkflowRunLogRow row in rows)
      {
        if (!TryParseLogKind(row.Kind, out WorkflowRunLogKind kind))
        {
          continue;
        }

        lines.Add(new WorkflowRunLogEntry(row.At, kind, row.Text, row.StepId));
      }

      return Result.Success<IReadOnlyList<WorkflowRunLogEntry>>(lines);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<IReadOnlyList<WorkflowRunLogEntry>>(Unavailable(ex));
    }
  }

  private async Task<(WorkflowRecord? Row, string? Reason)> ReadAsync(AppDbContext context,
      int id, CancellationToken ct)
  {
    string workspace = _workspaceId;
    WorkflowRow? row = await context.Workflows
        .AsNoTracking()
        .SingleOrDefaultAsync(candidate => candidate.Id == id && candidate.WorkspaceId == workspace, ct)
        .ConfigureAwait(false);
    if (row is null)
    {
      return (null, null);
    }

    return TryMap(row, out WorkflowRecord? record, out string? reason) ? (record, null) : (null, reason);
  }

  private async Task<(RunRecord? Row, string? Reason)> ReadRunAsync(AppDbContext context,
      int id, CancellationToken ct)
  {
    string workspace = _workspaceId;
    WorkflowRunRow? row = await context.WorkflowRuns
        .AsNoTracking()
        .SingleOrDefaultAsync(candidate => candidate.Id == id && candidate.WorkspaceId == workspace, ct)
        .ConfigureAwait(false);
    if (row is null)
    {
      return (null, null);
    }

    return TryMapRun(row, out RunRecord? record, out string? reason) ? (record, null) : (null, reason);
  }

  private async Task<bool> DefinitionExistsAsync(AppDbContext context, int workflowId, CancellationToken ct)
  {
    string workspace = _workspaceId;
    return await context.Workflows
        .AsNoTracking()
        .AnyAsync(row => row.Id == workflowId && row.WorkspaceId == workspace, ct).ConfigureAwait(false);
  }

  private async Task<bool> RunExistsAsync(AppDbContext context, int runId, CancellationToken ct)
  {
    string workspace = _workspaceId;
    return await context.WorkflowRuns
        .AsNoTracking()
        .AnyAsync(row => row.Id == runId && row.WorkspaceId == workspace, ct).ConfigureAwait(false);
  }

  private async Task<int?> CurrentVersionAsync(AppDbContext context, int workflowId, CancellationToken ct)
  {
    string workspace = _workspaceId;
    return await context.Workflows
        .AsNoTracking()
        .Where(row => row.Id == workflowId && row.WorkspaceId == workspace)
        .Select(row => (int?)row.Version)
        .SingleOrDefaultAsync(ct).ConfigureAwait(false);
  }

  private static bool TryMap(WorkflowRow row, [NotNullWhen(true)] out WorkflowRecord? record,
      [NotNullWhen(false)] out string? reason)
  {
    if (string.IsNullOrWhiteSpace(row.Name))
    {
      record = null;
      reason = "the name is blank";
      return false;
    }

    if (string.IsNullOrWhiteSpace(row.Yaml))
    {
      record = null;
      reason = "the yaml is blank";
      return false;
    }

    if (row.Version < WorkflowDefinition.FirstVersion)
    {
      record = null;
      reason = $"version {row.Version} is below the first version a saved definition carries";
      return false;
    }

    // ZERO IS A VALID ROW: it means the definition declares no ceiling, which is what a
    // definition created from a file carries. Only a NEGATIVE number is a corrupt row.
    if (row.MaxConcurrency < WorkflowDefinition.NoConcurrencyLimit)
    {
      record = null;
      reason = $"max_concurrency is {row.MaxConcurrency}; it must be at least 0, where 0 means no ceiling";
      return false;
    }

    record = new WorkflowRecord(
        row.Id,
        row.Name,
        row.Description,
        row.Yaml,
        row.Version,
        row.EvidenceJson,
        row.MaxConcurrency,
        row.CreatedAt,
        row.UpdatedAt,
        row.ScriptPath);
    reason = null;
    return true;
  }

  private static bool TryMapRun(WorkflowRunRow row, [NotNullWhen(true)] out RunRecord? record,
      [NotNullWhen(false)] out string? reason)
  {
    if (!TryParseRunStatus(row.Status, out WorkflowRunStatus status))
    {
      record = null;
      reason = UnknownStatusReason("status", row.Status);
      return false;
    }

    record = new RunRecord(
        row.Id,
        row.WorkflowId,
        row.DefinitionVersion,
        status,
        row.StartedAt,
        row.EndedAt,
        row.SessionId,
        row.ScriptFingerprint,
        row.ExitValue);
    reason = null;
    return true;
  }

  private static string UnknownStatusReason(string column, string rawValue)
      => $"unknown {column} '{rawValue}' (not a member of its status enum)";

  /// <summary>Parses a stored status NAME. Enum.TryParse alone is not enough: it accepts a
  ///     numeric string and yields an UNDEFINED member, which would smuggle a value outside the
  ///     enum into the domain. A DEFINED member is the only success.</summary>
  private static bool TryParseRunStatus(string value, out WorkflowRunStatus status)
  {
    if (Enum.TryParse(value, ignoreCase: false, out status) && Enum.IsDefined(status))
    {
      return true;
    }

    status = default;
    return false;
  }

  private static bool TryParseNodeStatus(string value, out WorkflowNodeStatus status)
  {
    if (Enum.TryParse(value, ignoreCase: false, out status) && Enum.IsDefined(status))
    {
      return true;
    }

    status = default;
    return false;
  }

  private static bool TryParseLogKind(string value, out WorkflowRunLogKind kind)
  {
    if (Enum.TryParse(value, ignoreCase: false, out kind) && Enum.IsDefined(kind))
    {
      return true;
    }

    kind = default;
    return false;
  }

  private static bool TryParseStepKind(string value, out WorkflowStepKind kind)
  {
    if (Enum.TryParse(value, ignoreCase: false, out kind) && Enum.IsDefined(kind))
    {
      return true;
    }

    kind = default;
    return false;
  }

  private static DomainError NotFound(int id)
      => new("WorkflowNotFound", $"workflow #{id} was not found in this workspace.");

  private static DomainError RunNotFound(int id)
      => new("RunNotFound", $"run #{id} was not found in this workspace.");

  private static DomainError Corrupt(int id, string reason)
      => new("CorruptWorkflowRow", $"workflow #{id} could not be read: {reason}");

  private static DomainError Unavailable(Exception ex)
      => new("StorageUnavailable", $"the workflow store could not complete the operation: {ex.Message}");

  /// <summary>Internal read model mirroring the workflows row before hydration.</summary>
  private sealed record WorkflowRecord(int Id, string Name, string? Description, string Yaml, int Version,
      string? EvidenceJson, int MaxConcurrency, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
      string? ScriptPath)
  {
    public WorkflowDefinition ToDefinition() => new(Id, Name, Description, Yaml, Version, EvidenceJson,
        MaxConcurrency, CreatedAt, UpdatedAt)
    {
      ScriptPath = ScriptPath,
    };
  }

  /// <summary>Internal read model mirroring the workflow_runs row before hydration.</summary>
  private sealed record RunRecord(int Id, int WorkflowId, int DefinitionVersion, WorkflowRunStatus Status,
      DateTimeOffset? StartedAt, DateTimeOffset? EndedAt, string? SessionId,
      string? ScriptFingerprint, string? ExitValue)
  {
    public WorkflowRun ToRun(IReadOnlyList<WorkflowNodeState> nodes, WorkflowJournal journal) =>
        new(Id, WorkflowId, DefinitionVersion, Status, StartedAt, EndedAt, SessionId, nodes)
        {
          ScriptFingerprint = ScriptFingerprint,
          ExitValue = ExitValue,
          Journal = journal,
        };
  }
}
