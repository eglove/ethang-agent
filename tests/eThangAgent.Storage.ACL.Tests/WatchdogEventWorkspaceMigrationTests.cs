using eThangAgent.AgentDomain;
using eThangAgent.TestSupport;
using Microsoft.Data.Sqlite;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>The workspace stamp migration: a resource decision already stored names the
///     conversation it is about, and that conversation's agent record names its workspace.
///     The migration adds the column and fills it for those rows, so the history a
///     workspace already had stays visible in its own details; a row whose conversation is
///     unknown stays unstamped rather than being guessed at.</summary>
public sealed class WatchdogEventWorkspaceMigrationTests : IDisposable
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

  [Fact]
  public async Task Migration_StampsExistingResourceRows_FromTheirConversationsWorkspace()
  {
    const string Workspace = @"C:\ws-migrate";
    AppDatabase db = new(_dbPath);
    AgentId known = AgentId.NewId();
    _ = await new SqliteAgentStore(db).SaveAsync(
        AgentRecord.Root(known, DateTimeOffset.UtcNow, Workspace, "openrouter"),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    SqliteWatchdogEventStore store = new(db);
    Guid stamped = Guid.NewGuid();
    Guid orphan = Guid.NewGuid();
    _ = await store.AppendAsync(new WatchdogEvent(stamped, null, WatchdogEventKind.ResourceActed,
        "conversation " + known + " at 100 MB of its 200 MB share (Notice; harness budget 200 MB) -> Steer",
        0, 100, DateTimeOffset.UtcNow), TestContext.Current.CancellationToken).ConfigureAwait(true);
    _ = await store.AppendAsync(new WatchdogEvent(orphan, null, WatchdogEventKind.ResourceActed,
        "conversation " + Guid.NewGuid() + " at 100 MB of its 200 MB share (Notice; harness budget 200 MB) -> Steer",
        0, 100, DateTimeOffset.UtcNow.AddSeconds(1)), TestContext.Current.CancellationToken).ConfigureAwait(true);

    // Back to the pre-migration shape: no column, no index, no history row.
    using (SqliteConnection connection = Open())
    {
      using SqliteCommand command = connection.CreateCommand();
      // Named decision (CA2100): the SQL is a literal fixture, not user input.
#pragma warning disable CA2100
      command.CommandText = string.Join('\n',
          "DROP INDEX ix_watchdog_events_workspace_kind;",
          "ALTER TABLE watchdog_events DROP COLUMN workspace_id;",
          "DELETE FROM __EFMigrationsHistory WHERE MigrationId LIKE '%AddWatchdogEventWorkspace';");
#pragma warning restore CA2100
      _ = await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    _ = new AppDatabase(_dbPath); // constructor migrates

    using SqliteConnection after = Open();
    Assert.Equal(Workspace, Scalar(after,
        $"SELECT workspace_id FROM watchdog_events WHERE id = '{stamped}';"));
    Assert.Null(Scalar(after,
        $"SELECT workspace_id FROM watchdog_events WHERE id = '{orphan}';"));
  }

  private SqliteConnection Open()
  {
    SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = _dbPath }.ToString());
    connection.Open();
    return connection;
  }

  private static object? Scalar(SqliteConnection connection, string sql)
  {
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): the SQL is a literal fixture, not user input.
#pragma warning disable CA2100
    command.CommandText = sql;
#pragma warning restore CA2100
    object? value = command.ExecuteScalar();
    return value is DBNull ? null : value;
  }
}
