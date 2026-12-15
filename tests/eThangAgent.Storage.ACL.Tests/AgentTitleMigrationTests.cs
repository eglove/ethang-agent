using eThangAgent.AgentDomain;
using eThangAgent.ConversationDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using Microsoft.Data.Sqlite;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>The session title against the real SQLite store: written once from the session's
///     opening prompt and never overwritten, and filled for the sessions that already existed
///     when the column arrived — from each session's first user message, cut to the same
///     sixty-character budget a new title gets.</summary>
public sealed class AgentTitleMigrationTests : IDisposable
{
  private static readonly DateTimeOffset Now = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

  private readonly string _dbPath = TemplateDatabase.Copy();
  private readonly SqliteAgentStore _store;

  public AgentTitleMigrationTests()
      => _store = new SqliteAgentStore(new AppDatabase(_dbPath));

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

  [Fact]
  public async Task SetTitleIfAbsent_NamesAnUntitledSession_AndNeverRenamesIt()
  {
    AgentId rootId = AgentId.NewId();
    _ = await _store.SaveAsync(AgentRecord.Root(rootId, Now, @"C:\workspaces\demo", "openrouter"),
        ct: TestContext.Current.CancellationToken).ConfigureAwait(true);

    Result<string> first = await _store.SetTitleIfAbsentAsync(rootId, "Fix the flaky resume test",
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Result<string> second = await _store.SetTitleIfAbsentAsync(rootId, "a later prompt",
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(first.IsSuccess);
    Assert.True(second.IsSuccess);
    AgentRecord record = (await _store.GetAsync(rootId,
        TestContext.Current.CancellationToken).ConfigureAwait(true)).Value!;
    Assert.Equal("Fix the flaky resume test", record.Title);
  }

  [Fact]
  public async Task Migration_Names_ExistingSessions_FromTheirFirstUserMessage()
  {
    AgentId named = AgentId.NewId();
    AgentId longPrompt = AgentId.NewId();
    AgentId neverPrompted = AgentId.NewId();
    foreach (AgentId id in new[] { named, longPrompt, neverPrompted })
    {
      _ = await _store.SaveAsync(AgentRecord.Root(id, Now, @"C:\workspaces\demo", "openrouter"),
          ct: TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    _ = await _store.AppendMessageAsync(named,
        new Message(Role.User, "Fix the flaky resume test\nand then some", Now),
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    _ = await _store.AppendMessageAsync(named,
        new Message(Role.User, "a later prompt", Now),
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    _ = await _store.AppendMessageAsync(longPrompt,
        new Message(Role.User, new string('x', SessionTitle.MaxLength + 20), Now),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    // Rewind to the schema the column arrived on: the column gone and the migration unrecorded.
    Execute("ALTER TABLE agents DROP COLUMN title;"
        + " DELETE FROM __EFMigrationsHistory WHERE MigrationId LIKE '%_AddAgentTitle';");

    _ = new AppDatabase(_dbPath);

    Assert.Equal("Fix the flaky resume test", TitleOf(named));
    Assert.Equal(new string('x', SessionTitle.MaxLength) + "…", TitleOf(longPrompt));
    Assert.Null(TitleOf(neverPrompted));
  }

  private string? TitleOf(AgentId id)
  {
    using SqliteConnection connection = new($"Data Source={_dbPath}");
    connection.Open();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "SELECT title FROM agents WHERE id = @id;";
    _ = command.Parameters.AddWithValue("@id", id.ToString());
    return command.ExecuteScalar() as string;
  }

  private void Execute(string sql)
  {
    using SqliteConnection connection = new($"Data Source={_dbPath}");
    connection.Open();
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): every caller passes a literal from this test file.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }
}
