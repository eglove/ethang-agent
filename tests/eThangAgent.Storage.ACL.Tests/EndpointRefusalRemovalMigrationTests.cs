using System.Globalization;
using eThangAgent.TestSupport;
using Microsoft.Data.Sqlite;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>Migration V58: the endpoint-refusal ledger is deleted, so the table it wrote goes
///     with it. A V57 database carrying the table upgrades in place, loses exactly that table,
///     and keeps every other table and row; re-opening is a no-op. V57 still CREATES the table
///     on a fresh database so both paths walk the same history - the V18/V22/V30 precedent.
///     </summary>
public sealed class EndpointRefusalRemovalMigrationTests : IDisposable
{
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

  /// <summary>Builds a fully-migrated database, recreates the V57 table, seeds a row into it so
  ///     the drop is proven to take DATA as well as structure, and stamps user_version 57 - the
  ///     exact pre-V58 state.</summary>
  private void SeedV57Shape()
  {
    _ = new AppDatabase(_dbPath);

    using SqliteConnection connection = Open();
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): the SQL is a literal fixture, not user input.
#pragma warning disable CA2100
    command.CommandText = string.Join('\n',
        "CREATE TABLE endpoint_refusals ("
        + "    workspace_id TEXT NOT NULL,"
        + "    model_id TEXT NOT NULL,"
        + "    provider_name TEXT NOT NULL,"
        + "    code TEXT NOT NULL,"
        + "    observed_at TEXT NOT NULL,"
        + "    expires_at TEXT NOT NULL,"
        + "    PRIMARY KEY (workspace_id, model_id, provider_name)"
        + ");",
        "CREATE INDEX ix_endpoint_refusals_expiry ON endpoint_refusals (expires_at);",
        "INSERT INTO endpoint_refusals (workspace_id, model_id, provider_name, code, observed_at, expires_at)",
        "VALUES ('ws-demo', 'deepseek/deepseek-v4.1-flash-1017', 'Sail Research', 'RateLimited', 't', 't');",
        "PRAGMA user_version = 57;");
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }

  [Fact]
  public void V58_Drops_The_Refusal_Table_And_Leaves_Other_Tables_Untouched()
  {
    SeedV57Shape();

    _ = new AppDatabase(_dbPath); // constructor migrates

    using SqliteConnection connection = Open();
    Assert.Equal(AppDatabase.LatestSchemaVersion, Version(connection));
    Assert.Equal(0L, Scalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE name='endpoint_refusals';"));
    Assert.Equal(0L, Scalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE name='ix_endpoint_refusals_expiry';"));
    // Every earlier table is untouched.
    Assert.Equal(1L, Scalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='app_preferences';"));
    Assert.Equal(1L, Scalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='agents';"));
    Assert.Equal(1L, Scalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='state_keys';"));
  }

  [Fact]
  public void V58_Is_Idempotent_Reopening_Is_A_NoOp()
  {
    SeedV57Shape();

    _ = new AppDatabase(_dbPath); // migrate once
    _ = new AppDatabase(_dbPath); // reopen: no-op

    using SqliteConnection connection = Open();
    Assert.Equal(AppDatabase.LatestSchemaVersion, Version(connection));
    Assert.Equal(0L, Scalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE name='endpoint_refusals';"));
  }

  [Fact]
  public void Fresh_Database_Ends_Without_The_Refusal_Table()
  {
    _ = new AppDatabase(_dbPath);

    using SqliteConnection connection = Open();
    Assert.Equal(AppDatabase.LatestSchemaVersion, Version(connection));
    // V57 creates it and V58 drops it: a fresh database walks the same path an existing one
    // did and ends in the same place.
    Assert.Equal(0L, Scalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE name='endpoint_refusals';"));
  }

  private SqliteConnection Open()
  {
    SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = _dbPath }.ToString());
    connection.Open();
    return connection;
  }

  private static int Version(SqliteConnection connection)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "PRAGMA user_version;";
    return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
  }

  private static long Scalar(SqliteConnection connection, string sql)
  {
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): callers pass literal fixture SQL, never user input.
#pragma warning disable CA2100
    command.CommandText = sql;
#pragma warning restore CA2100
    return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
  }
}
