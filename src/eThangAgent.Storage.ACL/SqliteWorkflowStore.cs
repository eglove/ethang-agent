using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;
using Microsoft.Data.Sqlite;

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
      await using SqliteConnection connection = _database.Open();
      await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
#pragma warning restore CA2007

      using (SqliteCommand insert = connection.CreateCommand())
      {
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO workflows (workspace_id, name, description, yaml, version, evidence_json,
                max_concurrency, created_at, updated_at, script_path)
            VALUES (@ws, @name, @description, @yaml, @version, @evidence, @concurrency, @created, @updated,
                @scriptPath);
            """;
        Add(insert, "@ws", _workspaceId);
        Add(insert, "@name", draft.Name);
        Add(insert, "@description", draft.Description);
        Add(insert, "@yaml", draft.Script);
        Add(insert, "@version", WorkflowDefinition.FirstVersion);
        Add(insert, "@evidence", draft.EvidenceJson);
        Add(insert, "@concurrency", draft.MaxConcurrency);
        Add(insert, "@created", Format(draft.CreatedAt));
        Add(insert, "@updated", Format(draft.UpdatedAt));
        Add(insert, "@scriptPath", draft.ScriptPath);
        _ = await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
      }

      int id;
      using (SqliteCommand idCommand = connection.CreateCommand())
      {
        idCommand.Transaction = transaction;
        idCommand.CommandText = "SELECT last_insert_rowid();";
        id = Convert.ToInt32(await idCommand.ExecuteScalarAsync(ct).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
      }

      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(draft with { Id = id, Version = WorkflowDefinition.FirstVersion });
    }
    catch (SqliteException ex)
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
      await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
      (WorkflowRow? row, string? reason) = await ReadAsync(connection, id, ct).ConfigureAwait(false);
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
      await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
      using SqliteCommand command = connection.CreateCommand();
      // The status filter reads the NEWEST run, which is the run a catalog line reports.
      command.CommandText = """
          SELECT id, name, description, yaml, version, evidence_json, max_concurrency, created_at,
              updated_at, script_path
          FROM workflows
          WHERE workspace_id=@ws
            AND (@status IS NULL
                 OR (SELECT r.status FROM workflow_runs r
                     WHERE r.workflow_id=workflows.id AND r.workspace_id=workflows.workspace_id
                     ORDER BY r.id DESC LIMIT 1) = @status)
          ORDER BY id;
          """;
      Add(command, "@ws", _workspaceId);
      Add(command, "@status", status is { } filter ? filter.ToString() : null);

      List<WorkflowDefinition> workflows = [];
      List<CorruptWorkflowRow> corrupt = [];
      using (SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
      {
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
          // The id is read BEFORE the columns that can be corrupt, so a reported row is
          // always identifiable.
          int rowId = reader.GetInt32(0);
          if (TryReadRow(reader, out WorkflowRow? row, out string? reason))
          {
            workflows.Add(row.ToDefinition());
          }
          else
          {
            corrupt.Add(new CorruptWorkflowRow(rowId, reason));
          }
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
      await using SqliteConnection connection = _database.Open();
      await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
#pragma warning restore CA2007
      using SqliteCommand update = connection.CreateCommand();
      update.Transaction = transaction;
      update.CommandText = """
          UPDATE workflows
          SET name=@name, description=@description, yaml=@yaml, evidence_json=@evidence,
              max_concurrency=@concurrency, version=version+1, updated_at=@updated,
              script_path=@scriptPath
          WHERE id=@id AND workspace_id=@ws AND version=@expected;
          """;
      Add(update, "@name", workflow.Name);
      Add(update, "@description", workflow.Description);
      Add(update, "@yaml", workflow.Script);
      Add(update, "@evidence", workflow.EvidenceJson);
      Add(update, "@concurrency", workflow.MaxConcurrency);
      Add(update, "@updated", Format(workflow.UpdatedAt));
      Add(update, "@scriptPath", workflow.ScriptPath);
      Add(update, "@id", workflow.Id);
      Add(update, "@ws", _workspaceId);
      Add(update, "@expected", expectedVersion);
      if (await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 0)
      {
        // The UPDATE's WHERE owned both checks: no matching row means either this workspace
        // cannot see the definition (WorkflowNotFound) or the version is stale - a real CAS
        // conflict, with the current version read back to name it.
        int? current = await CurrentVersionAsync(connection, transaction, workflow.Id, ct)
            .ConfigureAwait(false);
        Result<WorkflowDefinition> miss = current is { } version
            ? Result.Failure<WorkflowDefinition>(new DomainError("VersionConflict",
                $"workflow #{workflow.Id} changed under you: expected version {expectedVersion}, current version is {version}."))
            : Result.Failure<WorkflowDefinition>(NotFound(workflow.Id));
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
      await using SqliteConnection connection = _database.Open();
      await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
#pragma warning restore CA2007

      // The children go first: a review names its definition, a run names it too, and a node
      // names its run.
      foreach (string sql in (string[])
      [
          "DELETE FROM workflow_reviews WHERE workflow_id=@id AND workflow_id IN (SELECT id FROM workflows WHERE id=@id AND workspace_id=@ws);",
          "DELETE FROM workflow_steps WHERE run_id IN (SELECT id FROM workflow_runs WHERE workflow_id=@id AND workspace_id=@ws);",
          "DELETE FROM workflow_nodes WHERE run_id IN (SELECT id FROM workflow_runs WHERE workflow_id=@id AND workspace_id=@ws);",
          "DELETE FROM workflow_run_log WHERE run_id IN (SELECT id FROM workflow_runs WHERE workflow_id=@id AND workspace_id=@ws);",
          "DELETE FROM workflow_runs WHERE workflow_id=@id AND workspace_id=@ws;",
          "DELETE FROM workflows WHERE id=@id AND workspace_id=@ws;",
      ])
      {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        // Named decision (CA2100): each statement is a literal from the list above.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
        command.CommandText = sql;
#pragma warning restore CA2100 // Review SQL query for security vulnerabilities
        Add(command, "@id", id);
        Add(command, "@ws", _workspaceId);
        int affected = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (affected == 0 && sql.StartsWith("DELETE FROM workflows", StringComparison.Ordinal))
        {
          await transaction.RollbackAsync(ct).ConfigureAwait(false);
          return Result.Failure<bool>(NotFound(id));
        }
      }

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
      await using SqliteConnection connection = _database.Open();
      await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
#pragma warning restore CA2007

      // The foreign key proves the definition exists SOMEWHERE; this proves it exists HERE.
      if (!await DefinitionExistsAsync(connection, transaction, run.WorkflowId, ct).ConfigureAwait(false))
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<WorkflowRun>(NotFound(run.WorkflowId));
      }

      using (SqliteCommand insert = connection.CreateCommand())
      {
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO workflow_runs (workspace_id, workflow_id, definition_version, status,
                started_at, ended_at, session_id, script_fingerprint, exit_value)
            VALUES (@ws, @workflow, @version, @status, @started, @ended, @session,
                @fingerprint, @exit);
            """;
        Add(insert, "@ws", _workspaceId);
        Add(insert, "@workflow", run.WorkflowId);
        Add(insert, "@version", run.DefinitionVersion);
        Add(insert, "@status", run.Status.ToString());
        Add(insert, "@started", run.StartedAt is { } started ? Format(started) : null);
        Add(insert, "@ended", run.EndedAt is { } ended ? Format(ended) : null);
        Add(insert, "@session", run.SessionId);
        Add(insert, "@fingerprint", run.ScriptFingerprint);
        Add(insert, "@exit", run.ExitValue);
        _ = await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
      }

      int id;
      using (SqliteCommand idCommand = connection.CreateCommand())
      {
        idCommand.Transaction = transaction;
        idCommand.CommandText = "SELECT last_insert_rowid();";
        id = Convert.ToInt32(await idCommand.ExecuteScalarAsync(ct).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
      }

      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(run with { Id = id });
    }
    catch (SqliteException ex)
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
      await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
      (RunRow? row, string? reason) = await ReadRunAsync(connection, id, ct).ConfigureAwait(false);
      if (reason is not null)
      {
        return Result.Failure<WorkflowRun>(new DomainError("CorruptRunRow",
            $"run #{id} could not be read: {reason}"));
      }

      if (row is null)
      {
        return Result.Failure<WorkflowRun>(RunNotFound(id));
      }

      IReadOnlyList<WorkflowNodeState> nodes = await ReadNodesAsync(connection, id, ct).ConfigureAwait(false);
      WorkflowJournal journal = await ReadJournalAsync(connection, id, ct).ConfigureAwait(false);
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
      await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
      using SqliteCommand command = connection.CreateCommand();
      command.CommandText = """
          SELECT id, workflow_id, definition_version, status, started_at, ended_at,
              session_id, script_fingerprint, exit_value
          FROM workflow_runs
          WHERE workspace_id=@ws AND workflow_id=@workflow
          ORDER BY id DESC;
          """;
      Add(command, "@ws", _workspaceId);
      Add(command, "@workflow", workflowId);

      List<RunRow> rows = [];
      using (SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
      {
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
          if (!TryReadRunRow(reader, out RunRow? row, out string? reason))
          {
            return Result.Failure<IReadOnlyList<WorkflowRun>>(new DomainError("CorruptRunRow",
                $"a run of workflow #{workflowId} could not be read: {reason}"));
          }

          rows.Add(row);
        }
      }

      List<WorkflowRun> runs = [];
      foreach (RunRow row in rows)
      {
        IReadOnlyList<WorkflowNodeState> nodes = await ReadNodesAsync(connection, row.Id, ct)
            .ConfigureAwait(false);
        WorkflowJournal journal = await ReadJournalAsync(connection, row.Id, ct).ConfigureAwait(false);
        runs.Add(row.ToRun(nodes, journal));
      }

      return Result.Success<IReadOnlyList<WorkflowRun>>(runs);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<IReadOnlyList<WorkflowRun>>(Unavailable(ex));
    }
  }

  public async Task<Result<IReadOnlyList<WorkflowRun>>> ListOpenRunsAsync(
      CancellationToken ct = default)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
      using SqliteCommand command = connection.CreateCommand();
      // A FAILED RUN IS OPEN. Its journal records every call that settled before it stopped, so
      // it is a run a workspace picks up and continues rather than one it leaves behind.
      command.CommandText = """
          SELECT id, workflow_id, definition_version, status, started_at, ended_at,
              session_id, script_fingerprint, exit_value
          FROM workflow_runs
          WHERE workspace_id=@ws AND status IN (@pending, @running, @paused, @failed)
          ORDER BY id DESC;
          """;
      Add(command, "@ws", _workspaceId);
      Add(command, "@pending", WorkflowRunStatus.Pending.ToString());
      Add(command, "@running", WorkflowRunStatus.Running.ToString());
      Add(command, "@paused", WorkflowRunStatus.Paused.ToString());
      Add(command, "@failed", WorkflowRunStatus.Failed.ToString());

      List<RunRow> rows = [];
      using (SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
      {
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
          if (!TryReadRunRow(reader, out RunRow? row, out string? reason))
          {
            return Result.Failure<IReadOnlyList<WorkflowRun>>(new DomainError("CorruptRunRow",
                $"an open run could not be read: {reason}"));
          }

          rows.Add(row);
        }
      }

      List<WorkflowRun> runs = [];
      foreach (RunRow row in rows)
      {
        IReadOnlyList<WorkflowNodeState> nodes = await ReadNodesAsync(connection, row.Id, ct)
            .ConfigureAwait(false);
        WorkflowJournal journal = await ReadJournalAsync(connection, row.Id, ct).ConfigureAwait(false);
        runs.Add(row.ToRun(nodes, journal));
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
      await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
      using SqliteCommand update = connection.CreateCommand();
      update.CommandText = """
          UPDATE workflow_runs
          SET status=@status, started_at=@started, ended_at=@ended,
              session_id=@session, script_fingerprint=@fingerprint, exit_value=@exit
          WHERE id=@id AND workspace_id=@ws;
          """;
      Add(update, "@status", run.Status.ToString());
      Add(update, "@started", run.StartedAt is { } started ? Format(started) : null);
      Add(update, "@ended", run.EndedAt is { } ended ? Format(ended) : null);
      Add(update, "@session", run.SessionId);
      Add(update, "@fingerprint", run.ScriptFingerprint);
      Add(update, "@exit", run.ExitValue);
      Add(update, "@id", run.Id);
      Add(update, "@ws", _workspaceId);
      return await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 0
          ? Result.Failure<WorkflowRun>(RunNotFound(run.Id))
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
      await using SqliteConnection connection = _database.Open();
      await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
#pragma warning restore CA2007

      if (!await RunExistsAsync(connection, transaction, runId, ct).ConfigureAwait(false))
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<WorkflowNodeState>(RunNotFound(runId));
      }

      using (SqliteCommand upsert = connection.CreateCommand())
      {
        upsert.Transaction = transaction;
        // REPLACING RATHER THAN APPENDING: a node re-runs after an interruption, and the
        // record must show where it stands now rather than every attempt it made.
        upsert.CommandText = """
            INSERT INTO workflow_nodes (run_id, action_id, status, started_at, ended_at, detail)
            VALUES (@run, @action, @status, @started, @ended, @detail)
            ON CONFLICT (run_id, action_id) DO UPDATE SET
                status=excluded.status, started_at=excluded.started_at,
                ended_at=excluded.ended_at, detail=excluded.detail;
            """;
        Add(upsert, "@run", runId);
        Add(upsert, "@action", node.ActionId);
        Add(upsert, "@status", node.Status.ToString());
        Add(upsert, "@started", node.StartedAt is { } started ? Format(started) : null);
        Add(upsert, "@ended", node.EndedAt is { } ended ? Format(ended) : null);
        Add(upsert, "@detail", node.Detail);
        _ = await upsert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
      }

      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(node);
    }
    catch (SqliteException ex)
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
      await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
      return Result.Success(await ReadNodesAsync(connection, runId, ct).ConfigureAwait(false));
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
      SqliteConnection connection, int runId, CancellationToken ct)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = """
        SELECT action_id, status, started_at, ended_at, detail
        FROM workflow_nodes
        WHERE run_id=@run
        ORDER BY started_at IS NULL, started_at, rowid;
        """;
    Add(command, "@run", runId);
    List<WorkflowNodeState> nodes = [];
    using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
    while (await reader.ReadAsync(ct).ConfigureAwait(false))
    {
      string rawStatus = reader.GetString(1);
      if (!TryParseNodeStatus(rawStatus, out WorkflowNodeStatus status))
      {
        // A node row outside its enum cannot be rendered as a number; the run it belongs to
        // already records what happened, so the row is dropped rather than invented.
        continue;
      }

      string actionId = reader.GetString(0);
      DateTimeOffset? startedAt = await reader.IsDBNullAsync(2, ct).ConfigureAwait(false)
          ? null
          : ParseTimestamp(reader.GetString(2));
      DateTimeOffset? endedAt = await reader.IsDBNullAsync(3, ct).ConfigureAwait(false)
          ? null
          : ParseTimestamp(reader.GetString(3));
      string? detail = await reader.IsDBNullAsync(4, ct).ConfigureAwait(false)
          ? null
          : reader.GetString(4);
      nodes.Add(WorkflowNodeState.Checked(actionId, status, startedAt, endedAt, detail));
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
      await using SqliteConnection connection = _database.Open();
      await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
#pragma warning restore CA2007

      if (!await RunExistsAsync(connection, transaction, runId, ct).ConfigureAwait(false))
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<WorkflowStepState>(RunNotFound(runId));
      }

      // THE ORDINAL IS THE SCRIPT'S ORDER, and a call that re-runs keeps the place it already
      // holds so a replay still walks the journal the way the script walks its calls.
      int ordinal;
      using (SqliteCommand position = connection.CreateCommand())
      {
        position.Transaction = transaction;
        position.CommandText = """
            SELECT COALESCE((SELECT ordinal FROM workflow_steps WHERE run_id=@run AND step_id=@step),
                (SELECT COALESCE(MAX(ordinal), -1) + 1 FROM workflow_steps WHERE run_id=@run));
            """;
        Add(position, "@run", runId);
        Add(position, "@step", recorded.StepId);
        ordinal = Convert.ToInt32(await position.ExecuteScalarAsync(ct).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
      }

      using (SqliteCommand upsert = connection.CreateCommand())
      {
        upsert.Transaction = transaction;
        // REPLACING RATHER THAN APPENDING: a call recorded as failed re-executes on resume, and
        // the record must show where that call stands now rather than every attempt it made.
        upsert.CommandText = """
            INSERT INTO workflow_steps (run_id, step_id, kind, status, value_json, started_at,
                ended_at, detail, ordinal)
            VALUES (@run, @step, @kind, @status, @value, @started, @ended, @detail, @ordinal)
            ON CONFLICT (run_id, step_id) DO UPDATE SET
                kind=excluded.kind, status=excluded.status, value_json=excluded.value_json,
                started_at=excluded.started_at, ended_at=excluded.ended_at,
                detail=excluded.detail, ordinal=excluded.ordinal;
            """;
        Add(upsert, "@run", runId);
        Add(upsert, "@step", recorded.StepId);
        Add(upsert, "@kind", recorded.Kind.ToString());
        Add(upsert, "@status", recorded.Status.ToString());
        Add(upsert, "@value", recorded.Value);
        Add(upsert, "@started", recorded.StartedAt is { } started ? Format(started) : null);
        Add(upsert, "@ended", recorded.EndedAt is { } ended ? Format(ended) : null);
        Add(upsert, "@detail", recorded.Detail);
        Add(upsert, "@ordinal", ordinal);
        _ = await upsert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
      }

      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(recorded);
    }
    catch (SqliteException ex)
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
      await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
      return Result.Success(await ReadJournalAsync(connection, runId, ct).ConfigureAwait(false));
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
  private static async Task<WorkflowJournal> ReadJournalAsync(SqliteConnection connection,
      int runId, CancellationToken ct)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = """
        SELECT step_id, kind, status, value_json, started_at, ended_at, detail
        FROM workflow_steps
        WHERE run_id=@run
        ORDER BY ordinal;
        """;
    Add(command, "@run", runId);
    List<WorkflowStepState> steps = [];
    using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
    while (await reader.ReadAsync(ct).ConfigureAwait(false))
    {
      if (!TryParseStepKind(reader.GetString(1), out WorkflowStepKind kind)
          || !TryParseNodeStatus(reader.GetString(2), out WorkflowNodeStatus status))
      {
        continue;
      }

      string stepId = reader.GetString(0);
      string? value = await reader.IsDBNullAsync(3, ct).ConfigureAwait(false)
          ? null
          : reader.GetString(3);
      DateTimeOffset? startedAt = await reader.IsDBNullAsync(4, ct).ConfigureAwait(false)
          ? null
          : ParseTimestamp(reader.GetString(4));
      DateTimeOffset? endedAt = await reader.IsDBNullAsync(5, ct).ConfigureAwait(false)
          ? null
          : ParseTimestamp(reader.GetString(5));
      string? detail = await reader.IsDBNullAsync(6, ct).ConfigureAwait(false)
          ? null
          : reader.GetString(6);
      steps.Add(WorkflowStepState.Checked(stepId, kind, status, value, startedAt, endedAt, detail));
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
      await using SqliteConnection connection = _database.Open();
      await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
#pragma warning restore CA2007

      if (!await RunExistsAsync(connection, transaction, runId, ct).ConfigureAwait(false))
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<WorkflowRunLogEntry>(RunNotFound(runId));
      }

      using (SqliteCommand insert = connection.CreateCommand())
      {
        insert.Transaction = transaction;
        // APPENDED, NOT UPSERTED: the log is what a person reads, so a step that re-runs on a
        // resume contributes a second line rather than overwriting the first.
        insert.CommandText = """
            INSERT INTO workflow_run_log (run_id, at, kind, text, step_id)
            VALUES (@run, @at, @kind, @text, @step);
            """;
        Add(insert, "@run", runId);
        Add(insert, "@at", Format(entry.At));
        Add(insert, "@kind", entry.Kind.ToString());
        Add(insert, "@text", entry.Text);
        Add(insert, "@step", entry.StepId);
        _ = await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
      }

      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(entry);
    }
    catch (SqliteException ex)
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
      await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
      return Result.Success(await ReadRunLogAsync(connection, runId, ct).ConfigureAwait(false));
    }
    catch (SqliteException ex)
    {
      return Result.Failure<IReadOnlyList<WorkflowRunLogEntry>>(Unavailable(ex));
    }
  }

  /// <summary>A run's log in the order it was written.
  ///     <para>A ROW OUTSIDE ITS ENUM IS SKIPPED, not rendered as a number and not thrown over:
  ///     one unreadable line must not blank the log a reader is looking at.</para></summary>
  private static async Task<IReadOnlyList<WorkflowRunLogEntry>> ReadRunLogAsync(
      SqliteConnection connection, int runId, CancellationToken ct)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = """
        SELECT at, kind, text, step_id
        FROM workflow_run_log
        WHERE run_id=@run
        ORDER BY id;
        """;
    Add(command, "@run", runId);
    List<WorkflowRunLogEntry> lines = [];
    using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
    while (await reader.ReadAsync(ct).ConfigureAwait(false))
    {
      if (!TryParseLogKind(reader.GetString(1), out WorkflowRunLogKind kind))
      {
        continue;
      }

      DateTimeOffset at = ParseTimestamp(reader.GetString(0));
      string text = reader.GetString(2);
      string? stepId = await reader.IsDBNullAsync(3, ct).ConfigureAwait(false)
          ? null
          : reader.GetString(3);
      lines.Add(new WorkflowRunLogEntry(at, kind, text, stepId));
    }

    return lines;
  }

  private async Task<(WorkflowRow? Row, string? Reason)> ReadAsync(SqliteConnection connection,
      int id, CancellationToken ct)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = """
        SELECT id, name, description, yaml, version, evidence_json, max_concurrency, created_at,
            updated_at, script_path
        FROM workflows
        WHERE id=@id AND workspace_id=@ws;
        """;
    Add(command, "@id", id);
    Add(command, "@ws", _workspaceId);
    using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
    if (!await reader.ReadAsync(ct).ConfigureAwait(false))
    {
      return (null, null);
    }

    return TryReadRow(reader, out WorkflowRow? row, out string? reason) ? (row, null) : (null, reason);
  }

  private async Task<(RunRow? Row, string? Reason)> ReadRunAsync(SqliteConnection connection,
      int id, CancellationToken ct)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = """
        SELECT id, workflow_id, definition_version, status, started_at, ended_at,
            session_id, script_fingerprint, exit_value
        FROM workflow_runs
        WHERE id=@id AND workspace_id=@ws;
        """;
    Add(command, "@id", id);
    Add(command, "@ws", _workspaceId);
    using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
    if (!await reader.ReadAsync(ct).ConfigureAwait(false))
    {
      return (null, null);
    }

    return TryReadRunRow(reader, out RunRow? row, out string? reason) ? (row, null) : (null, reason);
  }

  private async Task<bool> DefinitionExistsAsync(SqliteConnection connection,
      SqliteTransaction transaction, int workflowId, CancellationToken ct)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.Transaction = transaction;
    command.CommandText = "SELECT COUNT(*) FROM workflows WHERE id=@id AND workspace_id=@ws;";
    Add(command, "@id", workflowId);
    Add(command, "@ws", _workspaceId);
    return Convert.ToInt64(await command.ExecuteScalarAsync(ct).ConfigureAwait(false),
        CultureInfo.InvariantCulture) > 0;
  }

  private async Task<bool> RunExistsAsync(SqliteConnection connection, SqliteTransaction transaction,
      int runId, CancellationToken ct)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.Transaction = transaction;
    command.CommandText = "SELECT COUNT(*) FROM workflow_runs WHERE id=@id AND workspace_id=@ws;";
    Add(command, "@id", runId);
    Add(command, "@ws", _workspaceId);
    return Convert.ToInt64(await command.ExecuteScalarAsync(ct).ConfigureAwait(false),
        CultureInfo.InvariantCulture) > 0;
  }

  private async Task<int?> CurrentVersionAsync(SqliteConnection connection,
      SqliteTransaction transaction, int workflowId, CancellationToken ct)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.Transaction = transaction;
    command.CommandText = "SELECT version FROM workflows WHERE id=@id AND workspace_id=@ws;";
    Add(command, "@id", workflowId);
    Add(command, "@ws", _workspaceId);
    using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
    return await reader.ReadAsync(ct).ConfigureAwait(false) ? reader.GetInt32(0) : null;
  }

  private static bool TryReadRow(SqliteDataReader reader, [NotNullWhen(true)] out WorkflowRow? row,
      [NotNullWhen(false)] out string? reason)
  {
    int id = reader.GetInt32(0);
    string name = reader.GetString(1);
    string yaml = reader.GetString(3);
    int version = reader.GetInt32(4);
    int concurrency = reader.GetInt32(6);
    if (string.IsNullOrWhiteSpace(name))
    {
      row = null;
      reason = "the name is blank";
      return false;
    }

    if (string.IsNullOrWhiteSpace(yaml))
    {
      row = null;
      reason = "the yaml is blank";
      return false;
    }

    if (version < WorkflowDefinition.FirstVersion)
    {
      row = null;
      reason = $"version {version} is below the first version a saved definition carries";
      return false;
    }

    if (concurrency < 1)
    {
      row = null;
      reason = $"max_concurrency is {concurrency}; it must be at least 1";
      return false;
    }

    row = new WorkflowRow(
        id,
        name,
        reader.IsDBNull(2) ? null : reader.GetString(2),
        yaml,
        version,
        reader.IsDBNull(5) ? null : reader.GetString(5),
        concurrency,
        ParseTimestamp(reader.GetString(7)),
        ParseTimestamp(reader.GetString(8)),
        reader.IsDBNull(9) ? null : reader.GetString(9));
    reason = null;
    return true;
  }

  private static bool TryReadRunRow(SqliteDataReader reader, [NotNullWhen(true)] out RunRow? row,
      [NotNullWhen(false)] out string? reason)
  {
    string rawStatus = reader.GetString(3);
    if (!TryParseRunStatus(rawStatus, out WorkflowRunStatus status))
    {
      row = null;
      reason = UnknownStatusReason("status", rawStatus);
      return false;
    }

    row = new RunRow(
        reader.GetInt32(0),
        reader.GetInt32(1),
        reader.GetInt32(2),
        status,
        reader.IsDBNull(4) ? null : ParseTimestamp(reader.GetString(4)),
        reader.IsDBNull(5) ? null : ParseTimestamp(reader.GetString(5)),
        reader.IsDBNull(6) ? null : reader.GetString(6),
        reader.IsDBNull(7) ? null : reader.GetString(7),
        reader.IsDBNull(8) ? null : reader.GetString(8));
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

  private static DateTimeOffset ParseTimestamp(string value)
      => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

  private static string Format(DateTimeOffset value)
      => value.ToString("o", CultureInfo.InvariantCulture);

  private static DomainError NotFound(int id)
      => new("WorkflowNotFound", $"workflow #{id} was not found in this workspace.");

  private static DomainError RunNotFound(int id)
      => new("RunNotFound", $"run #{id} was not found in this workspace.");

  private static DomainError Corrupt(int id, string reason)
      => new("CorruptWorkflowRow", $"workflow #{id} could not be read: {reason}");

  private static DomainError Unavailable(SqliteException ex)
      => new("StorageUnavailable", $"the workflow store could not complete the operation: {ex.Message}");

  private static void Add(SqliteCommand command, string name, object? value)
      => command.Parameters.AddWithValue(name, value ?? DBNull.Value);

  /// <summary>Internal read model mirroring the workflows row before hydration.</summary>
  private sealed record WorkflowRow(int Id, string Name, string? Description, string Yaml, int Version,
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
  private sealed record RunRow(int Id, int WorkflowId, int DefinitionVersion, WorkflowRunStatus Status,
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
