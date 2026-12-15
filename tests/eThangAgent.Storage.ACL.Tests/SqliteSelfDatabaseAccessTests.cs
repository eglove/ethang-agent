using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL.Ef;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace eThangAgent.Storage.ACL.Tests;

public sealed class SqliteSelfDatabaseAccessTests : IDisposable
{
  private readonly string _dbPath = TemplateDatabase.Copy();
  private readonly AppDatabase _database;
  private readonly SqliteSelfDatabaseAccess _access;

  public SqliteSelfDatabaseAccessTests()
  {
    _database = new AppDatabase(_dbPath);
    _access = new SqliteSelfDatabaseAccess(_database);
  }

  public void Dispose()
  {
    GC.SuppressFinalize(this);
    // Named decision (CA1031): temp-db cleanup is best effort.
#pragma warning disable CA1031, S108 // Do not catch general exception types
    try
    {
      File.Delete(_dbPath);
    }
    catch { }
#pragma warning restore CA1031, S108
  }

  // ---- Describe (db_schema) ----

  [Fact]
  public async Task Describe_ListsMigratedTables_AndHidesInternalOnes()
  {
    Result<SelfDatabaseSchema> schema = await _access.DescribeAsync(false, ct: TestContext.Current.CancellationToken);

    Assert.True(schema.IsSuccess);
    SelfDatabaseSchema s = schema.Value;
    string[] names = [.. s.Objects.Select(o => o.Name)];
    Assert.Contains("state_keys", names);
    Assert.Contains("agents", names);
    Assert.Contains("agent_messages", names);
    // Issue #236: the curated-memories feature is removed, so V18 drops its table,
    // its FTS5 index, and the sync triggers — a migrated database has none of them.
    Assert.DoesNotContain("curated_memories", names);
    Assert.DoesNotContain("curated_memories_fts", names);
    // Issue #298: V22 drops the smart-selection feature's provider_exclusions table.
    Assert.DoesNotContain("provider_exclusions", names);
    // The FTS5 index itself is meaningful; its shadow tables are not.
    Assert.Contains("state_keys_fts", names);
    Assert.DoesNotContain("state_keys_fts_content", names);
    Assert.DoesNotContain("sqlite_sequence", names);
    Assert.DoesNotContain("sqlite_schema", names);
    Assert.All(s.Objects, o => Assert.False(o.IsView));
  }

  [Fact]
  public async Task Describe_ReportsSchemaVersion()
  {
    Result<SelfDatabaseSchema> schema = await _access.DescribeAsync(false, ct: TestContext.Current.CancellationToken);

    Assert.True(schema.IsSuccess);
    using AppDbContext context = _database.CreateDbContext();
    Assert.Equal(context.Database.GetMigrations().Last(), schema.Value.SchemaVersion, StringComparer.Ordinal);
  }

  [Fact]
  public async Task Describe_ColumnsCarryTypePkNotNullAndIndexes()
  {
    Result<SelfDatabaseSchema> schema = await _access.DescribeAsync(false, ct: TestContext.Current.CancellationToken);

    Assert.True(schema.IsSuccess);
    SchemaObject stateKeys = Assert.Single(schema.Value.Objects, o => o.Name == "state_keys");
    Assert.Null(stateKeys.RowCount);
    SchemaColumn workspace = Assert.Single(stateKeys.Columns, c => c.Name == "workspace_id");
    Assert.Equal("TEXT", workspace.Type);
    Assert.True(workspace.NotNull);
    Assert.True(workspace.IsPrimaryKey);
    SchemaColumn value = Assert.Single(stateKeys.Columns, c => c.Name == "value");
    Assert.False(value.IsPrimaryKey);

    SchemaObject transitions = Assert.Single(schema.Value.Objects, o => o.Name == "transitions");
    SchemaIndex status = Assert.Single(transitions.Indexes, i => i.Name == "ix_transitions_ws_status");
    Assert.False(status.IsUnique);
    Assert.Equal(["workspace_id", "status"], status.Columns);

    // The composite PRIMARY KEY of agent_messages backs a unique autoindex.
    SchemaObject messages = Assert.Single(schema.Value.Objects, o => o.Name == "agent_messages");
    SchemaIndex autoindex = Assert.Single(messages.Indexes, i => i.Name.StartsWith("sqlite_autoindex", StringComparison.Ordinal));
    Assert.True(autoindex.IsUnique);
    Assert.Equal(["agent_id", "seq"], autoindex.Columns);
  }

  [Fact]
  public async Task Describe_IncludeCounts_TakesRowCounts()
  {
    await InsertPreferencesAsync(3);

    Result<SelfDatabaseSchema> schema = await _access.DescribeAsync(true, ct: TestContext.Current.CancellationToken);

    Assert.True(schema.IsSuccess);
    SchemaObject preferences = Assert.Single(schema.Value.Objects, o => o.Name == "app_preferences");
    Assert.Equal(3, preferences.RowCount);
  }

  [Fact]
  public async Task Describe_DefaultOmitsCounts()
  {
    await InsertPreferencesAsync(3);

    Result<SelfDatabaseSchema> schema = await _access.DescribeAsync(false, ct: TestContext.Current.CancellationToken);

    Assert.True(schema.IsSuccess);
    SchemaObject preferences = Assert.Single(schema.Value.Objects, o => o.Name == "app_preferences");
    Assert.Null(preferences.RowCount);
  }

  // ---- Query (db_query) ----

  [Fact]
  public async Task Query_ReturnsColumnsAndRows()
  {
    Result<SelfQueryResult> result = await _access.QueryAsync(
        "SELECT name FROM sqlite_master WHERE type = 'table' AND name = 'agents' ORDER BY name", 10, ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal(["name"], result.Value.Columns);
    _ = Assert.Single(result.Value.Rows);
    Assert.Equal("agents", result.Value.Rows[0][0].Text);
    Assert.False(result.Value.Truncated);
  }

  [Fact]
  public async Task Query_TruncatesAtMaxRows_AndReportsIt()
  {
    await InsertPreferencesAsync(5);

    Result<SelfQueryResult> capped = await _access.QueryAsync(
        "SELECT key FROM app_preferences ORDER BY key", 3, ct: TestContext.Current.CancellationToken);
    Result<SelfQueryResult> exact = await _access.QueryAsync(
        "SELECT key FROM app_preferences ORDER BY key", 5, ct: TestContext.Current.CancellationToken);

    Assert.True(capped.IsSuccess);
    Assert.Equal(3, capped.Value.Rows.Count);
    Assert.True(capped.Value.Truncated);
    Assert.True(exact.IsSuccess);
    Assert.Equal(5, exact.Value.Rows.Count);
    Assert.False(exact.Value.Truncated);
  }

  [Fact]
  public async Task Query_WritesFail_OnTheReadOnlyConnection()
  {
    Result<SelfQueryResult> result = await _access.QueryAsync("CREATE TABLE hack (id INTEGER)", 10, ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal("QueryFailed", result.Error.Code);
    Assert.Contains("readonly", result.Error.Message, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public async Task Query_WritableCteForm_Fails_OnTheReadOnlyConnection()
  {
    Result<SelfQueryResult> result = await _access.QueryAsync(
        "WITH d AS (SELECT 'k' AS key) INSERT INTO app_preferences (key, value, updated_at) " +
        "SELECT key, 'v', 't' FROM d", 10, ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal("QueryFailed", result.Error.Code);
    Assert.Contains("readonly", result.Error.Message, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public async Task Query_CarriesNullsBlobsAndText_ThroughTypedCells()
  {
    Result<SelfQueryResult> result = await _access.QueryAsync(
        "SELECT NULL AS n, randomblob(4) AS b, 'a|b' AS pipe, char(10) AS nl, 42 AS num", 10, ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    IReadOnlyList<SelfQueryCell> row = result.Value.Rows[0];
    Assert.Equal(SelfQueryCell.Null, row[0]);
    Assert.Null(row[1].Text);
    Assert.Equal(4, row[1].BlobByteCount);
    Assert.Equal("a|b", row[2].Text);
    Assert.Equal("\n", row[3].Text);
    Assert.Equal("42", row[4].Text);
  }

  [Fact]
  public async Task Query_UnknownTable_FailsWithQueryFailed()
  {
    Result<SelfQueryResult> result = await _access.QueryAsync("SELECT * FROM nope", 10, ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal("QueryFailed", result.Error.Code);
    Assert.Contains("no such table", result.Error.Message, StringComparison.Ordinal);
  }

  // ---- ReadTablePage (the Database view) ----

  [Fact]
  public async Task ReadTablePage_ReturnsTheObjectsColumnsAndRows()
  {
    await InsertPreferencesAsync(3);

    Result<SelfQueryResult> page = await _access.ReadTablePageAsync(
        "app_preferences", 10, 0, TestContext.Current.CancellationToken);

    Assert.True(page.IsSuccess);
    Assert.Equal(["key", "value", "updated_at"], page.Value.Columns);
    Assert.Equal(3, page.Value.Rows.Count);
    Assert.False(page.Value.Truncated);
  }

  [Fact]
  public async Task ReadTablePage_HonoursLimitAndOffset_AndReportsMoreRows()
  {
    await InsertPreferencesAsync(5);

    Result<SelfQueryResult> page = await _access.ReadTablePageAsync(
        "app_preferences", 2, 2, TestContext.Current.CancellationToken);

    Assert.True(page.IsSuccess);
    Assert.Equal(2, page.Value.Rows.Count);
    Assert.Equal("key_2", page.Value.Rows[0][0].Text);
    Assert.Equal("key_3", page.Value.Rows[1][0].Text);
    Assert.True(page.Value.Truncated);
  }

  [Fact]
  public async Task ReadTablePage_QuotesNamesThatNeedQuoting()
  {
    await ExecuteAsync("CREATE TABLE \"odd\"\"name\" (id INTEGER, \"select\" TEXT);");
    await ExecuteAsync("INSERT INTO \"odd\"\"name\" (id, \"select\") VALUES (7, 'x');");

    Result<SelfQueryResult> page = await _access.ReadTablePageAsync(
        "odd\"name", 10, 0, TestContext.Current.CancellationToken);

    Assert.True(page.IsSuccess);
    Assert.Equal(["id", "select"], page.Value.Columns);
    IReadOnlyList<SelfQueryCell> row = Assert.Single(page.Value.Rows);
    Assert.Equal("7", row[0].Text);
    Assert.Equal("x", row[1].Text);
  }

  [Fact]
  public async Task ReadTablePage_UnknownTable_FailsWithQueryFailed()
  {
    Result<SelfQueryResult> page = await _access.ReadTablePageAsync(
        "nope", 10, 0, TestContext.Current.CancellationToken);

    Assert.False(page.IsSuccess);
    Assert.Equal("QueryFailed", page.Error.Code);
    Assert.Contains("no such table", page.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ReadTablePage_RefusesAnEmptyNameAndBadBounds()
  {
    CancellationToken ct = TestContext.Current.CancellationToken;

    Result<SelfQueryResult> noName = await _access.ReadTablePageAsync("  ", 10, 0, ct);
    Result<SelfQueryResult> noLimit = await _access.ReadTablePageAsync("app_preferences", 0, 0, ct);
    Result<SelfQueryResult> badOffset = await _access.ReadTablePageAsync("app_preferences", 10, -1, ct);

    Assert.False(noName.IsSuccess);
    Assert.Equal("InvalidParameterValue", noName.Error.Code);
    Assert.False(noLimit.IsSuccess);
    Assert.Equal("InvalidParameterValue", noLimit.Error.Code);
    Assert.False(badOffset.IsSuccess);
    Assert.Equal("InvalidParameterValue", badOffset.Error.Code);
  }

  // ---- helpers ----

  private async Task ExecuteAsync(string sql)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using SqliteConnection connection = _database.Open();
    await using SqliteCommand command = connection.CreateCommand();
#pragma warning restore CA2007
    // Named decision (CA2100): the fixture composes its own DDL from constants.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = await command.ExecuteNonQueryAsync().ConfigureAwait(false);
  }

  private async Task InsertPreferencesAsync(int count)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
    for (int i = 0; i < count; i++)
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using SqliteCommand command = connection.CreateCommand();
#pragma warning restore CA2007
      command.CommandText = "INSERT INTO app_preferences (key, value, updated_at) VALUES (@k, 'v', 't');";
      _ = command.Parameters.AddWithValue("@k", $"key_{i}");
      _ = await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }
  }
}
