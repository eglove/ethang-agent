using System.Globalization;
using eThangAgent.Storage.ACL.Ef;
using eThangAgent.ToolDomain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace eThangAgent.Storage.ACL;

/// <summary>Single app-owned SQLite database. One database serves many workspaces —
///     rows are keyed by workspace id.
///     <para>SCHEMA CHANGES ARE EF CORE MIGRATIONS. The hand-written migration table below is
///     frozen: it built every database that existed before the handover and stays only to
///     upgrade a file that predates it. A database is brought to the baseline schema by that
///     table, the baseline is recorded as applied, and every change after it is an EF Core
///     migration applied by <c>Database.Migrate()</c>.</para></summary>
public sealed class AppDatabase : IDbContextFactory<AppDbContext>
{
  private readonly string _connectionString;
  private readonly string _readOnlyConnectionString;
  private readonly DbContextOptions<AppDbContext> _contextOptions;
  private readonly DbContextOptions<AppDbContext> _readOnlyContextOptions;

  /// <summary>Process-wide migration gate. Containers may be constructed concurrently
  ///     (one per session), and two Migrate() passes over the same file must not
  ///     interleave: user_version is read before the schema change, so a concurrent
  ///     pass can re-apply a migration the other just committed. SQLite serializes
  ///     writers at the file level, but not the check-then-apply pair. The EF Core half needs
  ///     no help here: <c>Database.Migrate()</c> takes its own lock row, which serializes a
  ///     migration across processes as well as within this one.</summary>
  private static readonly SemaphoreSlim MigrationGate = new(1, 1);

  /// <summary>The resolved database file path (the host scratch/launch contract).
  ///     Empty when the database is in-memory.</summary>
  public string DatabasePath { get; }

  public AppDatabase(string? databasePath = null)
      : this(ResolveDatabasePath(databasePath), migrate: true)
  {
  }

  /// <summary>Opens an EXISTING app database WITHOUT migrating it: the app owns the
  ///     schema, and a GUEST that migrates takes a schema-level lock on a file the app
  ///     may be writing. On a busy database that lock times out and the migration read
  ///     fails with "database is locked" — which the conversation host swallowed, so every
  ///     root turn was refused with "this conversation host is not bound to a root
  ///     session" instead of the real cause (2026-10-22).
  ///     <para>A missing file is a NAMED error, never a silent creation: the caller that
  ///     owns the schema creates it (and migrates it) with the ordinary constructor.</para></summary>
  public static AppDatabase OpenExisting(string databasePath)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

    return File.Exists(databasePath)
        ? new AppDatabase(databasePath, migrate: false)
        : throw new InvalidOperationException(
            $"the app database '{databasePath}' does not exist; the owner creates it, a guest never does.");
  }

  /// <summary>The database file an instance talks to: the explicit path, else the
  ///     environment override, else the app-owned default location. The design-time tooling
  ///     resolves through this same rule, so a generated migration describes the file the app
  ///     actually opens.</summary>
  /// <param name="databasePath">An explicit path, or null to resolve the default.</param>
  /// <returns>The absolute path of the app database file.</returns>
  public static string ResolveDatabasePath(string? databasePath = null)
    => databasePath
        ?? Environment.GetEnvironmentVariable("ETHANG_AGENT_DB")
        ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "eThangAgent", "eThangAgent.db");

  private AppDatabase(string path, bool migrate)
  {
    _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    SqliteConnectionStringBuilder builder = new() { DataSource = path };
    DatabasePath = path;
    _connectionString = builder.ToString();
    builder.Mode = SqliteOpenMode.ReadOnly;
    _readOnlyConnectionString = builder.ToString();
    _contextOptions = new DbContextOptionsBuilder<AppDbContext>()
        .UseSqlite(_connectionString)
        .Options;
    _readOnlyContextOptions = new DbContextOptionsBuilder<AppDbContext>()
        .UseSqlite(_readOnlyConnectionString)
        .Options;
    if (migrate)
    {
      MigrationGate.Wait();
      try
      {
        Migrate();
      }
      finally
      {
        _ = MigrationGate.Release();
      }
    }
  }

  public SqliteConnection Open()
  {
    SqliteConnection connection = new(_connectionString);
    connection.Open();
    return connection;
  }

  /// <summary>Read-only connection for self-inspection (the db_schema / db_query
  ///     tools). SQLite rejects every write at the engine level, so even a statement
  ///     that slips past the domain's lexical gate cannot mutate the database. The
  ///     file always exists: the constructor migrates before any caller runs.</summary>
  public SqliteConnection OpenReadOnly()
  {
    SqliteConnection connection = new(_readOnlyConnectionString);
    connection.Open();
    return connection;
  }

  /// <summary>A context over the app database. One per operation: a context is not
  ///     thread-safe and holds change tracking, and the stores open one per call exactly as
  ///     they opened a connection per call.</summary>
  /// <returns>A context the caller disposes.</returns>
  public AppDbContext CreateDbContext() => new(_contextOptions);

  /// <summary>A context over the READ-ONLY connection: SQLite rejects every write at the engine
  ///     level, so a read model that measures the ledger cannot mutate it, whatever the query
  ///     says. Same rule as <see cref="OpenReadOnly"/>.</summary>
  /// <returns>A context the caller disposes.</returns>
  public AppDbContext CreateReadOnlyContext() => new(_readOnlyContextOptions);

  /// <summary>The version the legacy migration table ends at. FROZEN: the table below built
  ///     every database that existed before EF Core took the schema over, and it stays only to
  ///     upgrade a file that predates the handover. New schema changes are EF Core migrations
  ///     and never extend this table. <see cref="Migrate"/> refuses to run when the constant and
  ///     the table disagree, so the two cannot drift while the table is still reachable.</summary>
  public const int LatestSchemaVersion = 59;

  /// <summary>The EF Core migration that stands for the schema the legacy table produces. It is
  ///     recorded as applied without running, because the schema it describes is already there;
  ///     every migration after it is a real change EF applies itself.</summary>
  public const string BaselineMigrationId = "20261210174246_InitialCreate";

  /// <summary>The EF Core release recorded beside the baseline row in the history table.</summary>
  public const string EfProductVersion = "11.0.1";

  /// <summary>The ordered migration table: one entry per schema version, in application
  ///     order. The runner walks it top to bottom, re-reading user_version before each
  ///     step so a partially-migrated database resumes at exactly the right step.</summary>
  private static readonly (int Version, Action<SqliteConnection> Apply)[] MigrationSteps =
  [
    (1, ApplyV1),
    (2, ApplyV2),
    (3, ApplyV3),
    (4, ApplyV4),
    (5, ApplyV5),
    (6, ApplyV6),
    (7, ApplyV7),
    (8, ApplyV8),
    (9, ApplyV9),
    (10, ApplyV10),
    (11, ApplyV11),
    (12, ApplyV12),
    (13, ApplyV13),
    (14, ApplyV14),
    (15, ApplyV15),
    (16, ApplyV16),
    (17, ApplyV17),
    (18, ApplyV18),
    (19, ApplyV19),
    (20, ApplyV20),
    (21, ApplyV21),
    (22, ApplyV22),
    (23, ApplyV23),
    (24, ApplyV24),
    (25, ApplyV25),
    (26, ApplyV26),
    (27, ApplyV27),
    (28, ApplyV28),
    (29, ApplyV29),
    (30, ApplyV30),
    (31, ApplyV31),
    (32, ApplyV32),
    (33, ApplyV33),
    (34, ApplyV34),
    (35, ApplyV35),
    (36, ApplyV36),
    (37, ApplyV37),
    (38, ApplyV38),
    (39, ApplyV39),
    (40, ApplyV40),
    (41, ApplyV41),
    (42, ApplyV42),
    (43, ApplyV43),
    (44, ApplyV44),
    (45, ApplyV45),
    (46, ApplyV46),
    (47, ApplyV47),
    (48, ApplyV48),
    (49, ApplyV49),
    (50, ApplyV50),
    (51, ApplyV51),
    (52, ApplyV52),
    (53, ApplyV53),
    (54, ApplyV54),
    (55, ApplyV55),
    (56, ApplyV56),
    (57, ApplyV57),
    (58, ApplyV58),
    (59, ApplyV59),
  ];

  private void Migrate()
  {
    // A programmer error, not an expected failure: the declared version and the table
    // must agree, or a database would migrate to a version this build does not claim.
    if (MigrationSteps[^1].Version != LatestSchemaVersion)
    {
      throw new InvalidOperationException(
          $"the migration table ends at V{MigrationSteps[^1].Version} but LatestSchemaVersion is {LatestSchemaVersion}; update both in the same change.");
    }

    using (SqliteConnection connection = Open())
    {
      foreach ((int version, Action<SqliteConnection> apply) in MigrationSteps)
      {
        ApplyIfPending(connection, version, apply);
      }
    }

    AdoptEfMigrations();
  }

  /// <summary>Hands the schema over to EF Core: the history table is created if missing, the
  ///     baseline is recorded as already applied, and EF applies whatever comes after it.
  ///     <para>THE BASELINE IS STAMPED, NEVER RUN. A database reaching this point is at the
  ///     schema the baseline describes, whether the legacy table just built it or found it
  ///     built; running the baseline's DDL would fail on tables that already exist. A database
  ///     that has never been created reaches here through the same path, so there is exactly
  ///     one way a schema comes into being.</para></summary>
  private void AdoptEfMigrations()
  {
    using AppDbContext context = CreateDbContext();
    IHistoryRepository history = context.GetService<IHistoryRepository>();
    _ = context.Database.ExecuteSqlRaw(history.GetCreateIfNotExistsScript());
    if (!history.Exists())
    {
      _ = context.Database.ExecuteSqlRaw(
          history.GetInsertScript(new HistoryRow(BaselineMigrationId, EfProductVersion)));
    }

    context.Database.Migrate();
  }

  private static void ApplyIfPending(SqliteConnection connection, int version, Action<SqliteConnection> apply)
  {
    if (GetVersion(connection) < version)
    {
      apply(connection);
      SetVersion(connection, version);
    }
  }

  private static int GetVersion(SqliteConnection connection)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "PRAGMA user_version;";
    return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
  }

  private static void SetVersion(SqliteConnection connection, int version)
  {
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100, S2077): value is a constant integer from our own migration
    // table, never user input. PRAGMA does not accept parameters, hence the interpolation.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
#pragma warning disable S2077 // Use a parameterized query instead of string formatting
    command.CommandText = $"PRAGMA user_version = {version};";
#pragma warning restore S2077 // Use a parameterized query instead of string formatting
#pragma warning restore CA2100 // Review SQL query for security vulnerabilities
    _ = command.ExecuteNonQuery();
  }

  private static void ApplyV1(SqliteConnection connection)
  {
    string sql = """
            CREATE TABLE IF NOT EXISTS state_keys (
                workspace_id TEXT NOT NULL,
                ns           TEXT NOT NULL,
                name         TEXT NOT NULL,
                value        TEXT NOT NULL,
                version      INTEGER NOT NULL,
                updated_at   TEXT NOT NULL,
                PRIMARY KEY (workspace_id, ns, name)
            );
            CREATE TABLE IF NOT EXISTS transitions (
                id            TEXT PRIMARY KEY,
                workspace_id  TEXT NOT NULL,
                from_state    TEXT NOT NULL,
                to_state      TEXT NOT NULL,
                summary       TEXT NOT NULL,
                evidence_json TEXT NOT NULL,
                status        TEXT NOT NULL,
                created_at    TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_transitions_ws_status ON transitions (workspace_id, status);
            CREATE TABLE IF NOT EXISTS state_events (
                id           INTEGER PRIMARY KEY AUTOINCREMENT,
                workspace_id TEXT NOT NULL,
                kind         TEXT NOT NULL,
                payload_json TEXT NOT NULL,
                occurred_at  TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_state_events_ws ON state_events (workspace_id, id);
            """;
    using SqliteTransaction transaction = connection.BeginTransaction();
    using SqliteCommand command = connection.CreateCommand();
    command.Transaction = transaction;
    command.CommandText = sql;
    _ = command.ExecuteNonQuery();
    transaction.Commit();
  }

  private static void ApplyV2(SqliteConnection connection)
  {
    string sql = """
            CREATE TABLE IF NOT EXISTS agents (
                id             TEXT PRIMARY KEY,
                parent_id      TEXT NULL,
                depth          INTEGER NOT NULL,
                status         INTEGER NOT NULL,
                failure_reason INTEGER NULL,
                model_used     TEXT NOT NULL,
                label          TEXT NULL,
                task_prompt    TEXT NOT NULL,
                created_at     TEXT NOT NULL,
                completed_at   TEXT NULL,
                final_report   TEXT NULL
            );
            CREATE TABLE IF NOT EXISTS agent_messages (
                agent_id  TEXT NOT NULL,
                seq       INTEGER NOT NULL,
                role      TEXT NOT NULL,
                content   TEXT NOT NULL,
                meta_json TEXT NULL,
                PRIMARY KEY (agent_id, seq)
            );
            CREATE TABLE IF NOT EXISTS agent_events (
                id           INTEGER PRIMARY KEY AUTOINCREMENT,
                agent_id     TEXT NOT NULL,
                occurred_at  TEXT NOT NULL,
                type         TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );
            """;
    using SqliteTransaction transaction = connection.BeginTransaction();
    using SqliteCommand command = connection.CreateCommand();
    command.Transaction = transaction;
    command.CommandText = sql;
    _ = command.ExecuteNonQuery();
    transaction.Commit();
  }

  /// <summary>V3 created the learned-skill tables, which no longer exist: this step creates
  ///     nothing, so a fresh database reaches the current shape by the same path an existing
  ///     one does. V40 removes them from databases that still hold them.</summary>
  private static void ApplyV3(SqliteConnection connection) => _ = connection;

  /// <summary>V4 created the curated-memories store. That store is gone, so the step now
  ///     creates nothing: a fresh database must walk the same path an existing one did, and
  ///     the path is 'no curated-memories table ever exists'. V18 drops it for databases that
  ///     were created before this.</summary>
  private static void ApplyV4(SqliteConnection connection) => _ = connection;

  private static void ApplyV5(SqliteConnection connection)
  {
    string sql = """
            CREATE VIRTUAL TABLE IF NOT EXISTS state_keys_fts USING fts5(
                value, ns, name, content='state_keys', content_rowid='rowid'
            );
            CREATE TRIGGER IF NOT EXISTS state_ai AFTER INSERT ON state_keys BEGIN
                INSERT INTO state_keys_fts(rowid, value, ns, name)
                VALUES (new.rowid, new.value, new.ns, new.name);
            END;
            CREATE TRIGGER IF NOT EXISTS state_ad AFTER DELETE ON state_keys BEGIN
                INSERT INTO state_keys_fts(state_keys_fts, rowid, value, ns, name)
                VALUES ('delete', old.rowid, old.value, old.ns, old.name);
            END;
            CREATE TRIGGER IF NOT EXISTS state_au AFTER UPDATE ON state_keys BEGIN
                INSERT INTO state_keys_fts(state_keys_fts, rowid, value, ns, name)
                VALUES ('delete', old.rowid, old.value, old.ns, old.name);
                INSERT INTO state_keys_fts(rowid, value, ns, name)
                VALUES (new.rowid, new.value, new.ns, new.name);
            END;
            INSERT INTO state_keys_fts(rowid, value, ns, name)
                SELECT rowid, value, ns, name FROM state_keys;
            """;
    using SqliteTransaction transaction = connection.BeginTransaction();
    using SqliteCommand command = connection.CreateCommand();
    command.Transaction = transaction;
    command.CommandText = sql;
    _ = command.ExecuteNonQuery();
    transaction.Commit();
  }
  private static void ApplyV6(SqliteConnection connection)
  {
    string sql = """
        CREATE TABLE IF NOT EXISTS provider_exclusions (
            model_provider_key TEXT NOT NULL,
            workspace_id       TEXT NOT NULL,
            expires_at         TEXT NOT NULL,
            created_at         TEXT NOT NULL,
            PRIMARY KEY (model_provider_key, workspace_id)
        );
        """;
    using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }

  private static void ApplyV7(SqliteConnection connection)
  {
    string sql = """
        CREATE TABLE IF NOT EXISTS app_preferences (
            key        TEXT PRIMARY KEY,
            value      TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );
        """;
    using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }

  // Root agent rows gain their workspace binding and provider so sessions can be
  // listed per workspace and resumed by id. Discovery metadata only — conversation
  // content stays keyed by agent id. NULL for legacy rows (not resumable) and for
  // spawned children (they inherit their root's workspace).
  private static void ApplyV8(SqliteConnection connection)
  {
    AddColumnIfMissing(connection,
        "SELECT COUNT(*) FROM pragma_table_info('agents') WHERE name = 'workspace_id';",
        "ALTER TABLE agents ADD COLUMN workspace_id TEXT NULL;");
    AddColumnIfMissing(connection,
        "SELECT COUNT(*) FROM pragma_table_info('agents') WHERE name = 'provider';",
        "ALTER TABLE agents ADD COLUMN provider TEXT NULL;");
    string sql = """
        CREATE INDEX IF NOT EXISTS ix_agents_ws_created ON agents (workspace_id, created_at);
        """;
    using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }

  /// <summary>SQLite has no ADD COLUMN IF NOT EXISTS; the catalog check makes the one
  ///     non-idempotent migration step safe to re-run — a pass that read a stale
  ///     user_version must not fail on a column a concurrent pass already added.
  ///     DDL identifiers cannot be bound parameters, so both statements arrive as
  ///     whole, call-site-constant command texts — never composed from input.</summary>
  private static void AddColumnIfMissing(SqliteConnection connection, string checkSql, string alterSql)
  {
    using SqliteCommand check = connection.CreateCommand();
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    check.CommandText = checkSql;
#pragma warning restore CA2100
    if (Convert.ToInt64(check.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
    {
      using SqliteCommand alter = connection.CreateCommand();
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
      alter.CommandText = alterSql;
#pragma warning restore CA2100
      _ = alter.ExecuteNonQuery();
    }
  }

  /// <summary>V45 gives <c>watchdog_events</c> the shape a coalesced event needs: an occurrence
  ///     count and a last-seen stamp, so a repeating identical event updates one row instead of
  ///     adding another.
  ///     <para>THE COLUMNS ARE NULLABLE AND THE OLD WRITE STILL WORKS: a row written before this
  ///     step has no count, and reads it as 1 - one occurrence, which is exactly what it was.
  ///     The count is what a repeated event advances; <c>created_at</c> stops being the newest
  ///     time once a row is updated, so <c>last_seen_at</c> is what the recent-first listings
  ///     order by.</para>
  ///     <para>THE INDEX IS THE COALESCING LOOKUP'S OWN SHAPE: (agent_id, kind, detail) is what
  ///     a write matches on, and without it each append would scan the table.</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV45(SqliteConnection connection)
  {
    if (!TableExists(connection, "watchdog_events"))
    {
      // A database stamped below V9 has no table, and reaches this step through the same path
      // that created it: the columns are part of the shape V9 makes, so this step creates
      // nothing and the version advances.
      return;
    }

    // Added ONE AT A TIME: a migration must not fail on a column a concurrent pass already
    // added, and several statements in one command leave that outcome decided by whichever
    // one the engine prepared first.
    AddColumnIfMissing(connection,
        "SELECT COUNT(*) FROM pragma_table_info('watchdog_events') WHERE name = 'occurrences';",
        "ALTER TABLE watchdog_events ADD COLUMN occurrences INTEGER NOT NULL DEFAULT 1;");
    AddColumnIfMissing(connection,
        "SELECT COUNT(*) FROM pragma_table_info('watchdog_events') WHERE name = 'last_seen_at';",
        "ALTER TABLE watchdog_events ADD COLUMN last_seen_at TEXT NULL;");
    Execute(connection, "CREATE INDEX IF NOT EXISTS ix_watchdog_events_coalescing ON watchdog_events (agent_id, kind, detail);");
    Execute(connection, "UPDATE watchdog_events SET last_seen_at = created_at WHERE last_seen_at IS NULL;");
  }

  /// <summary>V46 restores the REVIEW role beside REFINE, and gives an implementation review
  ///     a record of its own.
  ///     <para>THE ROLE SET IS WIDENED BY REBUILDING <c>chain_steps</c>, because SQLite cannot
  ///     alter a CHECK constraint. Every existing row keeps its role; nothing is relabelled. V42
  ///     rewrote historical 'Review' rows to 'Refine' and those stay as they are — history is
  ///     what the record says, not something this migration revisits.</para>
  ///     <para>WHY <c>chain_reviews</c> IS A SEPARATE TABLE: a plan review judges a plan VERSION
  ///     before implementation, and an implementation review judges WORK THAT WAS BUILT. They
  ///     answer different questions about different artifacts, and storing both in
  ///     <c>plan_reviews</c> is what let one be argued into the other. Each has its own row, its
  ///     own reader, and its own meaning.</para>
  ///     <para>CONDITIONAL ON <c>chain_steps</c> EXISTING, because a migration runs against every
  ///     historical shape of this database.</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV46(SqliteConnection connection)
  {
    if (TableExists(connection, "chain_steps"))
    {
      Execute(connection, "PRAGMA foreign_keys = OFF;");
      try
      {
        string rebuild = """
            CREATE TABLE chain_steps_v46 (
                chain_id INTEGER NOT NULL REFERENCES chains(id),
                position INTEGER NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('Pending', 'Running', 'Done', 'Failed', 'Skipped', 'Parked')),
                session_id TEXT,
                attempts INTEGER NOT NULL,
                outcome TEXT,
                actor TEXT NOT NULL,
                claimed_at TEXT,
                completed_at TEXT,
                role TEXT NOT NULL DEFAULT 'Implement' CHECK (role IN ('Implement', 'Review', 'Refine')),
                review_attempts INTEGER NOT NULL DEFAULT 0 CHECK (review_attempts >= 0),
                invalidated_by TEXT,
                group_id INTEGER,
                worktree_path TEXT,
                worktree_branch TEXT,
                PRIMARY KEY (chain_id, position)
            );
            INSERT INTO chain_steps_v46 (chain_id, position, status, session_id, attempts, outcome,
                actor, claimed_at, completed_at, role, review_attempts, invalidated_by, group_id,
                worktree_path, worktree_branch)
                SELECT chain_id, position, status, session_id, attempts, outcome, actor,
                    claimed_at, completed_at, role,
                    CASE WHEN column_exists THEN review_attempts ELSE 0 END,
                    invalidated_by, group_id, worktree_path, worktree_branch
                FROM chain_steps;
            DROP TABLE chain_steps;
            ALTER TABLE chain_steps_v46 RENAME TO chain_steps;
            """;
        rebuild = rebuild.Replace("CASE WHEN column_exists THEN review_attempts ELSE 0 END",
            ColumnExists(connection, "chain_steps", "review_attempts") ? "review_attempts" : "0",
            StringComparison.Ordinal);
        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        // The string is assembled from this file's own literals: no user input reaches it.
#pragma warning disable CA2100
        command.CommandText = rebuild;
#pragma warning restore CA2100
        _ = command.ExecuteNonQuery();
        transaction.Commit();
      }
      finally
      {
        Execute(connection, "PRAGMA foreign_keys = ON;");
      }

      // THE REBUILD LEAVES THE OLD TABLE'S PAGES FREE, and V43/V44 already reclaimed this file
      // once. Without this the file grows by the freed pages on every upgrade and the space
      // never returns - the opposite of what the strip migrations exist to guarantee. VACUUM
      // cannot run inside a transaction, so it is the last thing this step does.
      Execute(connection, "VACUUM;");
    }

    Execute(connection, """
        CREATE TABLE IF NOT EXISTS chain_reviews (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            chain_id INTEGER NOT NULL REFERENCES chains(id),
            judged_position INTEGER NOT NULL,
            reviewer_session_id TEXT NOT NULL,
            verdict TEXT NOT NULL CHECK (verdict IN ('Pass', 'Fail')),
            findings_json TEXT NOT NULL,
            created_at TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_chain_reviews_chain ON chain_reviews (chain_id, judged_position, id);
        """);
  }

  /// <summary>V47 adds <c>recent_workspaces</c>: the directories the launcher lists, with the
  ///     moment each was last opened. <c>root</c> is the primary key because a workspace IS its
  ///     normalized directory path, so opening one twice updates a row rather than adding a
  ///     second. The index orders by <c>opened_at</c>, which is what makes the list newest
  ///     first.</summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV47(SqliteConnection connection) =>
      Execute(connection, """
          CREATE TABLE IF NOT EXISTS recent_workspaces (
              root      TEXT PRIMARY KEY,
              opened_at TEXT NOT NULL
          );
          CREATE INDEX IF NOT EXISTS ix_recent_workspaces_opened ON recent_workspaces (opened_at DESC);
          """);

  /// <summary>V48 drops the chain tables: the harness no longer records a chain, so the rows
  ///     and the schema both go. A plan is the work list and a launched agent is what executes a
  ///     step, which leaves nothing here to read.
  ///     <para>THE DROP IS FOLLOWED BY A VACUUM, because dropping a table frees its pages rather
  ///     than returning them: without this the file keeps the space as freelist pages forever,
  ///     which is the opposite of what the strip migrations exist to guarantee.</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV48(SqliteConnection connection)
  {
    Execute(connection, """
        DROP TABLE IF EXISTS chain_reviews;
        DROP TABLE IF EXISTS chain_steps;
        DROP TABLE IF EXISTS chains;
        """);
    Execute(connection, "VACUUM;");
  }

  /// <summary>V49 adds the two columns a plan needs to run by handoff: <c>plans.started_at</c>,
  ///     the moment the plan began executing, and <c>plan_steps.session_id</c>, the session the
  ///     harness launched to work that step.
  ///     <para>BOTH ARE NULLABLE AND BOTH NULL MEAN 'NOT YET': a plan written before this existed
  ///     has not started, and a step has no session until the harness launches one. Nothing is
  ///     backfilled, because inventing a start time or an owner for work nobody ran would be a
  ///     record of something that did not happen.</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV49(SqliteConnection connection)
  {
    // CONDITIONAL ON THE TABLES EXISTING: a database stamped below V13 never had them, and V50
    // removes them, so a fixture rewound past V50 reaches this step with neither table present.
    if (TableExists(connection, "plans"))
    {
      AddColumnIfMissing(connection,
          "SELECT COUNT(*) FROM pragma_table_info('plans') WHERE name = 'started_at';",
          "ALTER TABLE plans ADD COLUMN started_at TEXT;");
    }

    if (TableExists(connection, "plan_steps"))
    {
      AddColumnIfMissing(connection,
          "SELECT COUNT(*) FROM pragma_table_info('plan_steps') WHERE name = 'session_id';",
          "ALTER TABLE plan_steps ADD COLUMN session_id TEXT;");
    }
  }

  /// <summary>V9 adds watchdog_events: the append-only audit trail of watchdog decisions
  ///     (hung detections, wrap-up retries, deferrals, terminal reports, RSS breaches,
  ///     internal errors). Indexed for the two read shapes: per-agent attempt counting and
  ///     recent-event listing.</summary>
  private static void ApplyV9(SqliteConnection connection)
  {
    string sql = """
        CREATE TABLE IF NOT EXISTS watchdog_events (
            id          TEXT PRIMARY KEY,
            agent_id    TEXT,
            kind        TEXT NOT NULL,
            detail      TEXT NOT NULL,
            attempt     INTEGER NOT NULL,
            rss_mb      REAL,
            created_at  TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_watchdog_events_agent_kind ON watchdog_events (agent_id, kind);
        CREATE INDEX IF NOT EXISTS ix_watchdog_events_created ON watchdog_events (created_at);
        """;
    using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }
  /// <summary>V10 gives agent rows runtime-owned facts (FR-L2): the wrap-up attempt count,
  ///     the running phase, and the serialized spawn contract. Legacy rows read defaults
  ///     (0 / null / null) through the AddColumnIfMissing defaults.</summary>
  private static void ApplyV10(SqliteConnection connection)
  {
    AddColumnIfMissing(connection,
        "SELECT COUNT(*) FROM pragma_table_info('agents') WHERE name = 'attempts';",
        "ALTER TABLE agents ADD COLUMN attempts INTEGER NOT NULL DEFAULT 0;");
    AddColumnIfMissing(connection,
        "SELECT COUNT(*) FROM pragma_table_info('agents') WHERE name = 'phase';",
        "ALTER TABLE agents ADD COLUMN phase INTEGER NULL;");
    AddColumnIfMissing(connection,
        "SELECT COUNT(*) FROM pragma_table_info('agents') WHERE name = 'contract';",
        "ALTER TABLE agents ADD COLUMN contract TEXT NULL;");
  }

  /// <summary>V11 adds mailbox_messages: between-turn durability for undelivered mailbox
  ///     messages (FR-C5). Delivery is runtime-push only — the table is never polled (A1);
  ///     it exists so a settled child's unread steering survives to its next start.</summary>
  private static void ApplyV11(SqliteConnection connection)
  {
    string sql = """
        CREATE TABLE IF NOT EXISTS mailbox_messages (
            agent_id   TEXT NOT NULL,
            seq        INTEGER NOT NULL,
            sender     TEXT NOT NULL,
            urgency    INTEGER NOT NULL,
            text       TEXT NOT NULL,
            created_at TEXT NOT NULL,
            PRIMARY KEY (agent_id, seq)
        );
        """;
    using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }

  /// <summary>V12 adds agent_links: consented named links persisted per workspace (W2).
  ///     Consent decisions survive restarts; revocation deletes the row; replace-by-name
  ///     semantics ride the (workspace_id, name) primary key.</summary>
  private static void ApplyV12(SqliteConnection connection)
  {
    string sql = """
        CREATE TABLE IF NOT EXISTS agent_links (
            workspace_id  TEXT NOT NULL,
            name          TEXT NOT NULL,
            container     TEXT NOT NULL,
            agent_address TEXT NOT NULL,
            created_at    TEXT NOT NULL,
            PRIMARY KEY (workspace_id, name)
        );
        """;
    using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }

  /// <summary>V13 adds plans + plan_steps: durable structured plans (one row per plan,
  ///     workspace-bound; steps ride (plan_id, position); statuses stored as their string
  ///     names; timestamps ISO-8601).</summary>
  private static void ApplyV13(SqliteConnection connection)
  {
    string sql = """
        CREATE TABLE IF NOT EXISTS plans (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            workspace_id TEXT NOT NULL,
            session_id TEXT NOT NULL,
            title TEXT NOT NULL,
            goal TEXT NOT NULL,
            status TEXT NOT NULL,
            version INTEGER NOT NULL,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS plan_steps (
            plan_id INTEGER NOT NULL REFERENCES plans(id),
            position INTEGER NOT NULL,
            title TEXT NOT NULL,
            detail TEXT,
            todo_id INTEGER,
            status TEXT NOT NULL,
            PRIMARY KEY (plan_id, position)
        );
        """;
    using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }

  /// <summary>V14 adds command_runs: completed !-command runs per workspace (the chat
  ///     command surface). Ids are GLOBAL autoincrement but every read filters on the
  ///     bound workspace, mirroring SqlitePlanStore's isolation; output is capped by the
  ///     writer, not the schema. Timestamps ISO-8601.</summary>
  private static void ApplyV14(SqliteConnection connection)
  {
    string sql = """
        CREATE TABLE IF NOT EXISTS command_runs (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            workspace_id TEXT NOT NULL,
            command TEXT NOT NULL,
            exit_code INTEGER NOT NULL,
            timed_out INTEGER NOT NULL,
            output TEXT NOT NULL,
            ran_at TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS idx_command_runs_ws_id ON command_runs(workspace_id, id);
        """;
    using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }

  /// <summary>V15 adds the MCP config tables (issue #103): mcp_servers carries server
  ///     configs with the scope split (null workspace = global), approval state, and
  ///     pinned version from day one so the trust flow needs no second migration;
  ///     mcp_oauth_tokens is keyed by server id so removing a server deletes its tokens
  ///     atomically. Name uniqueness is per scope: SQLite treats NULLs as distinct in
  ///     unique indexes, so two partial unique indexes pin the two scope shapes.</summary>
  private static void ApplyV15(SqliteConnection connection)
  {
    string sql = """
        CREATE TABLE IF NOT EXISTS mcp_servers (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            name TEXT NOT NULL,
            transport TEXT NOT NULL,
            command_or_url TEXT NOT NULL,
            args_json TEXT NOT NULL,
            env_json TEXT NOT NULL,
            headers_json TEXT NOT NULL,
            workspace_id TEXT,
            approval_state TEXT NOT NULL,
            pinned_version TEXT,
            created_at TEXT NOT NULL
        );
        CREATE UNIQUE INDEX IF NOT EXISTS ux_mcp_servers_scope_name
            ON mcp_servers(name) WHERE workspace_id IS NULL;
        CREATE UNIQUE INDEX IF NOT EXISTS ux_mcp_servers_ws_scope_name
            ON mcp_servers(workspace_id, name) WHERE workspace_id IS NOT NULL;
        CREATE TABLE IF NOT EXISTS mcp_oauth_tokens (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            server_id INTEGER NOT NULL REFERENCES mcp_servers(id) ON DELETE CASCADE,
            access_token TEXT NOT NULL,
            refresh_token TEXT,
            expires_at TEXT
        );
        CREATE INDEX IF NOT EXISTS idx_mcp_oauth_tokens_server ON mcp_oauth_tokens(server_id);
        """;
    using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }

  private static void ApplyV16(SqliteConnection connection)
  {
    // The ALTER is not idempotent (no IF NOT EXISTS for columns), and a database
    // rolled back to an earlier version for testing can already carry the column:
    // add it only when missing. Statement order matters: the base table must
    // exist before the column add, so the batch is assembled in order.
    using SqliteCommand columnCheck = connection.CreateCommand();
    columnCheck.CommandText = "SELECT COUNT(*) FROM pragma_table_info('mcp_servers') WHERE name = 'gate_mode';";
    bool hasColumn = Convert.ToInt32(columnCheck.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    using SqliteCommand tableCheck = connection.CreateCommand();
    tableCheck.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'mcp_servers';";
    bool hasTable = Convert.ToInt32(tableCheck.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    string sql = """
        CREATE TABLE IF NOT EXISTS mcp_decisions (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            server_id INTEGER NOT NULL,
            decision TEXT NOT NULL,
            detail TEXT,
            created_at TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS idx_mcp_decisions_server ON mcp_decisions(server_id, id);
        """;
    if (!hasColumn)
    {
      // A database stamped past V15 without the V15 tables (a migration renumbering
      // survivor): V15's IF NOT EXISTS never re-runs, so V16 self-heals the base
      // shape - WITH its partial unique indexes, so scope-name uniqueness survives
      // on such databases - before the column add.
      sql = "ALTER TABLE mcp_servers ADD COLUMN gate_mode TEXT NOT NULL DEFAULT 'none';" + "\n" + sql;
    }

    if (!hasTable)
    {
      sql = "CREATE TABLE IF NOT EXISTS mcp_servers (\n" +
          "    id INTEGER PRIMARY KEY AUTOINCREMENT,\n" +
          "    name TEXT NOT NULL,\n" +
          "    transport TEXT NOT NULL,\n" +
          "    command_or_url TEXT NOT NULL,\n" +
          "    args_json TEXT NOT NULL,\n" +
          "    env_json TEXT NOT NULL,\n" +
          "    headers_json TEXT NOT NULL,\n" +
          "    workspace_id TEXT,\n" +
          "    approval_state TEXT NOT NULL,\n" +
          "    pinned_version TEXT,\n" +
          "    created_at TEXT NOT NULL\n" +
          ");\n" +
          "CREATE UNIQUE INDEX IF NOT EXISTS ux_mcp_servers_scope_name ON mcp_servers(name) WHERE workspace_id IS NULL;\n" +
          "CREATE UNIQUE INDEX IF NOT EXISTS ux_mcp_servers_ws_scope_name ON mcp_servers(workspace_id, name) WHERE workspace_id IS NOT NULL;\n" +
          sql;
    }

    using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }

  /// <summary>V17 adds the persisted provider model-catalog cache: one row per provider
  ///     holding the serialized catalog payload and the fetch timestamp, so the model
  ///     picker and smart-selection previews serve instantly from disk between app runs
  ///     and revalidate in the background. Provider-scoped (not workspace-scoped): the
  ///     catalog is one global list per provider, shared by every workspace.</summary>
  private static void ApplyV17(SqliteConnection connection)
  {
    string sql = """
        CREATE TABLE IF NOT EXISTS model_catalog_cache (
            provider     TEXT PRIMARY KEY,
            payload_json TEXT NOT NULL,
            fetched_at   TEXT NOT NULL
        );
        """;
    using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }

  /// <summary>V19 adds the message identity to mailbox_messages (issue #92): a persisted
  ///     remainder must stay ADDRESSABLE across the settle that persisted it, or a sender
  ///     could never learn what became of a message that outlived its run. Nullable by
  ///     necessity — rows written before this migration have no id, and the store mints one
  ///     when it loads them (a fabricated identity for an old row is still an honest
  ///     answer: the message exists and is undelivered; only its original handle is gone).</summary>
  private static void ApplyV19(SqliteConnection connection)
  {
    AddColumnIfMissing(connection,
        "SELECT COUNT(*) FROM pragma_table_info('mailbox_messages') WHERE name = 'message_id';",
        "ALTER TABLE mailbox_messages ADD COLUMN message_id TEXT NULL;");
  }

  /// <summary>V20 repairs the corrupt plan_steps rows and closes the door behind them
  ///     (issue #279). Six rows carried status 'Completed' - a PlanStatus value written into
  ///     a step-status column - which made the store throw while materializing the LIST, so
  ///     no plan in the workspace was readable. The repair maps the plan-level vocabulary
  ///     onto the step-level one ('Completed' -> 'Done') and stamps any other out-of-enum
  ///     value to 'Pending' rather than guessing a completed step: an unknown status is not
  ///     evidence that work finished. The CHECK constraints are what make this a one-time
  ///     repair - the capability provider already refuses bad input, but nothing stopped a
  ///     DIRECT writer (an exec script's SQL), and now SQLite itself refuses. The constraints
  ///     are added by rebuilding the tables, because SQLite cannot ALTER TABLE ADD CONSTRAINT;
  ///     ids and versions are preserved verbatim, so no plan changes identity or CAS state.</summary>
  private static void ApplyV20(SqliteConnection connection)
  {
    // The rebuild DROPS the parent table while children still reference it, which
    // SQLite refuses under foreign-key enforcement. Enforcement is a per-connection
    // pragma and cannot be toggled inside a transaction, so it is switched off around
    // the rebuild and restored after - the data is copied verbatim, so no FK can be
    // violated by the copy itself.
    Execute(connection, "PRAGMA foreign_keys = OFF;");
    try
    {
      RebuildPlanTables(connection);
    }
    finally
    {
      Execute(connection, "PRAGMA foreign_keys = ON;");
    }
  }

  private static void Execute(SqliteConnection connection, string sql)
  {
    using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }

  private static void RebuildPlanTables(SqliteConnection connection)
  {
    string sql = """
        UPDATE plan_steps SET status = 'Done' WHERE status = 'Completed';
        UPDATE plan_steps SET status = 'Pending'
         WHERE status NOT IN ('Pending', 'InProgress', 'Done');
        UPDATE plans SET status = 'Abandoned'
         WHERE status NOT IN ('Active', 'Completed', 'Abandoned');

        CREATE TABLE plans_v20 (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            workspace_id TEXT NOT NULL,
            session_id TEXT NOT NULL,
            title TEXT NOT NULL,
            goal TEXT NOT NULL,
            status TEXT NOT NULL CHECK (status IN ('Active', 'Completed', 'Abandoned')),
            version INTEGER NOT NULL,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );
        INSERT INTO plans_v20 (id, workspace_id, session_id, title, goal, status, version, created_at, updated_at)
            SELECT id, workspace_id, session_id, title, goal, status, version, created_at, updated_at FROM plans;
        DROP TABLE plans;
        ALTER TABLE plans_v20 RENAME TO plans;

        CREATE TABLE plan_steps_v20 (
            plan_id INTEGER NOT NULL REFERENCES plans(id),
            position INTEGER NOT NULL,
            title TEXT NOT NULL,
            detail TEXT,
            todo_id INTEGER,
            status TEXT NOT NULL CHECK (status IN ('Pending', 'InProgress', 'Done')),
            PRIMARY KEY (plan_id, position)
        );
        INSERT INTO plan_steps_v20 (plan_id, position, title, detail, todo_id, status)
            SELECT plan_id, position, title, detail, todo_id, status FROM plan_steps;
        DROP TABLE plan_steps;
        ALTER TABLE plan_steps_v20 RENAME TO plan_steps;
        """;
    using SqliteTransaction transaction = connection.BeginTransaction();
    using SqliteCommand command = connection.CreateCommand();
    command.Transaction = transaction;
    command.CommandText = sql;
    _ = command.ExecuteNonQuery();
    transaction.Commit();
  }

  /// <summary>V21 widens the plan_steps status CHECK to admit 'Skipped' (issue #271).
  ///     The completion invariant refuses to complete a plan while any step is Pending or
  ///     InProgress, and 'Skipped' is the truthful escape that keeps the refusal honest -
  ///     without it the cheapest way past the gate would be to mark unfinished work Done.
  ///     V20 had pinned the column to three values, so the constraint is rebuilt rather
  ///     than dropped: SQLite cannot ALTER a CHECK, and the door V20 closed (a DIRECT
  ///     writer smuggling an out-of-enum value) must stay closed. Rows, ids and versions
  ///     are copied verbatim; foreign-key enforcement is suspended around the swap for the
  ///     same reason V20 does it.</summary>
  private static void ApplyV21(SqliteConnection connection)
  {
    Execute(connection, "PRAGMA foreign_keys = OFF;");
    try
    {
      string sql = """
          CREATE TABLE plan_steps_v21 (
              plan_id INTEGER NOT NULL REFERENCES plans(id),
              position INTEGER NOT NULL,
              title TEXT NOT NULL,
              detail TEXT,
              todo_id INTEGER,
              status TEXT NOT NULL CHECK (status IN ('Pending', 'InProgress', 'Done', 'Skipped')),
              PRIMARY KEY (plan_id, position)
          );
          INSERT INTO plan_steps_v21 (plan_id, position, title, detail, todo_id, status)
              SELECT plan_id, position, title, detail, todo_id, status FROM plan_steps;
          DROP TABLE plan_steps;
          ALTER TABLE plan_steps_v21 RENAME TO plan_steps;
          """;
      using SqliteTransaction transaction = connection.BeginTransaction();
      using SqliteCommand command = connection.CreateCommand();
      command.Transaction = transaction;
      command.CommandText = sql;
      _ = command.ExecuteNonQuery();
      transaction.Commit();
    }
    finally
    {
      Execute(connection, "PRAGMA foreign_keys = ON;");
    }
  }

  /// <summary>V22 drops the smart-selection feature's provider_exclusions table (issue #298).
  ///     The table recorded providers that failed for a model, and the selector that read it
  ///     (IModelSelector, SmartModelSelector, MeasuredMixPolicy) is deleted, so nothing writes
  ///     or reads it. The data is worthless (0 rows measured) but the migration is REAL rather
  ///     than a schema edit because a shipped database already carries the table: V6 created it
  ///     and only a versioned step can take it away. V6 is deliberately left creating it so a
  ///     fresh database walks the same path an existing one did (the V4/V18 curated-memories
  ///     precedent) and the two cannot diverge.</summary>
  private static void ApplyV22(SqliteConnection connection)
      => Execute(connection, "DROP TABLE IF EXISTS provider_exclusions;");

  /// <summary>V18 removes the curated-memories store: the feature, its capability surface,
  ///     and the turn-boundary nudge loop are gone, so the schema goes with them. Drops the
  ///     sync triggers first (a trigger on a dropped table would otherwise fail), then the
  ///     FTS5 index, the index, and the table. A database created before this build carries
  ///     the table; one created after never had it, and the drops are no-ops there.</summary>
  private static void ApplyV18(SqliteConnection connection)
  {
    string sql = """
        DROP TRIGGER IF EXISTS curated_ai;
        DROP TRIGGER IF EXISTS curated_ad;
        DROP TRIGGER IF EXISTS curated_au;
        DROP TABLE IF EXISTS curated_memories_fts;
        DROP INDEX IF EXISTS ix_curated_ws;
        DROP TABLE IF EXISTS curated_memories;
        """;
    using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }

  /// <summary>V23 adds chains + chain_steps: the durable execution record the harness owns
  ///     (issue #300). A chain is a SIBLING of the plan, not a field set on it - the plan's
  ///     writer is a model judging what is done, the chain's writer is the harness advancing
  ///     a cursor, and one table with two writers and one CAS version could not tell which
  ///     refusal came from whom.
  ///     <para>Both status columns carry CHECK constraints, following the V20/V21 precedent:
  ///     the capability provider refuses bad input, but nothing stops a DIRECT writer (an
  ///     exec script's SQL), and now SQLite itself refuses. The sets are exactly the domain's
  ///     enums - a value outside them is a defect, never a forward-compatible unknown.</para>
  ///     <para>chain_steps is keyed by (chain_id, position) and carries the EXECUTION facts:
  ///     the assigned session, the attempt count, the outcome, the acting identity, and when
  ///     the claim started. Titles and details are deliberately absent: the chain references
  ///     the plan and never copies it.</para></summary>
  private static void ApplyV23(SqliteConnection connection)
  {
    string sql = """
        CREATE TABLE IF NOT EXISTS chains (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            workspace_id TEXT NOT NULL,
            plan_id INTEGER NOT NULL,
            plan_version INTEGER NOT NULL,
            title TEXT NOT NULL,
            status TEXT NOT NULL CHECK (status IN ('Running', 'Parked', 'Completed', 'Abandoned')),
            park_reason TEXT,
            parked_at_position INTEGER,
            session_id TEXT,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            version INTEGER NOT NULL,
            final_session_id TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_chains_ws ON chains (workspace_id, id);
        CREATE INDEX IF NOT EXISTS ix_chains_plan ON chains (workspace_id, plan_id);
        CREATE TABLE IF NOT EXISTS chain_steps (
            chain_id INTEGER NOT NULL REFERENCES chains(id),
            position INTEGER NOT NULL,
            status TEXT NOT NULL CHECK (status IN ('Pending', 'Running', 'Done', 'Failed', 'Skipped', 'Parked')),
            session_id TEXT,
            attempts INTEGER NOT NULL,
            outcome TEXT,
            actor TEXT NOT NULL,
            claimed_at TEXT,
            completed_at TEXT,
            -- The step's ROLE (issue #313 D7). V23 creates the columns so a fresh database
            -- walks the same path V26 walks an existing one (the V4/V18 and V22 precedents);
            -- V26 adds them to databases that predate the role vocabulary.
            role TEXT NOT NULL DEFAULT 'Implement' CHECK (role IN ('Implement', 'Review')),
            role_model TEXT,
            PRIMARY KEY (chain_id, position)
        );
        """;
    using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }

  /// <summary>V24 drops <c>plan_steps.todo_id</c>, the plan step's link into the retired todo
  ///     list (issue #310).
  ///     <para>The column could only ever be null once the todo tool was deleted, and a column
  ///     that can only be null is a permanent reminder of a deleted concept: the step's shape
  ///     should say what it means. The table is REBUILT rather than altered in place because
  ///     SQLite cannot DROP a column without the same rewrite, and the rebuild is the existing
  ///     V20/V21 idiom - the status CHECK is carried forward verbatim so the door V20 closed (a
  ///     direct writer smuggling an out-of-enum value) stays closed, and rows, ids and versions
  ///     are copied verbatim so no plan changes identity or CAS state. Foreign-key enforcement
  ///     is suspended around the swap for the same reason V20 and V21 do it.</para>
  ///     <para>V13/V20/V21 deliberately keep creating the column so a fresh database walks the
  ///     same path an existing one did (the V4/V18 and V22 precedents) and the two cannot
  ///     diverge.</para></summary>
  /// <summary>V25 adds <c>workspace_identities</c>: the table that makes a workspace's
  ///     <c>workspace_id</c> a STABLE IDENTITY rather than a directory path (issue #317 D5).
  ///     <para>THE MIGRATION IS SMALL BECAUSE THE ID COLUMNS DO NOT CHANGE. Every scoped table
  ///     already keys on an opaque string; what was wrong is that the string WAS the path, so
  ///     <c>mv repo repo2</c> read as a brand-new workspace and orphaned everything. This table
  ///     is the one place that maps an id to the path it currently lives at, so a move re-points
  ///     ONE row and every plan, chain, state key, and session follows it with no row rewrites.
  ///     </para>
  ///     <para>The backfill is the honest one: every existing distinct <c>workspace_id</c> is
  ///     bound to ITSELF as its root, because before #317 the id was the path. No record moves,
  ///     no id is re-minted, and a workspace opened before this migration behaves exactly as it
  ///     did - it simply now has a row saying where its id lives, which is what makes the next
  ///     move detectable. <c>INSERT OR IGNORE</c> because several tables share one id.</para>
  ///     <para>EACH BACKFILL IS CONDITIONAL ON ITS SOURCE TABLE EXISTING. A migration must run
  ///     against every historical shape of this database, and a database stamped below the
  ///     version that CREATED <c>state_keys</c> or <c>chains</c> does not have them yet - the
  ///     unconditional form failed exactly there, on a legacy V7 fixture, with 'no such table'.
  ///     Skipping an absent table loses nothing: it holds no rows to backfill.</para>
  ///     <para><c>root</c> is UNIQUE: two identities must never claim one directory, or a copy
  ///     would silently share the original's records (D6's whole point). <c>id</c> is the
  ///     primary key for the same reason from the other side.</para></summary>
  private static void ApplyV25(SqliteConnection connection)
  {
    Execute(connection, """
        CREATE TABLE IF NOT EXISTS workspace_identities (
            id       TEXT PRIMARY KEY,
            root     TEXT NOT NULL UNIQUE,
            bound_at TEXT NOT NULL
        );
        """);

    foreach (string table in (string[])["plans", "chains", "state_keys", "agents"])
    {
      if (!TableExists(connection, table))
      {
        continue;
      }

      // Identifiers cannot be bound parameters; the list above is a call-site constant.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
      Execute(connection, $"""
          INSERT OR IGNORE INTO workspace_identities (id, root, bound_at)
              SELECT DISTINCT workspace_id, workspace_id, strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
              FROM {table} WHERE workspace_id IS NOT NULL AND workspace_id <> '';
          """);
#pragma warning restore CA2100 // Review SQL query for security vulnerabilities
    }
  }

  /// <summary>True when the table exists in this database. A migration that backfills from a
  ///     table must ask, because it also runs against databases stamped BELOW the version that
  ///     created it.</summary>
  private static bool TableExists(SqliteConnection connection, string table)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=@name;";
    _ = command.Parameters.AddWithValue("@name", table);
    return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
  }

  /// <summary>True when <paramref name="column"/> exists on <paramref name="table"/>. A rebuild
  ///     that copies a column must ask, because it also runs against shapes that predate it.
  ///     </summary>
  private static bool ColumnExists(SqliteConnection connection, string table, string column)
  {
    using SqliteCommand command = connection.CreateCommand();
    // table_info reports the column NAME in a result row, so the table is matched against the
    // schema listing rather than interpolated into the statement.
#pragma warning disable CA2100, S2077
    command.CommandText = "SELECT COUNT(*) FROM pragma_table_info(@table) WHERE name = @name;";
#pragma warning restore CA2100, S2077
    _ = command.Parameters.AddWithValue("@table", table);
    _ = command.Parameters.AddWithValue("@name", column);
    return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
  }

  /// <summary>V26 adds the chain step's ROLE (issue #313 D7): <c>role</c> and
  ///     <c>role_model</c> on <c>chain_steps</c>, so a chain can declare which steps are
  ///     implementation and which are review.
  ///     <para>TWO COLUMNS, NOT ONE ENCODED STRING. The kind is a CLOSED SET a CHECK
  ///     constraint can hold - the same door V20/V21/V23 closed against a direct writer
  ///     smuggling an out-of-enum value - and a model id is free text that must not be
  ///     parsed back out of a composite value.</para>
  ///     <para>EXISTING ROWS BECOME <c>Implement</c>. Every chain that exists predates the
  ///     role vocabulary, and every one of its steps was implementation work: there was no
  ///     review step to have recorded. The DEFAULT is stated in the column as well as in the
  ///     backfill, so a row inserted by a writer that omits the column still lands on the
  ///     documented default rather than on NULL.</para>
  ///     <para>THE TABLE IS REBUILT (the V20/V21/V24 idiom) rather than altered in place:
  ///     SQLite cannot add a NOT NULL column with a non-constant default, and the rebuild
  ///     carries the V23 status CHECK forward VERBATIM so that door stays closed. Rows, ids,
  ///     positions and every execution column are copied verbatim, so no chain changes
  ///     identity or CAS state. Foreign-key enforcement is suspended around the swap for the
  ///     same reason V20, V21 and V24 do it.</para>
  ///     <para>THE REBUILD IS CONDITIONAL ON <c>chain_steps</c> EXISTING. A migration runs
  ///     against every historical shape of this database, and one stamped below V23 does not
  ///     have the table yet - the unconditional form failed exactly there for V25, on a
  ///     legacy fixture, with 'no such table'. V23 creates the table with both columns too,
  ///     so a fresh database walks the same path and the two cannot diverge.</para></summary>
  private static void ApplyV26(SqliteConnection connection)
  {
    if (!TableExists(connection, "chain_steps"))
    {
      return;
    }

    Execute(connection, "PRAGMA foreign_keys = OFF;");
    try
    {
      string sql = """
          CREATE TABLE chain_steps_v26 (
              chain_id INTEGER NOT NULL REFERENCES chains(id),
              position INTEGER NOT NULL,
              status TEXT NOT NULL CHECK (status IN ('Pending', 'Running', 'Done', 'Failed', 'Skipped', 'Parked')),
              session_id TEXT,
              attempts INTEGER NOT NULL,
              outcome TEXT,
              actor TEXT NOT NULL,
              claimed_at TEXT,
              completed_at TEXT,
              role TEXT NOT NULL DEFAULT 'Implement' CHECK (role IN ('Implement', 'Review')),
              role_model TEXT,
              PRIMARY KEY (chain_id, position)
          );
          INSERT INTO chain_steps_v26 (chain_id, position, status, session_id, attempts, outcome,
              actor, claimed_at, completed_at, role, role_model)
              SELECT chain_id, position, status, session_id, attempts, outcome, actor,
                  claimed_at, completed_at, 'Implement', NULL FROM chain_steps;
          DROP TABLE chain_steps;
          ALTER TABLE chain_steps_v26 RENAME TO chain_steps;
          """;
      using SqliteTransaction transaction = connection.BeginTransaction();
      using SqliteCommand command = connection.CreateCommand();
      command.Transaction = transaction;
      command.CommandText = sql;
      _ = command.ExecuteNonQuery();
      transaction.Commit();
    }
    finally
    {
      Execute(connection, "PRAGMA foreign_keys = ON;");
    }
  }

  private static void ApplyV24(SqliteConnection connection)
  {
    Execute(connection, "PRAGMA foreign_keys = OFF;");
    try
    {
      string sql = """
          CREATE TABLE plan_steps_v24 (
              plan_id INTEGER NOT NULL REFERENCES plans(id),
              position INTEGER NOT NULL,
              title TEXT NOT NULL,
              detail TEXT,
              status TEXT NOT NULL CHECK (status IN ('Pending', 'InProgress', 'Done', 'Skipped')),
              PRIMARY KEY (plan_id, position)
          );
          INSERT INTO plan_steps_v24 (plan_id, position, title, detail, status)
              SELECT plan_id, position, title, detail, status FROM plan_steps;
          DROP TABLE plan_steps;
          ALTER TABLE plan_steps_v24 RENAME TO plan_steps;
          """;
      using SqliteTransaction transaction = connection.BeginTransaction();
      using SqliteCommand command = connection.CreateCommand();
      command.Transaction = transaction;
      command.CommandText = sql;
      _ = command.ExecuteNonQuery();
      transaction.Commit();
    }
    finally
    {
      Execute(connection, "PRAGMA foreign_keys = ON;");
    }
  }

  /// <summary>V27 adds <c>plan_reviews</c>: the persisted verdict a reviewer reached about a
  ///     specific VERSION of a plan (issue #216).
  ///     <para>KEYED ON PLAN ID PLUS THE JUDGED VERSION (D1). A verdict about version 3 must
  ///     stay distinguishable from a verdict about version 7 after the planner revises,
  ///     otherwise a stale approve silently covers content nobody reviewed. The plan already
  ///     carries its version, so the key needs no new state on the aggregate.</para>
  ///     <para>THE FOREIGN KEY IS REAL, and it is why this is a child of <c>plans</c> rather
  ///     than a free-standing log: a review of a plan that does not exist is not a fact about
  ///     anything. <c>plan_id</c> is indexed because every read is by plan.</para>
  ///     <para><c>verdict</c> IS CHECK-CONSTRAINED to the three tokens the review brief
  ///     publishes (#306), so a DIRECT writer - an exec script's SQL - cannot smuggle an
  ///     out-of-enum verdict past the domain's own validation. That is the V20/V21/V23
  ///     precedent applied to a column a model writes.</para>
  ///     <para>THE THREE SCORES ARE PLAIN INTEGERS with a non-negative CHECK, deliberately
  ///     NOT a pinned 1..5 range: the scale belongs to the <c>reviewing-workflows</c> rubric
  ///     (#217), and pinning it here would make the record the authority on a rule it does
  ///     not own - a later 1..10 rubric would then need a migration to be recordable.</para>
  ///     <para><c>findings_json</c> is the array of cited findings (D4). JSON rather than a
  ///     child table because the findings are read and written as ONE unit with the review
  ///     and are never queried across reviews; a child table would add a join to every read
  ///     and a second ordering to keep consistent for no query it enables.</para>
  ///     <para>APPEND-ONLY: no update, no delete. A review is a historical fact.</para></summary>
  private static void ApplyV27(SqliteConnection connection)
  {
    string sql = """
        CREATE TABLE IF NOT EXISTS plan_reviews (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            plan_id INTEGER NOT NULL REFERENCES plans(id),
            plan_version INTEGER NOT NULL,
            verdict TEXT NOT NULL CHECK (verdict IN ('approve', 'deny', 'approve-with-conditions')),
            reviewer_session_id TEXT NOT NULL,
            reviewer_model TEXT NOT NULL,
            requirement_coverage INTEGER NOT NULL CHECK (requirement_coverage >= 0),
            testability INTEGER NOT NULL CHECK (testability >= 0),
            blast_radius INTEGER NOT NULL CHECK (blast_radius >= 0),
            findings_json TEXT NOT NULL,
            notes TEXT,
            created_at TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_plan_reviews_plan ON plan_reviews (plan_id, id);
        """;
    using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }

  /// <summary>V28 adds <c>chain_steps.served_model</c>: the model the step's session actually
  ///     served on (issue #218).
  ///     <para>WHY THE STEP CARRIES IT AT ALL. The reviewer-separation rule compares a review
  ///     step's model to the IMPLEMENTER's, and by the time the review starts the implementer's
  ///     session is CLOSED. The chain record is the durable answer (D3), so the comparison
  ///     survives a restart and works when that session no longer exists - which a live parent's
  ///     configuration could not.</para>
  ///     <para>NULLABLE, WITH NO BACKFILL VALUE. Every step that settled before this migration ran
  ///     on a model nobody recorded, and writing a guess would fabricate a comparison the rule
  ///     would then act on. NULL reads as 'not recorded', and the rule treats it as 'nothing to
  ///     compare against' rather than as a match.</para>
  ///     <para>THE TABLE IS REBUILT (the V20/V21/V24/V26 idiom) rather than altered in place: the
  ///     rebuild carries the status and role CHECK constraints forward VERBATIM, so the doors
  ///     those migrations closed against a direct writer stay closed, and rows, ids, positions and
  ///     every execution column are copied verbatim so no chain changes identity or CAS state.
  ///     Foreign-key enforcement is suspended around the swap for the same reason V20/V21/V24/V26
  ///     do it.</para>
  ///     <para>CONDITIONAL ON <c>chain_steps</c> EXISTING, because a migration runs against every
  ///     historical shape of this database and one stamped below V23 does not have the table yet
  ///     (the V26 precedent, where the unconditional form failed on a legacy fixture). V23 does not
  ///     create this column: V28 is the only place it is introduced, and the rebuild is what a
  ///     fresh database walks too, so the two paths cannot diverge.</para></summary>
  private static void ApplyV28(SqliteConnection connection)
  {
    if (!TableExists(connection, "chain_steps"))
    {
      return;
    }

    Execute(connection, "PRAGMA foreign_keys = OFF;");
    try
    {
      string sql = """
          CREATE TABLE chain_steps_v28 (
              chain_id INTEGER NOT NULL REFERENCES chains(id),
              position INTEGER NOT NULL,
              status TEXT NOT NULL CHECK (status IN ('Pending', 'Running', 'Done', 'Failed', 'Skipped', 'Parked')),
              session_id TEXT,
              attempts INTEGER NOT NULL,
              outcome TEXT,
              actor TEXT NOT NULL,
              claimed_at TEXT,
              completed_at TEXT,
              role TEXT NOT NULL DEFAULT 'Implement' CHECK (role IN ('Implement', 'Review')),
              role_model TEXT,
              served_model TEXT,
              PRIMARY KEY (chain_id, position)
          );
          INSERT INTO chain_steps_v28 (chain_id, position, status, session_id, attempts, outcome,
              actor, claimed_at, completed_at, role, role_model, served_model)
              SELECT chain_id, position, status, session_id, attempts, outcome, actor,
                  claimed_at, completed_at, role, role_model, NULL FROM chain_steps;
          DROP TABLE chain_steps;
          ALTER TABLE chain_steps_v28 RENAME TO chain_steps;
          """;
      using SqliteTransaction transaction = connection.BeginTransaction();
      using SqliteCommand command = connection.CreateCommand();
      command.Transaction = transaction;
      command.CommandText = sql;
      _ = command.ExecuteNonQuery();
      transaction.Commit();
    }
    finally
    {
      Execute(connection, "PRAGMA foreign_keys = ON;");
    }
  }

  /// <summary>V29 adds <c>chain_steps.review_attempts</c>: how many times a reviewer has sent
  ///     this step BACK (issue #320, stakeholder decision Q14).
  ///     <para>WHY A COLUMN ON THE STEP AND NOT A COUNT OF REVIEW ROWS: <c>plan_reviews</c> is
  ///     keyed on plan id plus the judged version, so it cannot say which STEP a verdict sent
  ///     back, and a count of reviews for a plan would be a count of reviewers rather than a
  ///     count of round trips for one piece of work. The bound has to be per step, so the
  ///     counter has to live on the step.</para>
  ///     <para>IT IS A SEPARATE COUNTER FROM <c>attempts</c>, deliberately (D6/Q14). A RETRY
  ///     means the session broke; a DENY means the work is wrong. One counter would let a flaky
  ///     provider consume the review budget and a demanding reviewer consume the retry budget.
  ///     </para>
  ///     <para>DEFAULT 0 WITH NO BACKFILL VALUE NEEDED: every step that settled before this
  ///     migration ran was never sent back, which is exactly what 0 says - so unlike
  ///     <c>served_model</c> (V28) this column's default is a fact rather than a guess.</para>
  ///     <para>THE TABLE IS REBUILT (the V20/V21/V24/V26/V28 idiom) rather than altered in
  ///     place: the rebuild carries the status and role CHECK constraints forward VERBATIM, so
  ///     the doors those migrations closed against a direct writer stay closed, and rows,
  ///     positions and every execution column are copied verbatim so no chain changes identity
  ///     or CAS state. The new column carries a non-negative CHECK for the same reason the
  ///     scores do: a negative round-trip count would make the cap unreachable.</para>
  ///     <para>CONDITIONAL ON <c>chain_steps</c> EXISTING, because a migration runs against
  ///     every historical shape of this database and one stamped below V23 does not have the
  ///     table yet (the V26/V28 precedent). V23 does not create this column: V29 is the only
  ///     place it is introduced, and the rebuild is what a fresh database walks too, so the two
  ///     paths cannot diverge.</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV29(SqliteConnection connection)
  {
    if (!TableExists(connection, "chain_steps"))
    {
      return;
    }

    Execute(connection, "PRAGMA foreign_keys = OFF;");
    try
    {
      string sql = """
          CREATE TABLE chain_steps_v29 (
              chain_id INTEGER NOT NULL REFERENCES chains(id),
              position INTEGER NOT NULL,
              status TEXT NOT NULL CHECK (status IN ('Pending', 'Running', 'Done', 'Failed', 'Skipped', 'Parked')),
              session_id TEXT,
              attempts INTEGER NOT NULL,
              outcome TEXT,
              actor TEXT NOT NULL,
              claimed_at TEXT,
              completed_at TEXT,
              role TEXT NOT NULL DEFAULT 'Implement' CHECK (role IN ('Implement', 'Review')),
              role_model TEXT,
              served_model TEXT,
              review_attempts INTEGER NOT NULL DEFAULT 0 CHECK (review_attempts >= 0),
              PRIMARY KEY (chain_id, position)
          );
          INSERT INTO chain_steps_v29 (chain_id, position, status, session_id, attempts, outcome,
              actor, claimed_at, completed_at, role, role_model, served_model, review_attempts)
              SELECT chain_id, position, status, session_id, attempts, outcome, actor,
                  claimed_at, completed_at, role, role_model, served_model, 0 FROM chain_steps;
          DROP TABLE chain_steps;
          ALTER TABLE chain_steps_v29 RENAME TO chain_steps;
          """;
      using SqliteTransaction transaction = connection.BeginTransaction();
      using SqliteCommand command = connection.CreateCommand();
      command.Transaction = transaction;
      command.CommandText = sql;
      _ = command.ExecuteNonQuery();
      transaction.Commit();
    }
    finally
    {
      Execute(connection, "PRAGMA foreign_keys = ON;");
    }
  }

  /// <summary>V30 drops the agent-to-agent messaging tables (issue #316):
  ///     <c>agent_links</c> (V12, consented named links) and <c>mailbox_messages</c>
  ///     (V11, between-turn durability for undelivered peer mail, plus V19's identity
  ///     column). The surface they serve is DELETED, not dormant (D2): a table nothing
  ///     writes and nothing reads is a lie about what the harness can do, and a future
  ///     session that found it would reasonably assume the protocol still exists.
  ///     <para>IN-FLIGHT ROWS ARE LOST, which D2 accepts: the actions that produced them
  ///     are gone, so no reader could ever consume what survived. Human steering is
  ///     unaffected - it never used either table, because the root inbox is in-memory
  ///     and the app reports a refused post to the person who sent it.</para>
  ///     <para>V11 and V12 are deliberately left CREATING their tables so a fresh
  ///     database walks the same path an existing one did and the two cannot diverge
  ///     (the V4/V18 and V22 precedents); V30 is the only step that removes them.</para></summary>
  private static void ApplyV30(SqliteConnection connection)
      => Execute(connection, "DROP TABLE IF EXISTS mailbox_messages; DROP TABLE IF EXISTS agent_links;");

  /// <summary>V31 adds <c>chain_steps.invalidated_by</c>: the refutation record that disproved a
  ///     conclusion the step reached (issue #304 D5).
  ///     <para>NULL IS THE ORDINARY CASE AND MEANS 'NOT INVALIDATED', never 'not recorded':
  ///     every step that existed before this migration is genuinely un-invalidated, because the
  ///     refutation half of the floor did not exist to invalidate it. Unlike <c>served_model</c>
  ///     (V28) this default is a FACT rather than a guess, which is why no backfill is needed.
  ///     </para>
  ///     <para>WHY THE REFUTATION KEY AND NOT A BOOLEAN: the completion refusal NAMES what
  ///     invalidated the step, and a boolean would leave a reader searching the ledger for why a
  ///     finished chain cannot complete.</para>
  ///     <para>THE TABLE IS REBUILT (the V20/V21/V24/V26/V28/V29 idiom) rather than altered in
  ///     place: the rebuild carries the status, role and non-negative CHECK constraints forward
  ///     VERBATIM, so the doors those migrations closed against a direct writer stay closed, and
  ///     rows, positions and every execution column are copied verbatim so no chain changes
  ///     identity or CAS state.</para>
  ///     <para>CONDITIONAL ON <c>chain_steps</c> EXISTING, because a migration runs against every
  ///     historical shape of this database and one stamped below V23 does not have the table yet
  ///     (the V26/V28/V29 precedent).</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV31(SqliteConnection connection)
  {
    if (!TableExists(connection, "chain_steps"))
    {
      return;
    }

    Execute(connection, "PRAGMA foreign_keys = OFF;");
    try
    {
      string sql = """
          CREATE TABLE chain_steps_v31 (
              chain_id INTEGER NOT NULL REFERENCES chains(id),
              position INTEGER NOT NULL,
              status TEXT NOT NULL CHECK (status IN ('Pending', 'Running', 'Done', 'Failed', 'Skipped', 'Parked')),
              session_id TEXT,
              attempts INTEGER NOT NULL,
              outcome TEXT,
              actor TEXT NOT NULL,
              claimed_at TEXT,
              completed_at TEXT,
              role TEXT NOT NULL DEFAULT 'Implement' CHECK (role IN ('Implement', 'Review')),
              role_model TEXT,
              served_model TEXT,
              review_attempts INTEGER NOT NULL DEFAULT 0 CHECK (review_attempts >= 0),
              invalidated_by TEXT,
              PRIMARY KEY (chain_id, position)
          );
          INSERT INTO chain_steps_v31 (chain_id, position, status, session_id, attempts, outcome,
              actor, claimed_at, completed_at, role, role_model, served_model, review_attempts,
              invalidated_by)
              SELECT chain_id, position, status, session_id, attempts, outcome, actor,
                  claimed_at, completed_at, role, role_model, served_model, review_attempts,
                  NULL FROM chain_steps;
          DROP TABLE chain_steps;
          ALTER TABLE chain_steps_v31 RENAME TO chain_steps;
          """;
      using SqliteTransaction transaction = connection.BeginTransaction();
      using SqliteCommand command = connection.CreateCommand();
      command.Transaction = transaction;
      command.CommandText = sql;
      _ = command.ExecuteNonQuery();
      transaction.Commit();
    }
    finally
    {
      Execute(connection, "PRAGMA foreign_keys = ON;");
    }
  }

  /// <summary>V32 retires the parent-child link from the agents table (issue #334):
  ///     <c>parent_id</c> and <c>depth</c> stop being written, read, or declared NOT NULL.
  ///     <para>THE COLUMNS ARE KEPT, AND THAT IS A NAMED DECISION. Dropping them would destroy
  ///     the only record of which historical rows a delegated run produced, and #309's era
  ///     baseline (<c>SqliteChainBaselineSource</c>) reads exactly that set to measure the
  ///     chain era against the subagent era. A rebuild that NULLs them would destroy the same
  ///     history more quietly. So the columns stay as HISTORICAL COLUMNS: existing values are
  ///     copied verbatim, and every row this build writes leaves them NULL because nothing
  ///     supplies a parent any more.</para>
  ///     <para>WHY THE TABLE IS REBUILT AT ALL: <c>depth</c> was declared NOT NULL, so a row
  ///     written without one fails. SQLite cannot drop a NOT NULL constraint in place, so the
  ///     rebuild is the only way to make the column optional - the V20/V31 idiom, with every
  ///     other column and constraint carried forward verbatim.</para>
  ///     <para>CONDITIONAL ON <c>agents</c> EXISTING, because a migration runs against every
  ///     historical shape of this database (the V26/V28/V31 precedent).</para></summary>
  /// <summary>V33 adds <c>chains.final_session_id</c>: the session the final agent runs in.
  ///     <para>NULLABLE, WITH NO BACKFILL VALUE. Every chain that completed before this migration
  ///     ran had no final agent, and writing a guess would fabricate a link the record cannot
  ///     support. NULL reads as 'no final agent was started'.</para>
  ///     <para>THE TABLE IS REBUILT (the V23/V26/V28/V29/V31 idiom) rather than altered in place:
  ///     the rebuild carries the status CHECK constraint forward VERBATIM, so the door V23 closed
  ///     against a direct writer stays closed, and rows and every execution column are copied
  ///     verbatim so no chain changes identity or CAS state.</para>
  ///     <para>CONDITIONAL ON <c>chains</c> EXISTING, because a migration runs against every
  ///     historical shape of this database and one stamped below V23 does not have the table yet
  ///     (the V26/V28/V29/V31 precedent).</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV33(SqliteConnection connection)
  {
    if (!TableExists(connection, "chains"))
    {
      return;
    }

    Execute(connection, "PRAGMA foreign_keys = OFF;");
    try
    {
      string sql = """
          CREATE TABLE chains_v33 (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              workspace_id TEXT NOT NULL,
              plan_id INTEGER NOT NULL,
              plan_version INTEGER NOT NULL,
              title TEXT NOT NULL,
              status TEXT NOT NULL CHECK (status IN ('Running', 'Parked', 'Completed', 'Abandoned')),
              park_reason TEXT,
              parked_at_position INTEGER,
              session_id TEXT,
              created_at TEXT NOT NULL,
              updated_at TEXT NOT NULL,
              version INTEGER NOT NULL,
              final_session_id TEXT
          );
          INSERT INTO chains_v33 (id, workspace_id, plan_id, plan_version, title, status, park_reason,
              parked_at_position, session_id, created_at, updated_at, version, final_session_id)
              SELECT id, workspace_id, plan_id, plan_version, title, status, park_reason,
                  parked_at_position, session_id, created_at, updated_at, version, NULL FROM chains;
          DROP TABLE chains;
          ALTER TABLE chains_v33 RENAME TO chains;
          CREATE INDEX IF NOT EXISTS ix_chains_ws ON chains (workspace_id, id);
          CREATE INDEX IF NOT EXISTS ix_chains_plan ON chains (workspace_id, plan_id);
          """;
      using SqliteTransaction transaction = connection.BeginTransaction();
      using SqliteCommand command = connection.CreateCommand();
      command.Transaction = transaction;
      command.CommandText = sql;
      _ = command.ExecuteNonQuery();
      transaction.Commit();
    }
    finally
    {
      Execute(connection, "PRAGMA foreign_keys = ON;");
    }
  }

  /// <summary>The shared file-claim table (issue #363): one row per claimed file per
  ///     workspace, read and written by every conversation host in that workspace.</summary>
  private static void ApplyV34(SqliteConnection connection)
  {
    string sql = """
        CREATE TABLE IF NOT EXISTS file_claims (
            workspace_id TEXT NOT NULL,
            path         TEXT NOT NULL,
            session_id   TEXT NOT NULL,
            expiry       TEXT NOT NULL,
            PRIMARY KEY (workspace_id, path)
        );
        """;
    Execute(connection, sql);
  }

  /// <summary>V35 adds <c>chain_steps.group_id</c> and <c>chain_steps.worktree_path</c>: the
  ///     group a step runs in, and the git worktree its session is anchored to.
  ///     <para>BOTH ARE NULLABLE AND BOTH MEAN 'NOT IN A GROUP' WHEN NULL. Only a group member
  ///     gets either fact, so a sequential step carries neither - and every step that existed
  ///     before this migration ran was sequential, which is why no backfill is needed and a
  ///     written guess would fabricate a group that never ran.</para>
  ///     <para>THE TABLE IS REBUILT (the V23/V26/V28/V29/V31 idiom) rather than altered in
  ///     place: the rebuild carries the status, role and non-negative CHECK constraints forward
  ///     VERBATIM, so the doors those migrations closed against a direct writer stay closed, and
  ///     rows, positions and every execution column are copied verbatim so no chain changes
  ///     identity or CAS state.</para>
  ///     <para>CONDITIONAL ON <c>chain_steps</c> EXISTING, because a migration runs against every
  ///     historical shape of this database and one stamped below V23 does not have the table yet
  ///     (the V26/V28/V29/V31 precedent).</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV35(SqliteConnection connection)
  {
    if (!TableExists(connection, "chain_steps"))
    {
      return;
    }

    Execute(connection, "PRAGMA foreign_keys = OFF;");
    try
    {
      string sql = """
          CREATE TABLE chain_steps_v35 (
              chain_id INTEGER NOT NULL REFERENCES chains(id),
              position INTEGER NOT NULL,
              status TEXT NOT NULL CHECK (status IN ('Pending', 'Running', 'Done', 'Failed', 'Skipped', 'Parked')),
              session_id TEXT,
              attempts INTEGER NOT NULL,
              outcome TEXT,
              actor TEXT NOT NULL,
              claimed_at TEXT,
              completed_at TEXT,
              role TEXT NOT NULL DEFAULT 'Implement' CHECK (role IN ('Implement', 'Review')),
              role_model TEXT,
              served_model TEXT,
              review_attempts INTEGER NOT NULL DEFAULT 0 CHECK (review_attempts >= 0),
              invalidated_by TEXT,
              group_id INTEGER,
              worktree_path TEXT,
              PRIMARY KEY (chain_id, position)
          );
          INSERT INTO chain_steps_v35 (chain_id, position, status, session_id, attempts, outcome,
              actor, claimed_at, completed_at, role, role_model, served_model, review_attempts,
              invalidated_by, group_id, worktree_path)
              SELECT chain_id, position, status, session_id, attempts, outcome, actor,
                  claimed_at, completed_at, role, role_model, served_model, review_attempts,
                  invalidated_by, NULL, NULL FROM chain_steps;
          DROP TABLE chain_steps;
          ALTER TABLE chain_steps_v35 RENAME TO chain_steps;
          """;
      using SqliteTransaction transaction = connection.BeginTransaction();
      using SqliteCommand command = connection.CreateCommand();
      command.Transaction = transaction;
      command.CommandText = sql;
      _ = command.ExecuteNonQuery();
      transaction.Commit();
    }
    finally
    {
      Execute(connection, "PRAGMA foreign_keys = ON;");
    }
  }

  /// <summary>V36 adds <c>chain_steps.worktree_branch</c>: the branch checked out in the git
  ///     worktree the step's session runs in.
  ///     <para>STORED, NOT DERIVED FROM THE PATH. The reconciler merges the group's branches after
  ///     every member's session has closed, and a branch name inferred from a directory is a
  ///     second source of truth that can disagree with what git actually checked out.</para>
  ///     <para>NULLABLE AND NULL MEANS 'NOT IN A WORKTREE': only a group member gets one, and
  ///     every step that existed before this migration ran in the workspace checkout, so no
  ///     backfill is needed and a written guess would fabricate a branch that never existed.
  ///     </para>
  ///     <para>A PLAIN COLUMN ADD, unlike the V35 rebuild: this column carries no CHECK
  ///     constraint, so there is no door to carry forward, and <see cref="AddColumnIfMissing"/>
  ///     makes the one non-idempotent statement safe to re-run.</para>
  ///     <para>CONDITIONAL ON <c>chain_steps</c> EXISTING, because a migration runs against every
  ///     historical shape of this database and one stamped below V23 does not have the table
  ///     yet.</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV36(SqliteConnection connection)
  {
    if (!TableExists(connection, "chain_steps"))
    {
      return;
    }

    AddColumnIfMissing(connection,
        "SELECT COUNT(*) FROM pragma_table_info('chain_steps') WHERE name = 'worktree_branch';",
        "ALTER TABLE chain_steps ADD COLUMN worktree_branch TEXT NULL;");
  }
  /// <summary>V37 drops <c>chain_steps.role_model</c> and <c>chain_steps.served_model</c>: the two
  ///     model facts a chain step used to carry.
  ///     <para>A STEP CARRIES NO MODEL. Its session runs on the model the workspace has
  ///     selected, exactly as every other session does, so a per-step model was a second place a
  ///     model choice could be made and a second thing that could disagree with the one the user
  ///     actually picked.</para>
  ///     <para>THE TABLE IS REBUILT (the V23/V28/V35 idiom) rather than altered in place, because
  ///     SQLite cannot drop a column: the rebuild carries the status and role CHECK constraints
  ///     forward VERBATIM, so the doors those migrations closed against a direct writer stay
  ///     closed, and rows, positions and every execution column are copied verbatim so no chain
  ///     changes identity or CAS state.</para>
  ///     <para>CONDITIONAL ON <c>chain_steps</c> EXISTING, because a migration runs against every
  ///     historical shape of this database and one stamped below V23 does not have the table
  ///     yet.</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV37(SqliteConnection connection)
  {
    if (!TableExists(connection, "chain_steps"))
    {
      return;
    }

    Execute(connection, "PRAGMA foreign_keys = OFF;");
    try
    {
      string sql = """
          CREATE TABLE chain_steps_v37 (
              chain_id INTEGER NOT NULL REFERENCES chains(id),
              position INTEGER NOT NULL,
              status TEXT NOT NULL CHECK (status IN ('Pending', 'Running', 'Done', 'Failed', 'Skipped', 'Parked')),
              session_id TEXT,
              attempts INTEGER NOT NULL,
              outcome TEXT,
              actor TEXT NOT NULL,
              claimed_at TEXT,
              completed_at TEXT,
              role TEXT NOT NULL DEFAULT 'Implement' CHECK (role IN ('Implement', 'Review')),
              review_attempts INTEGER NOT NULL DEFAULT 0 CHECK (review_attempts >= 0),
              invalidated_by TEXT,
              group_id INTEGER,
              worktree_path TEXT,
              worktree_branch TEXT,
              PRIMARY KEY (chain_id, position)
          );
          INSERT INTO chain_steps_v37 (chain_id, position, status, session_id, attempts, outcome,
              actor, claimed_at, completed_at, role, review_attempts, invalidated_by, group_id,
              worktree_path, worktree_branch)
              SELECT chain_id, position, status, session_id, attempts, outcome, actor,
                  claimed_at, completed_at, role, review_attempts, invalidated_by, group_id,
                  worktree_path, worktree_branch FROM chain_steps;
          DROP TABLE chain_steps;
          ALTER TABLE chain_steps_v37 RENAME TO chain_steps;
          """;
      using SqliteTransaction transaction = connection.BeginTransaction();
      using SqliteCommand command = connection.CreateCommand();
      command.Transaction = transaction;
      command.CommandText = sql;
      _ = command.ExecuteNonQuery();
      transaction.Commit();
    }
    finally
    {
      Execute(connection, "PRAGMA foreign_keys = ON;");
    }
  }

  /// <summary>V38 adds <c>plan_reviews.step_design</c>: the fourth rubric dimension a review
  ///     scores - whether each step states what must be observably true rather than a procedure
  ///     to follow (#217).
  ///     <para>A PLAIN COLUMN ADD WITH A CONSTANT DEFAULT, unlike the V35/V37 rebuild: the column
  ///     carries a CHECK constraint a rebuild would have to carry forward, but adding it with a
  ///     constant default is legal in SQLite and <see cref="AddColumnIfMissing"/> makes the one
  ///     non-idempotent statement safe to re-run, so no table is dropped and no row is copied.
  ///     </para>
  ///     <para>EXISTING ROWS BECOME 0. A review recorded before this dimension existed genuinely
  ///     has no value for it, and 0 is the only number that says so without fabricating a
  ///     mid-scale measurement no reviewer wrote. The WRITE path is where a missing score is
  ///     refused: <c>workflow.review</c> names <c>stepDesign</c> as required, so the default is
  ///     reachable only by a row that predates the column.</para>
  ///     <para>CONDITIONAL ON <c>plan_reviews</c> EXISTING, because a migration runs against every
  ///     historical shape of this database and one stamped below V27 does not have the table yet
  ///     (the V26/V28/V36 precedent).</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV38(SqliteConnection connection)
  {
    if (!TableExists(connection, "plan_reviews"))
    {
      return;
    }

    AddColumnIfMissing(connection,
        "SELECT COUNT(*) FROM pragma_table_info('plan_reviews') WHERE name = 'step_design';",
        "ALTER TABLE plan_reviews ADD COLUMN step_design INTEGER NOT NULL DEFAULT 0 "
        + "CHECK (step_design >= 0);");
  }
  private static void ApplyV32(SqliteConnection connection)
  {
    if (!TableExists(connection, "agents"))
    {
      return;
    }

    Execute(connection, "PRAGMA foreign_keys = OFF;");
    try
    {
      string sql = """
          CREATE TABLE agents_v32 (
              id             TEXT PRIMARY KEY,
              parent_id      TEXT NULL,
              depth          INTEGER NULL,
              status         INTEGER NOT NULL,
              failure_reason INTEGER NULL,
              model_used     TEXT NOT NULL,
              label          TEXT NULL,
              task_prompt    TEXT NOT NULL,
              created_at     TEXT NOT NULL,
              completed_at   TEXT NULL,
              final_report   TEXT NULL,
              workspace_id   TEXT NULL,
              provider       TEXT NULL,
              attempts       INTEGER NOT NULL DEFAULT 0,
              phase          INTEGER NULL,
              contract       TEXT NULL
          );
          INSERT INTO agents_v32 (id, parent_id, depth, status, failure_reason, model_used, label,
              task_prompt, created_at, completed_at, final_report, workspace_id, provider, attempts,
              phase, contract)
              SELECT id, parent_id, depth, status, failure_reason, model_used, label, task_prompt,
                  created_at, completed_at, final_report, workspace_id, provider, attempts, phase,
                  contract FROM agents;
          DROP TABLE agents;
          ALTER TABLE agents_v32 RENAME TO agents;
          CREATE INDEX IF NOT EXISTS ix_agents_ws_created ON agents (workspace_id, created_at);
          """;
      using SqliteTransaction transaction = connection.BeginTransaction();
      using SqliteCommand command = connection.CreateCommand();
      command.Transaction = transaction;
      command.CommandText = sql;
      _ = command.ExecuteNonQuery();
      transaction.Commit();
    }
    finally
    {
      Execute(connection, "PRAGMA foreign_keys = ON;");
    }
  }

  /// <summary>V39 collapses workspace ids that are the SAME DIRECTORY spelled differently (issue
  ///     #374): a trailing separator made one folder two workspaces, so rows written under one
  ///     spelling were invisible to a session bound to the other - a plan its own chain could not
  ///     read, a ledger forked in two.
  ///     <para>THE TARGET SPELLING IS THE NORMALIZED ONE, the form <c>WorkspaceIdentity.For</c>
  ///     mints, and the repair runs in the order that keeps every reference intact: rows are MOVED
  ///     to the target spelling first and the identity table is re-pointed last, so a chain never
  ///     loses its plan and a review never loses its plan while the two disagree.</para>
  ///     <para>A COLLISION IS RESOLVED BY THE STORE'S OWN SEMANTICS. A state key keeps the value
  ///     stamped LATEST, because the last write is what a key holds; a claim and an archived tool
  ///     output keep the row already under the target, because both are leases or content-addressed
  ///     copies with nothing to lose; an append-only event log keeps BOTH rows, because an event
  ///     that happened is not a duplicate of one that also happened.</para>
  ///     <para>THE USAGE LEDGER IS REPAIRED IN PLACE: a usage event carries the workspace id in its
  ///     JSON payload and the spend read matches that string exactly, so moving the row without
  ///     rewriting the payload would leave the spend attributed to a spelling that no longer exists
  ///     anywhere else.</para>
  ///     <para>IDEMPOTENT BY CONSTRUCTION: the step looks for ids that differ from their normalized
  ///     form, and after it runs there are none left.</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV39(SqliteConnection connection) => RepairWorkspaceSpellings(connection);

  /// <summary>V41 runs the SAME repair V39 ran, because V39 repaired only the rows that existed
  ///     when it ran and the create path kept minting new forks afterwards: a session opened from
  ///     a folder picker stamped the raw directory path, so one directory forked again on every
  ///     open. The two versions share one body so the repair cannot drift, and running it over an
  ///     already-repaired database writes nothing.</summary>
  private static void ApplyV41(SqliteConnection connection) => RepairWorkspaceSpellings(connection);

  /// <summary>V42 retires the review role: <c>chain_steps.role</c> becomes Implement | Refine,
  ///     every historical 'Review' row becomes 'Refine', and <c>review_attempts</c> is dropped
  ///     with the round-trip budget it counted.
  ///     <para>THE ROLE CHANGED MEANING, NOT ONLY SPELLING, so the rows are REWRITTEN rather
  ///     than carried: a step that was going to judge finished work now makes the plan
  ///     executable, and leaving the old value would fail the new CHECK and make the row
  ///     unreadable.</para>
  ///     <para>THE COUNTER GOES WITH THE MECHANISM. <c>review_attempts</c> bounded how many
  ///     times a reviewer could send a step back; with no reviewer there is no round trip to
  ///     bound, and a column nothing reads is a second answer to a question with none.</para>
  ///     <para>THE TABLE IS REBUILT (the V23/V28/V35/V37 idiom) because SQLite cannot drop a
  ///     column: the rebuild carries the status CHECK forward VERBATIM so the door that
  ///     migration closed against a direct writer stays closed, and every other column is
  ///     copied so no chain changes identity or CAS state.</para>
  ///     <para>CONDITIONAL ON <c>chain_steps</c> EXISTING, because a migration runs against
  ///     every historical shape of this database and one stamped below V23 does not have the
  ///     table yet.</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV42(SqliteConnection connection)
  {
    if (!TableExists(connection, "chain_steps"))
    {
      return;
    }

    Execute(connection, "PRAGMA foreign_keys = OFF;");
    try
    {
      string sql = """
          CREATE TABLE chain_steps_v42 (
              chain_id INTEGER NOT NULL REFERENCES chains(id),
              position INTEGER NOT NULL,
              status TEXT NOT NULL CHECK (status IN ('Pending', 'Running', 'Done', 'Failed', 'Skipped', 'Parked')),
              session_id TEXT,
              attempts INTEGER NOT NULL,
              outcome TEXT,
              actor TEXT NOT NULL,
              claimed_at TEXT,
              completed_at TEXT,
              role TEXT NOT NULL DEFAULT 'Implement' CHECK (role IN ('Implement', 'Refine')),
              invalidated_by TEXT,
              group_id INTEGER,
              worktree_path TEXT,
              worktree_branch TEXT,
              PRIMARY KEY (chain_id, position)
          );
          INSERT INTO chain_steps_v42 (chain_id, position, status, session_id, attempts, outcome,
              actor, claimed_at, completed_at, role, invalidated_by, group_id,
              worktree_path, worktree_branch)
              SELECT chain_id, position, status, session_id, attempts, outcome, actor,
                  claimed_at, completed_at,
                  CASE role WHEN 'Review' THEN 'Refine' ELSE role END,
                  invalidated_by, group_id, worktree_path, worktree_branch
              FROM chain_steps;
          DROP TABLE chain_steps;
          ALTER TABLE chain_steps_v42 RENAME TO chain_steps;
          """;
      using SqliteTransaction transaction = connection.BeginTransaction();
      using SqliteCommand command = connection.CreateCommand();
      command.Transaction = transaction;
      command.CommandText = sql;
      _ = command.ExecuteNonQuery();
      transaction.Commit();
    }
    finally
    {
      Execute(connection, "PRAGMA foreign_keys = ON;");
    }
  }

  /// <summary>V43 strips the image bytes history already holds: every embedded base64 payload in
  ///     <c>agent_messages.meta_json</c> becomes a record of what was there, and the file is
  ///     reclaimed so the space returns to the disk rather than sitting in free pages.
  ///     <para>IT RUNS ONCE, INSIDE THE MIGRATION, and never on startup again: the runner advances
  ///     <c>user_version</c> past it, which is the only reason a 900 MB rewrite is allowed to exist
  ///     at all. What it measured and did is left in <c>migration_reports</c> - the audit trail of
  ///     a one-way operation, readable by anything that can query the database.</para>
  ///     <para>CONDITIONAL ON <c>agent_messages</c> EXISTING, because a migration runs against every
  ///     historical shape of this database and one stamped below V2 does not have the table. It
  ///     also runs against a database that holds no messages at all, which is the ordinary case for
  ///     a fresh install: the strip measures zero, writes nothing, and the version advances.</para>
  ///     <para>THE RECLAIM IS THE LAST THING THAT HAPPENS and it is outside the strip's transaction,
  ///     because VACUUM cannot run inside one. A reclaim that cannot take the lock throws, so the
  ///     version stays behind and the next start finishes only the reclaim - never a record
  ///     claiming a reclaimed file that still holds the free pages.</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV43(SqliteConnection connection)
  {
    // The record's table comes first, so the strip has somewhere to write what it measured
    // whatever shape the database arrived in. It is this step's own table, not a preference:
    // a migration's audit row is neither the app's nor the user's choice.
    EmbeddedImagePayloadStrip.CreateReportTable(connection);
    if (!TableExists(connection, "agent_messages"))
    {
      return;
    }

    _ = EmbeddedImagePayloadStrip.Run(connection);
  }

  /// <summary>V44 removes the reasoning traces this database already holds, and reclaims the file
  ///     so the space returns to the disk rather than sitting in free pages.
  ///     <para>IT RUNS ONCE, INSIDE THE MIGRATION, for the same reason V43 does: a rewrite of
  ///     hundreds of megabytes is only acceptable when the runner advances <c>user_version</c>
  ///     past it. What it measured and deleted is left in <c>migration_reports</c>.</para>
  ///     <para>CONDITIONAL ON <c>agent_events</c> EXISTING, because a migration runs against every
  ///     historical shape of this database; a fresh install reaches this step with the table
  ///     empty, measures zero, writes that, and advances.</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV44(SqliteConnection connection)
  {
    EmbeddedImagePayloadStrip.CreateReportTable(connection);
    if (!TableExists(connection, "agent_events"))
    {
      return;
    }

    _ = ReasoningTraceRetention.Run(connection);
  }

  /// <summary>The repair both V39 and V41 apply: every workspace id that is a second spelling of
  ///     one directory is moved onto the normalized form.</summary>
  /// <param name="connection">The connection the repair runs on.</param>
  private static void RepairWorkspaceSpellings(SqliteConnection connection)
  {
    string[] respelled = [.. DistinctWorkspaceIds(connection)
        .Where(id => !string.Equals(id, WorkspaceIdentity.Normalize(id), StringComparison.Ordinal))];
    if (respelled.Length == 0)
    {
      return;
    }

    using SqliteTransaction transaction = connection.BeginTransaction();
    foreach (string source in respelled)
    {
      string target = WorkspaceIdentity.Normalize(source);
      foreach ((string table, string statement) in WorkspaceRespellStatements)
      {
        if (!TableExists(connection, table))
        {
          continue;
        }

        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        // Named decision (CA2100): every statement is a constant whose identifiers are literals;
        // the two values it carries arrive as parameters.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
        command.CommandText = statement;
#pragma warning restore CA2100 // Review SQL query for security vulnerabilities
        _ = command.Parameters.AddWithValue("@source", source);
        _ = command.Parameters.AddWithValue("@target", target);
        _ = command.ExecuteNonQuery();
      }
    }

    transaction.Commit();
  }

  /// <summary>V40 drops the learned-skill tables: built-in skills live in the Skill Domain
  ///     assembly and every other skill is a file in a configured directory, so the database
  ///     holds no skill rows at all.</summary>
  private static void ApplyV40(SqliteConnection connection)
  {
    string sql = """
        DROP INDEX IF EXISTS ix_skill_usage_name;
        DROP TABLE IF EXISTS skill_usage;
        DROP TABLE IF EXISTS skill_versions;
        DROP TABLE IF EXISTS learned_skills;
        """;
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): the statement is a literal declared here, never user input.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100 // Review SQL query for security vulnerabilities
    _ = command.ExecuteNonQuery();
  }

  /// <summary>Every workspace id this database holds, read from each column that carries one and
  ///     from the usage payloads that stamp their own.</summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static List<string> DistinctWorkspaceIds(SqliteConnection connection)
  {
    (string Table, string Sql)[] sources =
    [
        ("state_keys", "SELECT DISTINCT workspace_id FROM state_keys WHERE workspace_id IS NOT NULL;"),
        ("transitions", "SELECT DISTINCT workspace_id FROM transitions WHERE workspace_id IS NOT NULL;"),
        ("state_events", "SELECT DISTINCT workspace_id FROM state_events WHERE workspace_id IS NOT NULL;"),
        ("plans", "SELECT DISTINCT workspace_id FROM plans WHERE workspace_id IS NOT NULL;"),
        ("agents", "SELECT DISTINCT workspace_id FROM agents WHERE workspace_id IS NOT NULL;"),
        ("command_runs", "SELECT DISTINCT workspace_id FROM command_runs WHERE workspace_id IS NOT NULL;"),
        ("file_claims", "SELECT DISTINCT workspace_id FROM file_claims WHERE workspace_id IS NOT NULL;"),
        ("tool_output_archive", "SELECT DISTINCT workspace_id FROM tool_output_archive WHERE workspace_id IS NOT NULL;"),
        ("mcp_servers", "SELECT DISTINCT workspace_id FROM mcp_servers WHERE workspace_id IS NOT NULL;"),
        ("workspace_identities", "SELECT DISTINCT id FROM workspace_identities;"),
        ("workspace_identities", "SELECT DISTINCT root FROM workspace_identities;"),
        ("agent_events", "SELECT DISTINCT json_extract(payload_json, '$.WorkspaceId') FROM agent_events WHERE type = 'usage' AND json_valid(payload_json) AND json_extract(payload_json, '$.WorkspaceId') IS NOT NULL;"),
    ];

    List<string> ids = [];
    foreach ((string table, string sql) in sources)
    {
      if (!TableExists(connection, table))
      {
        continue;
      }

      using SqliteCommand command = connection.CreateCommand();
      // Named decision (CA2100): every statement is a literal declared in this class.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
      command.CommandText = sql;
#pragma warning restore CA2100 // Review SQL query for security vulnerabilities
      using SqliteDataReader reader = command.ExecuteReader();
      while (reader.Read())
      {
        ids.Add(reader.GetString(0));
      }
    }

    return ids;
  }

  /// <summary>The repair itself, in the order that keeps every reference intact: the records move
  ///     to the target spelling, then the identity table is re-pointed.
  ///     <para>EACH STATEMENT NAMES THE TABLE IT TOUCHES, because a migration runs against every
  ///     historical shape of this database and one of these tables (<c>tool_output_archive</c>)
  ///     was created by a build this migration table no longer contains.</para></summary>
  private static readonly (string Table, string Sql)[] WorkspaceRespellStatements =
  [
      // Records first: ids are global, so moving both sides of a plan/chain or plan/review
      // reference keeps it resolving.
      ("plans", "UPDATE plans SET workspace_id=@target WHERE workspace_id=@source;"),
      ("transitions", "UPDATE transitions SET workspace_id=@target WHERE workspace_id=@source;"),
      ("state_events", "UPDATE state_events SET workspace_id=@target WHERE workspace_id=@source;"),
      ("command_runs", "UPDATE command_runs SET workspace_id=@target WHERE workspace_id=@source;"),
      ("agents", "UPDATE agents SET workspace_id=@target WHERE workspace_id=@source;"),
      // A key holds its LAST WRITE, so the later-stamped fork is the value the merged key keeps.
      ("state_keys", """
      UPDATE state_keys SET
          value = (SELECT s.value FROM state_keys s WHERE s.workspace_id=@source
              AND s.ns=state_keys.ns AND s.name=state_keys.name),
          version = (SELECT s.version FROM state_keys s WHERE s.workspace_id=@source
              AND s.ns=state_keys.ns AND s.name=state_keys.name),
          updated_at = (SELECT s.updated_at FROM state_keys s WHERE s.workspace_id=@source
              AND s.ns=state_keys.ns AND s.name=state_keys.name)
          WHERE workspace_id=@target
              AND EXISTS (SELECT 1 FROM state_keys s WHERE s.workspace_id=@source
                  AND s.ns=state_keys.ns AND s.name=state_keys.name
                  AND s.updated_at > state_keys.updated_at);
      DELETE FROM state_keys WHERE workspace_id=@source
          AND EXISTS (SELECT 1 FROM state_keys t WHERE t.workspace_id=@target
              AND t.ns=state_keys.ns AND t.name=state_keys.name);
      UPDATE state_keys SET workspace_id=@target WHERE workspace_id=@source;
      """),
      // A claim is a lease and an archived output is a content-addressed copy: the row already
      // under the target is the one to keep.
      ("file_claims", "DELETE FROM file_claims WHERE workspace_id=@source AND EXISTS (SELECT 1 FROM file_claims t WHERE t.workspace_id=@target AND t.path=file_claims.path);"),
      ("file_claims", "UPDATE file_claims SET workspace_id=@target WHERE workspace_id=@source;"),
      ("tool_output_archive", "DELETE FROM tool_output_archive WHERE workspace_id=@source AND EXISTS (SELECT 1 FROM tool_output_archive t WHERE t.workspace_id=@target AND t.handle=tool_output_archive.handle);"),
      ("tool_output_archive", "UPDATE tool_output_archive SET workspace_id=@target WHERE workspace_id=@source;"),
      ("mcp_servers", "DELETE FROM mcp_servers WHERE workspace_id=@source AND EXISTS (SELECT 1 FROM mcp_servers t WHERE t.workspace_id=@target AND t.name=mcp_servers.name);"),
      ("mcp_servers", "UPDATE mcp_servers SET workspace_id=@target WHERE workspace_id=@source;"),
      // The spend read matches the payload's own stamp, so the stamp moves with the row.
      ("agent_events", "UPDATE agent_events SET payload_json = json_set(payload_json, '$.WorkspaceId', @target) WHERE type = 'usage' AND json_valid(payload_json) AND json_extract(payload_json, '$.WorkspaceId') = @source;"),
      // The identity table last: it is what every other row's spelling is resolved against.
      // Its two columns are each UNIQUE, so a value is only ever moved onto one that is free -
      // and a row left holding a value another row already claims is dropped, because one
      // directory has one identity and one identity has one directory.
      ("workspace_identities", "UPDATE workspace_identities SET id=@target WHERE id=@source AND NOT EXISTS (SELECT 1 FROM workspace_identities t WHERE t.id=@target);"),
      ("workspace_identities", "DELETE FROM workspace_identities WHERE id=@source;"),
      ("workspace_identities", "UPDATE workspace_identities SET root=@target WHERE root=@source AND NOT EXISTS (SELECT 1 FROM workspace_identities t WHERE t.root=@target);"),
      ("workspace_identities", "DELETE FROM workspace_identities WHERE root=@source;"),
  ];

  /// <summary>V50 replaces the plan tables with the workflow tables.
  ///     <para>THE DROPS ARE CONDITIONAL, one table at a time: a migration runs against every
  ///     historical shape of this database, and one stamped below V13 never had a plan table at
  ///     all.</para>
  ///     <para>THE HISTORICAL STEPS THAT CREATE THE PLAN TABLES STAY, so a fresh database walks
  ///     the same path an existing one did and this is the only step that removes them.</para>
  ///     <para>FOREIGN KEYS ARE OFF AROUND THE DROPS for the reason the V20/V21/V24 rebuilds do
  ///     it: a child table names its parent, and the order the drops land in must not matter.
  ///     </para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV50(SqliteConnection connection)
  {
    Execute(connection, "PRAGMA foreign_keys = OFF;");
    try
    {
      using SqliteTransaction transaction = connection.BeginTransaction();
      foreach (string table in (string[])["plan_reviews", "plan_steps", "plans"])
      {
        if (!TableExists(connection, table))
        {
          continue;
        }

        using SqliteCommand drop = connection.CreateCommand();
        drop.Transaction = transaction;
        // Named decision (CA2100, S2077): the identifier comes from the literal list above,
        // never from input, and SQLite does not accept a parameter as a table name.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
#pragma warning disable S2077 // Use a parameterized query instead of string formatting
        drop.CommandText = "DROP TABLE " + table + ";";
#pragma warning restore S2077 // Use a parameterized query instead of string formatting
#pragma warning restore CA2100 // Review SQL query for security vulnerabilities
        _ = drop.ExecuteNonQuery();
      }

      transaction.Commit();
    }
    finally
    {
      Execute(connection, "PRAGMA foreign_keys = ON;");
    }

    string sql = """
        CREATE TABLE IF NOT EXISTS workflows (
            id              INTEGER PRIMARY KEY AUTOINCREMENT,
            workspace_id    TEXT NOT NULL,
            name            TEXT NOT NULL,
            description     TEXT,
            yaml            TEXT NOT NULL,
            version         INTEGER NOT NULL,
            evidence_json   TEXT,
            max_concurrency INTEGER NOT NULL,
            created_at      TEXT NOT NULL,
            updated_at      TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_workflows_ws ON workflows (workspace_id, id);

        CREATE TABLE IF NOT EXISTS workflow_runs (
            id                 INTEGER PRIMARY KEY AUTOINCREMENT,
            workspace_id       TEXT NOT NULL,
            workflow_id        INTEGER NOT NULL REFERENCES workflows(id),
            definition_version INTEGER NOT NULL,
            status             TEXT NOT NULL,
            started_at         TEXT,
            ended_at           TEXT,
            checkpoint_id      TEXT,
            session_id         TEXT
        );
        CREATE INDEX IF NOT EXISTS ix_workflow_runs_ws_workflow ON workflow_runs (workspace_id, workflow_id, id);

        CREATE TABLE IF NOT EXISTS workflow_nodes (
            run_id     INTEGER NOT NULL REFERENCES workflow_runs(id),
            action_id  TEXT NOT NULL,
            status     TEXT NOT NULL,
            started_at TEXT,
            ended_at   TEXT,
            detail     TEXT,
            PRIMARY KEY (run_id, action_id)
        );

        CREATE TABLE IF NOT EXISTS workflow_checkpoints (
            run_id        INTEGER NOT NULL REFERENCES workflow_runs(id),
            checkpoint_id TEXT NOT NULL,
            parent_id     TEXT,
            ordinal       INTEGER NOT NULL,
            payload_json  TEXT NOT NULL,
            created_at    TEXT NOT NULL,
            PRIMARY KEY (run_id, checkpoint_id)
        );
        CREATE INDEX IF NOT EXISTS ix_workflow_checkpoints_ordinal ON workflow_checkpoints (run_id, ordinal);
        """;
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): the statement is a literal declared here, never user input.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100 // Review SQL query for security vulnerabilities
    _ = command.ExecuteNonQuery();
  }

  /// <summary>V51 gives a workflow review a record of its own.
  ///     <para>THE TABLE CARRIES NO <c>workspace_id</c>: a review is a child of a workflow, and the
  ///     workflow already carries the workspace, so every statement joins through <c>workflows</c>
  ///     and a review of another workspace's workflow is invisible. A duplicated column would be a
  ///     second copy of one fact that could disagree with the first.</para>
  ///     <para><c>findings_json</c> is the array of cited findings. JSON rather than a child table
  ///     because the findings are read and written as ONE unit with the review and are never
  ///     queried across reviews; a child table would add a join to every read and a second
  ///     ordering to keep consistent for no query it enables.</para>
  ///     <para>APPEND-ONLY: no update, no delete. A review is a historical fact about a version.
  ///     </para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV51(SqliteConnection connection)
  {
    string sql = """
        CREATE TABLE IF NOT EXISTS workflow_reviews (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            workflow_id INTEGER NOT NULL REFERENCES workflows(id),
            workflow_version INTEGER NOT NULL,
            verdict TEXT NOT NULL CHECK (verdict IN ('approve', 'deny', 'approve-with-conditions')),
            reviewer_session_id TEXT NOT NULL,
            reviewer_model TEXT,
            requirement_coverage INTEGER NOT NULL CHECK (requirement_coverage >= 0),
            testability INTEGER NOT NULL CHECK (testability >= 0),
            blast_radius INTEGER NOT NULL CHECK (blast_radius >= 0),
            step_design INTEGER NOT NULL CHECK (step_design >= 0),
            findings_json TEXT NOT NULL,
            notes TEXT,
            created_at TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_workflow_reviews_workflow ON workflow_reviews (workflow_id, id);
        """;
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): the statement is a literal declared here, never user input.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100 // Review SQL query for security vulnerabilities
    _ = command.ExecuteNonQuery();
  }

  /// <summary>V52 gives a workflow run a journal: one row per settled call, keyed by the step id
  ///     the script spells.
  ///     <para>ITS OWN TABLE RATHER THAN A COLUMN ON <c>workflow_runs</c>. The journal is written as
  ///     each call settles, so a run row rewritten on every step would be one row contended by
  ///     concurrent fan-out items; a row per call is what lets a process kill lose at most the call
  ///     in flight.</para>
  ///     <para><c>value_json</c> holds the call's value as the projected JSON the journal records,
  ///     never a live object: a recorded value outlives the process that produced it and the
  ///     assembly that declared its type.</para>
  ///     <para>THE PRIMARY KEY IS (run_id, step_id), which is the replay's own identity for a call:
  ///     a call recorded twice is one call that settled twice, not two calls.</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV52(SqliteConnection connection)
  {
    string sql = """
        CREATE TABLE IF NOT EXISTS workflow_steps (
            run_id     INTEGER NOT NULL REFERENCES workflow_runs(id),
            step_id    TEXT NOT NULL,
            kind       TEXT NOT NULL,
            status     TEXT NOT NULL,
            value_json TEXT,
            started_at TEXT,
            ended_at   TEXT,
            detail     TEXT,
            ordinal    INTEGER NOT NULL,
            PRIMARY KEY (run_id, step_id)
        );
        CREATE INDEX IF NOT EXISTS ix_workflow_steps_ordinal ON workflow_steps (run_id, ordinal);
        """;
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): the statement is a literal declared here, never user input.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100 // Review SQL query for security vulnerabilities
    _ = command.ExecuteNonQuery();
  }

  /// <summary>V53 records what a run executed and what it produced: the fingerprint of the script
  ///     it started with, and the value the script returned.
  ///     <para>THE FINGERPRINT IS WHAT MAKES A RESUME SAFE. A replay re-executes the script from
  ///     the top and matches each call to its journal row by id, so a script edited between two
  ///     runs would replay a journal that no longer describes it. A run recorded before this
  ///     column existed carries null, which reads as 'readable but not resumable' rather than as a
  ///     corrupt record - so the column is nullable and no backfill is possible or wanted.</para>
  ///     <para><c>exit_value</c> is the script's output as the exec engine reports it: every line
  ///     it printed plus the value it returned.</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV53(SqliteConnection connection)
  {
    // EACH COLUMN IS ADDED ONLY WHEN IT IS MISSING. ALTER TABLE is the one statement a migration
    // cannot re-run, and the runner re-reads user_version before every step precisely so a
    // partially-applied migration resumes - which a bare ALTER would turn into a duplicate-column
    // failure on the second attempt.
    AddColumnIfMissing(connection,
        "SELECT COUNT(*) FROM pragma_table_info('workflow_runs') WHERE name='script_fingerprint';",
        "ALTER TABLE workflow_runs ADD COLUMN script_fingerprint TEXT;");
    AddColumnIfMissing(connection,
        "SELECT COUNT(*) FROM pragma_table_info('workflow_runs') WHERE name='exit_value';",
        "ALTER TABLE workflow_runs ADD COLUMN exit_value TEXT;");
  }

  /// <summary>V54 records where a definition's script lives: the absolute path of the file it
  ///     was created from, or null when it was created from inline source.
  ///     <para>IT IS WHAT TIES A DEFINITION TO A FILE. A workflow directory holds scripts, and a
  ///     script started by path creates the definition that records its runs - so without this
  ///     column the catalog could not say what a file last did, and a start could not tell
  ///     whether the file it was pointed at is the one its runs describe.</para>
  ///     <para>NULL IS THE OLD SHAPE, NOT A MISSING VALUE. Every definition recorded before
  ///     workflow directories existed was created from inline source and carries no file, which
  ///     reads as 'this definition is its own copy of the text' rather than as a corrupt row.
  ///     </para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV54(SqliteConnection connection) =>
      AddColumnIfMissing(connection,
          "SELECT COUNT(*) FROM pragma_table_info('workflows') WHERE name='script_path';",
          "ALTER TABLE workflows ADD COLUMN script_path TEXT;");

  /// <summary>V55 removes the two structures only the deleted graph runtime used, and the
  ///     smoke-test definitions and runs that were its only rows.
  ///     <para><c>workflow_checkpoints</c> GOES WITH THE RUNTIME THAT WROTE IT. Resume is a
  ///     replay of the journal - <c>workflow_steps</c> - so nothing reads a checkpoint, and a
  ///     table nothing reads is a second answer to a question that already has one.</para>
  ///     <para><c>workflow_runs.checkpoint_id</c> IS THE SAME FACT IN A COLUMN. It held the id of
  ///     the row above, so it goes with it; a run resumes from its journal and needs no other
  ///     pointer.</para>
  ///     <para>THE SMOKE-TEST ROWS ARE THE LAST DECLARATIVE DEFINITIONS. They are YAML documents
  ///     recorded before scripts existed, so they cannot run under the current runner and their
  ///     journals are empty - one of them is even stuck at Running with nothing driving it. The
  ///     plan retires them rather than migrating them, because a script is a file and a stored
  ///     YAML document is the shape being removed.</para>
  ///     <para>EVERY STEP IS CONDITIONAL. A migration runs against every historical shape of this
  ///     database, a database stamped below V50 has no workflow table at all, and a database that
  ///     already ran this step has neither the column nor the rows.</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV55(SqliteConnection connection)
  {
    Execute(connection, "PRAGMA foreign_keys = OFF;");
    try
    {
      using SqliteTransaction transaction = connection.BeginTransaction();
      foreach (string statement in (string[])
      [
          "DROP TABLE IF EXISTS workflow_checkpoints;",
          "DELETE FROM workflow_nodes WHERE run_id IN (SELECT id FROM workflow_runs WHERE workflow_id IN (SELECT id FROM workflows WHERE name = 'smoke-live' AND yaml LIKE 'kind: Workflow%'));",
          "DELETE FROM workflow_steps WHERE run_id IN (SELECT id FROM workflow_runs WHERE workflow_id IN (SELECT id FROM workflows WHERE name = 'smoke-live' AND yaml LIKE 'kind: Workflow%'));",
          "DELETE FROM workflow_reviews WHERE workflow_id IN (SELECT id FROM workflows WHERE name = 'smoke-live' AND yaml LIKE 'kind: Workflow%');",
          "DELETE FROM workflow_runs WHERE workflow_id IN (SELECT id FROM workflows WHERE name = 'smoke-live' AND yaml LIKE 'kind: Workflow%');",
          "DELETE FROM workflows WHERE name = 'smoke-live' AND yaml LIKE 'kind: Workflow%';",
      ])
      {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        // Named decision (CA2100): every statement is a literal declared above, never input.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
        command.CommandText = statement;
#pragma warning restore CA2100 // Review SQL query for security vulnerabilities
        _ = command.ExecuteNonQuery();
      }

      transaction.Commit();
    }
    finally
    {
      Execute(connection, "PRAGMA foreign_keys = ON;");
    }

    // DROP COLUMN is the one statement a migration cannot re-run, so the catalog check is what
    // makes it safe - the same reason AddColumnIfMissing exists for the opposite direction.
    if (ColumnExists(connection, "workflow_runs", "checkpoint_id"))
    {
      Execute(connection, "ALTER TABLE workflow_runs DROP COLUMN checkpoint_id;");
    }

    // THE RECLAIM IS THE LAST THING THAT HAPPENS, and it is outside the deletes' transaction
    // because VACUUM cannot run inside one. Dropping a table frees its pages rather than
    // returning them, so without this the file keeps the space as freelist pages forever - the
    // opposite of what the strip migrations exist to guarantee.
    Execute(connection, "VACUUM;");
  }

  /// <summary>V56 gives a run a LOG: the lines it reported as it advanced, in the order it
  ///     reported them, kept after the process that wrote them is gone.
  ///     <para>ITS OWN TABLE, AND NOT THE JOURNAL. <c>workflow_steps</c> is the replay's input -
  ///     one row per settled call, replaced when that call re-runs - and it exists so a resume
  ///     can skip work. A log line is what a person reads: it keeps every message the script
  ///     wrote, including the ones a replay never consults, and a step that re-runs contributes
  ///     a second line rather than overwriting the first.</para>
  ///     <para>THE ID IS THE ORDER. Rows are appended and read back by it, so two lines written
  ///     in the same millisecond keep the sequence they were written in - which a timestamp
  ///     alone cannot promise.</para>
  ///     <para>A DATABASE STAMPED BELOW V52 HAS NO <c>workflow_runs</c> TABLE, so the foreign
  ///     key is declared only when that table exists; the log is unreachable in that shape
  ///     either way, and a migration that failed on a missing table would strand the database.
  ///     </para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV56(SqliteConnection connection)
  {
    bool hasRuns = TableExists(connection, "workflow_runs");
    string reference = hasRuns ? " REFERENCES workflow_runs(id)" : string.Empty;
    string sql = "CREATE TABLE IF NOT EXISTS workflow_run_log ("
        + "id INTEGER PRIMARY KEY AUTOINCREMENT,"
        + "run_id INTEGER NOT NULL" + reference + ","
        + "at TEXT NOT NULL,"
        + "kind TEXT NOT NULL,"
        + "text TEXT NOT NULL,"
        + "step_id TEXT"
        + ");"
        + "CREATE INDEX IF NOT EXISTS ix_workflow_run_log_run ON workflow_run_log (run_id, id);";
    Execute(connection, sql);
  }

  /// <summary>V57 adds the endpoint-refusal ledger the Cheapest order is built against: one row
  ///     per (workspace, model, provider) that recently refused a call with a 4xx, carrying the
  ///     instant the refusal stops applying.
  ///     <para>THE KEY IS THE PROVIDER, NOT THE ENDPOINT: a refusal body names the provider that
  ///     refused and never the endpoint tag, so a row cannot identify one endpoint of a provider
  ///     and must not pretend to. One row per provider per model is the finest granularity the
  ///     wire supports.</para>
  ///     <para>THE PRIMARY KEY IS THE REPLACEMENT RULE: a provider that refuses again updates its
  ///     own row, so the newer window wins and the table cannot grow by repetition.</para>
  ///     </summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV57(SqliteConnection connection)
  {
    string sql = "CREATE TABLE IF NOT EXISTS endpoint_refusals ("
        + "workspace_id TEXT NOT NULL,"
        + "model_id TEXT NOT NULL,"
        + "provider_name TEXT NOT NULL,"
        + "code TEXT NOT NULL,"
        + "observed_at TEXT NOT NULL,"
        + "expires_at TEXT NOT NULL,"
        + "PRIMARY KEY (workspace_id, model_id, provider_name)"
        + ");"
        + "CREATE INDEX IF NOT EXISTS ix_endpoint_refusals_expiry ON endpoint_refusals (expires_at);";
    Execute(connection, sql);
  }

  /// <summary>V58 drops the endpoint-refusal ledger: the Cheapest order is built from the
  ///     health the catalog publishes, so nothing writes or reads these rows.
  ///     <para>THE CREATING STEP IS LEFT ALONE, following the V18/V22/V30 precedent: a shipped
  ///     database already carries the table, and only a versioned step can take it away, while a
  ///     fresh one walks the same path an existing one did so the two cannot diverge.</para>
  ///     <para>THE DROP IS FOLLOWED BY A VACUUM, because dropping a table frees its pages rather
  ///     than returning them.</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV58(SqliteConnection connection)
  {
    Execute(connection, "DROP INDEX IF EXISTS ix_endpoint_refusals_expiry; DROP TABLE IF EXISTS endpoint_refusals;");
    Execute(connection, "VACUUM;");
  }

  /// <summary>V59 clears the concurrency limit every definition was given before 'no ceiling' was
  ///     expressible.
  ///     <para>THE STORED ONE IS A LIMIT NOBODY DECLARED. Every definition created before this
  ///     version carries the harness default of one, because there was no way to say 'this
  ///     definition does not constrain the script'. That default is what serialized every fan-out
  ///     a script wrote: a workflow asking for three concurrent sessions ran them one at a time.
  ///     </para>
  ///     <para>ZERO IS THE MIGRATED VALUE, and it is the honest one for a row whose number was
  ///     never chosen by its author. A limit a user or a script header actually stated is above
  ///     one and is left alone.</para></summary>
  /// <param name="connection">The connection the migration runs on.</param>
  private static void ApplyV59(SqliteConnection connection) =>
      Execute(connection, "UPDATE workflows SET max_concurrency = 0 WHERE max_concurrency = 1;");
}
