using System.Globalization;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.WorkflowDomain;
using Microsoft.Data.Sqlite;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>Migration V59: every definition's concurrency limit is cleared to 'no ceiling'.
///     <para>THE STORED ONE WAS A LIMIT NOBODY DECLARED. Before 'no ceiling' was expressible,
///     every definition carried the harness default of one - and a limit of one serializes every
///     fan-out a script writes. A workflow asking for three concurrent sessions ran them one at a
///     time, which is the defect this migration removes from rows already on disk.</para>
///     <para>A LIMIT ABOVE ONE IS LEFT ALONE. A number above the default is one an author or a
///     caller actually stated, so clearing it would erase a real decision.</para></summary>
public sealed class WorkflowConcurrencyMigrationTests : IDisposable
{
  private const string Workspace = "C:\\ws\\alpha";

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

  /// <summary>Builds a fully-migrated database, seeds two definitions - one at the harness
  ///     default and one an author stated - and stamps user_version 58, the exact pre-V59 state.
  ///     </summary>
  private void SeedV58Shape()
  {
    _ = new AppDatabase(_dbPath);

    using SqliteConnection connection = Open();
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): the SQL is a literal fixture, not user input.
#pragma warning disable CA2100
    command.CommandText = string.Join('\n',
        "INSERT INTO workflows (workspace_id, name, description, yaml, version, evidence_json,",
        "    max_concurrency, created_at, updated_at)",
        "VALUES (@ws, 'defaulted', NULL, 'return 1;', 1, NULL, 1, @at, @at),",
        "       (@ws, 'stated', NULL, 'return 1;', 1, NULL, 3, @at, @at);",
        "PRAGMA user_version = 58;");
#pragma warning restore CA2100
    _ = command.Parameters.AddWithValue("@ws", Workspace);
    _ = command.Parameters.AddWithValue("@at", DateTimeOffset.UnixEpoch.ToString("O", CultureInfo.InvariantCulture));
    _ = command.ExecuteNonQuery();
  }

  /// <summary>THE DEFAULTED ROW BECOMES NO CEILING, and the stated one keeps its number.</summary>
  [Fact]
  public async Task V59_ClearsTheDefaultLimit_AndLeavesAStatedOneAlone()
  {
    SeedV58Shape();

    _ = new AppDatabase(_dbPath); // constructor migrates

    SqliteWorkflowStore store = new(new AppDatabase(_dbPath), Workspace);
    WorkflowCatalog catalog = Must(await store.ListAsync(null,
        TestContext.Current.CancellationToken).ConfigureAwait(true));

    WorkflowDefinition defaulted = Assert.Single(catalog.Workflows, w => w.Name == "defaulted");
    WorkflowDefinition stated = Assert.Single(catalog.Workflows, w => w.Name == "stated");
    Assert.False(defaulted.HasConcurrencyLimit);
    Assert.Equal(3, stated.MaxConcurrency);
  }

  [Fact]
  public void V59_Is_Idempotent_Reopening_Is_A_NoOp()
  {
    SeedV58Shape();

    _ = new AppDatabase(_dbPath); // migrate once
    _ = new AppDatabase(_dbPath); // reopen: no-op

    using SqliteConnection connection = Open();
    Assert.Equal(AppDatabase.LatestSchemaVersion, Version(connection));
    Assert.Equal(3L, Scalar(connection, "SELECT max_concurrency FROM workflows WHERE name='stated';"));
  }

  /// <summary>Reads one definition, or fails naming why - so a seed that did not take fails on
  ///     the seed rather than on a null dereference.</summary>
  private static T Must<T>(Result<T> result)
  {
    Assert.True(result.IsSuccess, result.Error?.Message ?? "expected success");
    return result.Value;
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
