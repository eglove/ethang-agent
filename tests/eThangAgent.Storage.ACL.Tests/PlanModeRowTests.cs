using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>The plan-mode flag against the real SQLite store: written on the session's root row
///     and read back, so a resumed session comes back read-only.</summary>
public sealed class PlanModeRowTests : IDisposable
{
  private static readonly DateTimeOffset Now = new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);

  private readonly string _dbPath = TemplateDatabase.Copy();
  private readonly SqliteAgentStore _store;

  public PlanModeRowTests() => _store = new SqliteAgentStore(new AppDatabase(_dbPath));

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
  public async Task SetPlanMode_RoundTripsOnTheRootRow()
  {
    AgentId rootId = AgentId.NewId();
    _ = await _store.SaveAsync(AgentRecord.Root(rootId, Now, @"C:\workspaces\demo", "openrouter"),
        ct: TestContext.Current.CancellationToken).ConfigureAwait(true);

    Result<string> entered = await _store.SetPlanModeAsync(rootId, true,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    AgentRecord on = (await _store.GetAsync(rootId,
        TestContext.Current.CancellationToken).ConfigureAwait(true)).Value!;
    Result<string> exited = await _store.SetPlanModeAsync(rootId, false,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    AgentRecord off = (await _store.GetAsync(rootId,
        TestContext.Current.CancellationToken).ConfigureAwait(true)).Value!;

    Assert.True(entered.IsSuccess);
    Assert.True(on.PlanMode);
    Assert.True(exited.IsSuccess);
    Assert.False(off.PlanMode);
  }

  [Fact]
  public async Task StoredRoot_DefaultsToNotInPlanMode()
  {
    AgentId rootId = AgentId.NewId();
    _ = await _store.SaveAsync(AgentRecord.Root(rootId, Now, @"C:\workspaces\demo", "openrouter"),
        ct: TestContext.Current.CancellationToken).ConfigureAwait(true);

    AgentRecord record = (await _store.GetAsync(rootId,
        TestContext.Current.CancellationToken).ConfigureAwait(true)).Value!;

    Assert.False(record.PlanMode);
  }

  [Fact]
  public async Task SetPlanMode_UnknownAgent_Fails()
  {
    Result<string> result = await _store.SetPlanModeAsync(AgentId.NewId(), true,
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.False(result.IsSuccess);
  }
}
