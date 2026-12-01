using eThangAgent.PlanDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>The two columns a plan needs to run by handoff survive a round trip: the moment it
///     started, and the session the harness launched for each step.
///     <para>BOTH ARE NULLABLE AND BOTH NULL MEAN 'NOT YET'. A plan written before this
///     existed reads back unstarted with unowned steps, which is the truth about it - nothing is
///     backfilled, because inventing a start time or an owner for work nobody ran would be a
///     record of something that did not happen.</para></summary>
public sealed class SqlitePlanStoreStartTests : IDisposable
{
  private readonly string _dbPath = TemplateDatabase.Copy();
  private readonly SqlitePlanStore _store;

  public SqlitePlanStoreStartTests()
      => _store = new SqlitePlanStore(new AppDatabase(_dbPath), "C:\\ws\\alpha");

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
  public async Task Create_LeavesThePlanUnstartedAndItsStepsUnowned()
  {
    Result<Plan> created = await _store.CreateAsync(
        Plan.New("T", "G", "sess-a", DateTimeOffset.UtcNow).AddStep("one", null),
        TestContext.Current.CancellationToken);
    Assert.True(created.IsSuccess, created.Error?.Message);

    Result<Plan> back = await _store.GetAsync(created.Value.Id, TestContext.Current.CancellationToken);
    Assert.True(back.IsSuccess, back.Error?.Message);
    Assert.False(back.Value.HasStarted);
    Assert.Null(back.Value.StartedAt);
    Assert.Null(back.Value.Steps[0].SessionId);
  }

  [Fact]
  public async Task Save_RoundTripsTheStartAndTheStepOwner()
  {
    Result<Plan> created = await _store.CreateAsync(
        Plan.New("T", "G", "sess-a", DateTimeOffset.UtcNow).AddStep("one", null).AddStep("two", null),
        TestContext.Current.CancellationToken);
    Assert.True(created.IsSuccess, created.Error?.Message);
    Plan plan = created.Value;

    DateTimeOffset startedAt = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
    Plan started = plan.Start(startedAt).ClaimStep(1, "session-a", startedAt);
    Result<Plan> saved = await _store.SaveAsync(started, plan.Version,
        TestContext.Current.CancellationToken);
    Assert.True(saved.IsSuccess, saved.Error?.Message);

    Result<Plan> back = await _store.GetAsync(plan.Id, TestContext.Current.CancellationToken);
    Assert.True(back.IsSuccess, back.Error?.Message);
    Assert.True(back.Value.HasStarted);
    Assert.Equal(startedAt, back.Value.StartedAt);
    Assert.Equal("session-a", back.Value.Steps[0].SessionId);
    Assert.Null(back.Value.Steps[1].SessionId);
  }

  [Fact]
  public async Task List_ReportsTheStartSoAReaderCanTellAStartedPlanFromADraft()
  {
    Result<Plan> created = await _store.CreateAsync(
        Plan.New("T", "G", "sess-a", DateTimeOffset.UtcNow).AddStep("one", null),
        TestContext.Current.CancellationToken);
    Assert.True(created.IsSuccess, created.Error?.Message);
    Plan plan = created.Value;
    _ = await _store.SaveAsync(plan.Start(DateTimeOffset.UtcNow), plan.Version,
        TestContext.Current.CancellationToken);

    Result<PlanCatalog> listed = await _store.ListAsync(null, TestContext.Current.CancellationToken);
    Assert.True(listed.IsSuccess, listed.Error?.Message);
    Plan row = Assert.Single(listed.Value.Plans);
    Assert.True(row.HasStarted);
  }
}
