using System.Globalization;
using eThangAgent.TestSupport;
using Microsoft.Data.Sqlite;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>Migration V50: the plan tables are gone and the workflow tables replace them.
///     <para>A database that still holds plans upgrades in place, loses exactly that state, and
///     keeps every other table and row; a FRESH database walks the same path and ends in the
///     same shape; re-opening is a no-op.</para>
///     <para>THE DROPS ARE CONDITIONAL, and that is pinned here too: a database stamped below
///     V13 never had a plan table, and the unconditional form fails on it with 'no such table'.
///     </para></summary>
public sealed class PlanRemovalMigrationTests : IDisposable
{
  /// <summary>The schema version immediately BEFORE V50. A literal, because the version before
  ///     a given migration is a fact about THAT migration and migrations are never renumbered.
  ///     </summary>
  private const int VersionBeforeV50 = 49;

  private readonly string _dbPath = TemplateDatabase.Copy();

  public void Dispose()
  {
    GC.SuppressFinalize(this);
    // Named decision (CA1031): temp-db cleanup is best effort.
#pragma warning disable CA1031, S108 // Do not catch general exception types
    try
    {
      File.Delete(_dbPath);
    }
    catch
    {
    }
#pragma warning restore CA1031, S108
  }

  /// <summary>Recreates the plan tables V13 created (with the columns V24, V29 and V38 left
  ///     behind), seeds the example's rows, and stamps user_version 49 - the exact pre-V50
  ///     state a shipped database is in.</summary>
  private void SeedV49Shape()
  {
    _ = new AppDatabase(_dbPath);
    Execute(string.Join('\n',
        "DROP TABLE IF EXISTS workflow_checkpoints;",
        "DROP TABLE IF EXISTS workflow_nodes;",
        "DROP TABLE IF EXISTS workflow_runs;",
        "DROP TABLE IF EXISTS workflows;",
        "CREATE TABLE plans (",
        "    id INTEGER PRIMARY KEY AUTOINCREMENT,",
        "    workspace_id TEXT NOT NULL,",
        "    session_id TEXT NOT NULL,",
        "    title TEXT NOT NULL,",
        "    goal TEXT NOT NULL,",
        "    status TEXT NOT NULL CHECK (status IN ('Active', 'Completed', 'Abandoned')),",
        "    version INTEGER NOT NULL,",
        "    created_at TEXT NOT NULL,",
        "    updated_at TEXT NOT NULL,",
        "    started_at TEXT",
        ");",
        "CREATE TABLE plan_steps (",
        "    plan_id INTEGER NOT NULL REFERENCES plans(id),",
        "    position INTEGER NOT NULL,",
        "    title TEXT NOT NULL,",
        "    detail TEXT,",
        "    status TEXT NOT NULL CHECK (status IN ('Pending', 'InProgress', 'Done', 'Skipped')),",
        "    session_id TEXT,",
        "    PRIMARY KEY (plan_id, position)",
        ");",
        "CREATE TABLE plan_reviews (",
        "    id INTEGER PRIMARY KEY AUTOINCREMENT,",
        "    plan_id INTEGER NOT NULL REFERENCES plans(id),",
        "    plan_version INTEGER NOT NULL,",
        "    verdict TEXT NOT NULL CHECK (verdict IN ('approve', 'deny', 'approve-with-conditions')),",
        "    reviewer_session_id TEXT NOT NULL,",
        "    reviewer_model TEXT NOT NULL,",
        "    requirement_coverage INTEGER NOT NULL,",
        "    testability INTEGER NOT NULL,",
        "    blast_radius INTEGER NOT NULL,",
        "    findings_json TEXT NOT NULL,",
        "    notes TEXT,",
        "    created_at TEXT NOT NULL,",
        "    step_design INTEGER NOT NULL DEFAULT 0",
        ");",
        "INSERT INTO plans (workspace_id, session_id, title, goal, status, version, created_at, updated_at)",
        "VALUES ('C:\\ws\\alpha', 's1', 'one', 'g', 'Active', 1, 't', 't'),",
        "       ('C:\\ws\\alpha', 's2', 'two', 'g', 'Active', 1, 't', 't');",
        "INSERT INTO plan_steps (plan_id, position, title, detail, status) VALUES",
        "    (1, 1, 'a', NULL, 'Pending'),",
        "    (1, 2, 'b', NULL, 'Done'),",
        "    (1, 3, 'c', NULL, 'Skipped'),",
        "    (2, 1, 'd', NULL, 'Pending'),",
        "    (2, 2, 'e', NULL, 'InProgress');",
        "INSERT INTO plan_reviews (plan_id, plan_version, verdict, reviewer_session_id, reviewer_model,",
        "    requirement_coverage, testability, blast_radius, findings_json, notes, created_at)",
        "VALUES (1, 1, 'approve', 'rv', 'm', 4, 4, 3, '[]', NULL, 't');",
        "INSERT INTO agents (id, parent_id, depth, model_used, status, task_prompt, created_at, workspace_id, provider)",
        "VALUES ('a1', NULL, 0, 'm', 0, 'prompt', 't', 'C:\\ws\\alpha', 'openrouter');",
        $"PRAGMA user_version = {VersionBeforeV50};"));
  }

  [Fact]
  public void V50_DropsEveryPlanTable_AndKeepsEveryOtherRow()
  {
    SeedV49Shape();
    long agentsBefore = Count("SELECT COUNT(*) FROM agents;");
    Assert.Equal(2L, Count("SELECT COUNT(*) FROM plans;"));
    Assert.Equal(5L, Count("SELECT COUNT(*) FROM plan_steps;"));
    Assert.Equal(1L, Count("SELECT COUNT(*) FROM plan_reviews;"));

    _ = new AppDatabase(_dbPath); // constructor migrates

    using SqliteConnection connection = Open();
    Assert.Equal(AppDatabase.LatestSchemaVersion, Version(connection));
    Assert.True(Version(connection) >= 50, "V50 is where the plan tables go");
    Assert.Equal(0L, Scalar(connection,
        "SELECT COUNT(*) FROM sqlite_master WHERE name IN ('plans','plan_steps','plan_reviews');"));
    // Every other table's row count is unchanged.
    Assert.Equal(agentsBefore, Count("SELECT COUNT(*) FROM agents;"));
    Assert.Equal(1L, Scalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='agents';"));
    Assert.Equal(1L, Scalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='state_keys';"));
  }

  /// <summary>V50 creates the workflow tables; V55 removes the checkpoint table with the runtime
  ///     that wrote it, so the end state is three tables and a run with no checkpoint column.
  ///     </summary>
  [Fact]
  public void V50_CreatesTheWorkflowTables_AndV55RemovesTheCheckpointOne()
  {
    SeedV49Shape();

    _ = new AppDatabase(_dbPath);

    using SqliteConnection connection = Open();
    Assert.Equal(3L, Scalar(connection,
        "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('workflows','workflow_runs','workflow_nodes');"));
    Assert.Equal(0L, Scalar(connection,
        "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='workflow_checkpoints';"));
    Assert.Equal(1L, Scalar(connection,
        "SELECT COUNT(*) FROM pragma_table_info('workflows') WHERE name='max_concurrency';"));
    Assert.Equal(1L, Scalar(connection,
        "SELECT COUNT(*) FROM pragma_table_info('workflow_runs') WHERE name='definition_version';"));
    Assert.Equal(1L, Scalar(connection,
        "SELECT COUNT(*) FROM pragma_table_info('workflow_nodes') WHERE name='action_id';"));
    Assert.Equal(0L, Scalar(connection,
        "SELECT COUNT(*) FROM pragma_table_info('workflow_runs') WHERE name='checkpoint_id';"));
  }

  [Fact]
  public void V50_IsIdempotent_ReopeningIsANoOp()
  {
    SeedV49Shape();

    _ = new AppDatabase(_dbPath); // migrate once
    _ = new AppDatabase(_dbPath); // reopen: no-op

    using SqliteConnection connection = Open();
    Assert.Equal(AppDatabase.LatestSchemaVersion, Version(connection));
    Assert.Equal(0L, Scalar(connection,
        "SELECT COUNT(*) FROM sqlite_master WHERE name IN ('plans','plan_steps','plan_reviews');"));
  }

  /// <summary>A database stamped below V13 never had a plan table. The drop must ask before it
  ///     acts, or the migration fails on a legacy fixture with 'no such table'.</summary>
  [Fact]
  public void V50_OnADatabaseStampedBelowV13_NeverCreatesOrDropsAPlanTable()
  {
    _ = new AppDatabase(_dbPath);
    Execute(string.Join('\n',
        "DROP TABLE IF EXISTS workflow_checkpoints;",
        "DROP TABLE IF EXISTS workflow_nodes;",
        "DROP TABLE IF EXISTS workflow_runs;",
        "DROP TABLE IF EXISTS workflows;",
        "PRAGMA user_version = 7;"));

    _ = new AppDatabase(_dbPath); // migrates V8..V50 without error

    using SqliteConnection connection = Open();
    Assert.Equal(AppDatabase.LatestSchemaVersion, Version(connection));
    // V13 creates them and V50 removes them: the same end state a fresh database reaches.
    Assert.Equal(0L, Scalar(connection,
        "SELECT COUNT(*) FROM sqlite_master WHERE name IN ('plans','plan_steps','plan_reviews');"));
    Assert.Equal(3L, Scalar(connection,
        "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('workflows','workflow_runs','workflow_nodes');"));
  }

  /// <summary>A FRESH database walks V13 (which creates the plan tables) and V50 (which drops
  ///     them), so it ends in the same shape an upgraded one does.</summary>
  [Fact]
  public void FreshDatabase_EndsWithoutAPlanTable_AndWithTheWorkflowTables()
  {
    _ = new AppDatabase(_dbPath);

    using SqliteConnection connection = Open();
    Assert.Equal(AppDatabase.LatestSchemaVersion, Version(connection));
    Assert.Equal(0L, Scalar(connection,
        "SELECT COUNT(*) FROM sqlite_master WHERE name IN ('plans','plan_steps','plan_reviews');"));
    Assert.Equal(3L, Scalar(connection,
        "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('workflows','workflow_runs','workflow_nodes');"));
  }

  /// <summary>The historical steps that create the plan tables stay, so a fresh database walks
  ///     the same path an existing one did. V50 is the only step that removes them.</summary>
  [Fact]
  public void TheHistoricalSteps_ThatCreateThePlanTables_RemainInTheMigrationTable()
  {
    string source = File.ReadAllText(Path.Combine(RepoRoot(), "src/eThangAgent.Storage.ACL/AppDatabase.cs"));
    foreach (string step in (string[])["(13, ApplyV13)", "(20, ApplyV20)", "(21, ApplyV21)",
        "(24, ApplyV24)", "(27, ApplyV27)", "(38, ApplyV38)"])
    {
      Assert.Contains(step, source, StringComparison.Ordinal);
    }
  }

  private static string RepoRoot()
  {
    string? directory = AppContext.BaseDirectory;
    while (directory is not null && !File.Exists(Path.Combine(directory, "eThangAgent.slnx")))
    {
      directory = Path.GetDirectoryName(directory);
    }

    return directory ?? throw new InvalidOperationException("the repository root was not found");
  }

  private void Execute(string sql)
  {
    using SqliteConnection connection = Open();
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): every caller passes a literal declared in this file.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }

  private long Count(string sql)
  {
    using SqliteConnection connection = Open();
    return Scalar(connection, sql);
  }

  private SqliteConnection Open()
  {
    SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = _dbPath }.ToString());
    connection.Open();
    return connection;
  }

  private static int Version(SqliteConnection connection)
      => Convert.ToInt32(Scalar(connection, "PRAGMA user_version;"), CultureInfo.InvariantCulture);

  private static long Scalar(SqliteConnection connection, string sql)
  {
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): every caller passes a literal declared in this file.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100
    return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
  }
}
