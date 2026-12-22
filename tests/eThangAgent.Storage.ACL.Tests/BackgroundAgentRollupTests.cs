using eThangAgent.AgentDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using Microsoft.Data.Sqlite;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>A background agent's spend rolls into the statusline of the session that started
///     it: the read model sums the session's own rows and the rows of every session linked to
///     it through <c>background_agents</c>, walked transitively so a background agent's own
///     background agents reach the visible cell too.
///     <para>Anti-tautology: the link is written through the PRODUCTION store
///     (<see cref="SqliteBackgroundAgentLinks"/>) and the rows through the PRODUCTION agent
///     store, and the summary is read through the PRODUCTION read model, so a column or query
///     that drifted fails here rather than in a live statusline.</para></summary>
public sealed class BackgroundAgentRollupTests : IDisposable
{
  private readonly string _dbPath = TemplateDatabase.Copy();
  private readonly AppDatabase _database;
  private readonly SqliteAgentStore _store;
  private readonly SqliteUsageQueries _queries;
  private readonly SqliteBackgroundAgentLinks _links;

  public BackgroundAgentRollupTests()
  {
    _database = new AppDatabase(_dbPath);
    _store = new SqliteAgentStore(_database);
    _queries = new SqliteUsageQueries(_database);
    _links = new SqliteBackgroundAgentLinks(_database);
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

  private async Task RecordAsync(AgentId id, int inputTokens, CancellationToken ct)
  {
    Result<string> appended = await _store.AppendEventAsync(
        new AgentUsageRecorded(id, DateTimeOffset.UtcNow, Guid.NewGuid(), 0, inputTokens, 10,
            null, null, UsageCallClass.MainLoop, "ws-1", "openrouter", 0.000001m, null,
            0.000002m, "test/model"), ct).ConfigureAwait(false);
    Assert.True(appended.IsSuccess);
  }

  private async Task<UsageSummary> SummarizeAsync(AgentId session, CancellationToken ct)
  {
    Result<UsageSummary> summary = await _queries.SessionSummaryAsync(session.ToString(), ct)
        .ConfigureAwait(false);
    Assert.True(summary.IsSuccess);
    return summary.Value;
  }

  [Fact]
  public async Task SessionSummary_IncludesTheSpendOfItsBackgroundAgents()
  {
    CancellationToken ct = TestContext.Current.CancellationToken;
    AgentId session = AgentId.NewId();
    AgentId background = AgentId.NewId();
    await RecordAsync(session, 1000, ct).ConfigureAwait(true);
    await RecordAsync(background, 500, ct).ConfigureAwait(true);

    Result<bool> linked = await _links.RecordAsync(session.ToString(), background.ToString(), ct)
        .ConfigureAwait(true);
    Assert.True(linked.IsSuccess, linked.Error?.Message);

    UsageSummary summary = await SummarizeAsync(session, ct).ConfigureAwait(true);

    Assert.Equal(2, summary.Totals.Calls);
    Assert.Equal(1500, summary.Totals.InputTokens);
  }

  [Fact]
  public async Task SessionSummary_WalksBackgroundAgentsTransitively()
  {
    CancellationToken ct = TestContext.Current.CancellationToken;
    AgentId session = AgentId.NewId();
    AgentId child = AgentId.NewId();
    AgentId grandchild = AgentId.NewId();
    await RecordAsync(session, 1000, ct).ConfigureAwait(true);
    await RecordAsync(child, 200, ct).ConfigureAwait(true);
    await RecordAsync(grandchild, 30, ct).ConfigureAwait(true);
    _ = await _links.RecordAsync(session.ToString(), child.ToString(), ct).ConfigureAwait(true);
    _ = await _links.RecordAsync(child.ToString(), grandchild.ToString(), ct).ConfigureAwait(true);

    UsageSummary summary = await SummarizeAsync(session, ct).ConfigureAwait(true);

    Assert.Equal(3, summary.Totals.Calls);
    Assert.Equal(1230, summary.Totals.InputTokens);
    // The middle agent's own statusline counts what it started, and nothing above it.
    UsageSummary childSummary = await SummarizeAsync(child, ct).ConfigureAwait(true);
    Assert.Equal(230, childSummary.Totals.InputTokens);
  }

  [Fact]
  public async Task SessionSummary_WithoutALink_DoesNotCountAnotherSessionsRows()
  {
    CancellationToken ct = TestContext.Current.CancellationToken;
    AgentId session = AgentId.NewId();
    AgentId stranger = AgentId.NewId();
    await RecordAsync(session, 1000, ct).ConfigureAwait(true);
    await RecordAsync(stranger, 500, ct).ConfigureAwait(true);

    UsageSummary summary = await SummarizeAsync(session, ct).ConfigureAwait(true);

    Assert.Equal(1, summary.Totals.Calls);
    Assert.Equal(1000, summary.Totals.InputTokens);
  }

  /// <summary>ONE LINK PER BACKGROUND AGENT: recording the same agent again replaces the
  ///     parent rather than adding a second link, so no statusline counts the same spend
  ///     twice.</summary>
  [Fact]
  public async Task RecordAsync_AgainForTheSameAgent_ReplacesTheParent()
  {
    CancellationToken ct = TestContext.Current.CancellationToken;
    AgentId first = AgentId.NewId();
    AgentId second = AgentId.NewId();
    AgentId background = AgentId.NewId();
    await RecordAsync(first, 1000, ct).ConfigureAwait(true);
    await RecordAsync(second, 1000, ct).ConfigureAwait(true);
    await RecordAsync(background, 500, ct).ConfigureAwait(true);
    _ = await _links.RecordAsync(first.ToString(), background.ToString(), ct).ConfigureAwait(true);
    _ = await _links.RecordAsync(second.ToString(), background.ToString(), ct).ConfigureAwait(true);

    UsageSummary firstSummary = await SummarizeAsync(first, ct).ConfigureAwait(true);
    UsageSummary secondSummary = await SummarizeAsync(second, ct).ConfigureAwait(true);

    Assert.Equal(1000, firstSummary.Totals.InputTokens);
    Assert.Equal(1500, secondSummary.Totals.InputTokens);
  }

  [Fact]
  public async Task RecordAsync_WithoutBothSessions_IsRefused()
  {
    Result<bool> refused = await _links.RecordAsync("", AgentId.NewId().ToString(),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.False(refused.IsSuccess);
    Assert.Equal("InvalidBackgroundAgentLink", refused.Error.Code);
  }

  /// <summary>The table exists in a database this build migrated, which is what makes the
  ///     rollup survive a reopen.</summary>
  [Fact]
  public void MigratedDatabase_HasTheBackgroundAgentsTable()
  {
    using SqliteConnection connection = _database.OpenReadOnly();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('background_agents');";
    Assert.Equal(3L, command.ExecuteScalar());
  }
}
