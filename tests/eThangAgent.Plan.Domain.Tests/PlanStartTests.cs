using eThangAgent.SharedKernel;
using Xunit;

namespace eThangAgent.PlanDomain.Tests;

/// <summary>A plan STARTS once, and a start is what hands it to the harness.
///     <para>THE START IS THE POINT OF NO RETURN: before it the plan is a design being written,
///     after it the harness launches one session per step. Everything here pins that boundary -
///     a second start, an empty plan, and a frozen plan are all refused, and the refusal names
///     the remedy rather than only the problem.</para></summary>
public class PlanStartTests
{
  private sealed class FakeStore : IPlanStore
  {
    private readonly Dictionary<int, Plan> _plans = [];
    private int _next = 1;

    public Task<Result<Plan>> CreateAsync(Plan draft, CancellationToken ct = default)
    {
      Plan saved = draft with { Id = _next++, Version = 1 };
      _plans[saved.Id] = saved;
      return Task.FromResult(Result.Success(saved));
    }

    public Task<Result<Plan>> GetAsync(int id, CancellationToken ct = default) =>
      Task.FromResult(_plans.TryGetValue(id, out Plan? p)
        ? Result.Success(p)
        : Result.Failure<Plan>(new DomainError("PlanNotFound", "no plan #" + id)));

    public Task<Result<PlanCatalog>> ListAsync(PlanStatus? status, CancellationToken ct = default) =>
      Task.FromResult(Result.Success(new PlanCatalog(
        [.. _plans.Values.Where(p => status is null || p.Status == status)], [])));

    public Task<Result<Plan>> SaveAsync(Plan plan, int expectedVersion, CancellationToken ct = default)
    {
      if (!_plans.TryGetValue(plan.Id, out Plan? current))
      {
        return Task.FromResult(Result.Failure<Plan>(new DomainError("PlanNotFound", "no plan #" + plan.Id)));
      }

      if (current.Version != expectedVersion)
      {
        return Task.FromResult(Result.Failure<Plan>(new DomainError("VersionConflict",
          "plan #" + plan.Id + " is at v" + current.Version + "; expectedVersion was " + expectedVersion)));
      }

      Plan saved = plan with { Version = current.Version + 1 };
      _plans[saved.Id] = saved;
      return Task.FromResult(Result.Success(saved));
    }
  }

  private static async Task<Plan> NewPlanAsync(PlanService service, int steps = 2)
  {
    List<(string Title, string? Detail)> planSteps = [];
    for (int i = 1; i <= steps; i++)
    {
      planSteps.Add(("step " + i, "do " + i));
    }

    Result<Plan> created = await service.CreateAsync("t", "g", "session-1", planSteps,
        DateTimeOffset.UtcNow, TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(created.IsSuccess, created.Error?.Message);
    return created.Value;
  }

  [Fact]
  public void ANewPlanHasNotStarted()
  {
    Plan plan = Plan.New("t", "g", "s", DateTimeOffset.UtcNow);
    Assert.False(plan.HasStarted);
    Assert.Null(plan.StartedAt);
  }

  [Fact]
  public void Start_RecordsTheMomentAndLeavesTheStatusActive()
  {
    DateTimeOffset now = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
    Plan started = Plan.New("t", "g", "s", now).AddStep("a", null).Start(now);
    Assert.True(started.HasStarted);
    Assert.Equal(now, started.StartedAt);
    Assert.Equal(PlanStatus.Active, started.Status);
  }

  [Fact]
  public void Start_Twice_IsRefused()
  {
    Plan started = Plan.New("t", "g", "s", DateTimeOffset.UtcNow)
        .AddStep("a", null).Start(DateTimeOffset.UtcNow);
    PlanInputException ex = Assert.Throws<PlanInputException>(() => started.Start(DateTimeOffset.UtcNow));
    Assert.Contains("already started", ex.Message, StringComparison.Ordinal);
    Assert.Contains("starts once", ex.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Start_OnAFrozenPlan_IsRefused()
  {
    Plan abandoned = Plan.New("t", "g", "s", DateTimeOffset.UtcNow)
        .AddStep("a", null).SetStatus(PlanStatus.Abandoned, DateTimeOffset.UtcNow);
    _ = Assert.Throws<PlanInputException>(() => abandoned.Start(DateTimeOffset.UtcNow));
  }

  [Fact]
  public async Task StartAsync_RefusesAPlanWithNoSteps()
  {
    FakeStore store = new();
    PlanService service = new(store);
    Plan empty = await NewPlanAsync(service, steps: 0).ConfigureAwait(true);
    Result<Plan> started = await service.StartAsync(empty.Id, empty.Version, DateTimeOffset.UtcNow,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.False(started.IsSuccess);
    Assert.Equal("InvalidTransition", started.Error.Code);
    Assert.Contains("no steps", started.Error.Message, StringComparison.Ordinal);
    Assert.Contains("add a step first", started.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public async Task StartAsync_RaisesTheStartedFactOnceAndSavesTheStart()
  {
    FakeStore store = new();
    PlanService service = new(store);
    Plan plan = await NewPlanAsync(service).ConfigureAwait(true);
    List<int> started = [];
    service.Started += e => started.Add(e.PlanId);

    Result<Plan> result = await service.StartAsync(plan.Id, plan.Version, DateTimeOffset.UtcNow,
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(result.IsSuccess, result.Error?.Message);
    Assert.True(result.Value.HasStarted);
    Assert.Equal([plan.Id], started);

    Result<Plan> reloaded = await service.GetAsync(plan.Id, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(reloaded.IsSuccess, reloaded.Error?.Message);
    Assert.True(reloaded.Value.HasStarted);
  }

  [Fact]
  public async Task StartAsync_ASecondTime_IsRefusedAndRaisesNothing()
  {
    FakeStore store = new();
    PlanService service = new(store);
    Plan plan = await NewPlanAsync(service).ConfigureAwait(true);
    Result<Plan> first = await service.StartAsync(plan.Id, plan.Version, DateTimeOffset.UtcNow,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(first.IsSuccess, first.Error?.Message);

    List<int> started = [];
    service.Started += e => started.Add(e.PlanId);
    Result<Plan> second = await service.StartAsync(plan.Id, first.Value.Version, DateTimeOffset.UtcNow,
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.False(second.IsSuccess);
    Assert.Equal("InvalidTransition", second.Error.Code);
    Assert.Empty(started);
  }

  [Fact]
  public async Task ClaimStep_RecordsTheSessionAndRefusesASecondOne()
  {
    FakeStore store = new();
    PlanService service = new(store);
    Plan plan = await NewPlanAsync(service).ConfigureAwait(true);

    Result<Plan> claimed = await service.ClaimStepAsync(plan.Id, 1, "session-a", plan.Version,
        DateTimeOffset.UtcNow, TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(claimed.IsSuccess, claimed.Error?.Message);
    Assert.Equal("session-a", claimed.Value.Steps[0].SessionId);
    Assert.Null(claimed.Value.Steps[1].SessionId);

    Result<Plan> again = await service.ClaimStepAsync(plan.Id, 1, "session-b", claimed.Value.Version,
        DateTimeOffset.UtcNow, TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.False(again.IsSuccess);
    Assert.Contains("one session", again.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void ClaimStep_RefusesAnUnknownPosition()
  {
    Plan plan = Plan.New("t", "g", "s", DateTimeOffset.UtcNow).AddStep("a", null);
    _ = Assert.Throws<PlanInputException>(
        () => plan.ClaimStep(9, "session-a", DateTimeOffset.UtcNow));
  }
}
