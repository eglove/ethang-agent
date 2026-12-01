using eThangAgent.AgentDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.PlanDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Desktop.Tests;

/// <summary>The runner is the harness's own orchestrator: it launches one session per step of a
///     started plan, and it launches nothing else.
///     <para>EVERY ASSERTION HERE IS ABOUT THE RECORD, not about a session: the runner's whole
///     job is to read the plan and act on it, so what it did is what the plan says afterwards.
///     A session's own behaviour is the session's business.</para></summary>
public class PlanRunnerTests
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
          "plan #" + plan.Id + " is at v" + current.Version)));
      }

      Plan saved = plan with { Version = current.Version + 1 };
      _plans[saved.Id] = saved;
      return Task.FromResult(Result.Success(saved));
    }
  }

  /// <summary>One launch the runner asked for, as the fake recorded it.</summary>
  private sealed record Launch(string Brief, string Label, AgentId? Predecessor);

  private static async Task<(PlanRunner Runner, PlanService Service, List<Launch> Launches)> NewAsync(
      int steps = 2, bool failLaunch = false)
      => await NewAsync(steps, failLaunch, []).ConfigureAwait(true);

  private static async Task<(PlanRunner Runner, PlanService Service, List<Launch> Launches)> NewAsync(
      int steps, bool failLaunch, List<AgentId> retired)
  {
    FakeStore store = new();
    PlanService service = new(store);
    List<(string Title, string? Detail)> planSteps = [];
    for (int i = 1; i <= steps; i++)
    {
      planSteps.Add(("step " + i, "do " + i));
    }

    _ = await service.CreateAsync("t", "g", "author-session", planSteps, DateTimeOffset.UtcNow,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    List<Launch> launches = [];
    PlanRunner runner = new(service,
        (brief, label, predecessor) =>
        {
          launches.Add(new Launch(brief, label, predecessor));
          return Task.FromResult(failLaunch
              ? Result.Failure<AgentId>(new DomainError("SessionLaunchFailed", "no host"))
              : Result.Success(AgentId.NewId()));
        },
        sessionId =>
        {
          retired.Add(sessionId);
          return Task.CompletedTask;
        });
    return (runner, service, launches);
  }

  [Fact]
  public async Task Advance_EndsTheAuthorsChatBeforeItLaunchesTheFirstStep()
  {
    // The author's turn is still running when the start fact arrives - the model called plan.start
    // from inside it - so a launch that did not wait would put step 1 on a tree a live turn is
    // still writing. The ORDER is the assertion: retire, then launch.
    FakeStore store = new();
    PlanService service = new(store);
    AgentId author = AgentId.NewId();
    _ = await service.CreateAsync("t", "g", author.ToString(), [("one", null)],
        DateTimeOffset.UtcNow, TestContext.Current.CancellationToken).ConfigureAwait(true);
    List<string> order = [];
    PlanRunner runner = new(service,
        (_, _, _) =>
        {
          order.Add("launch");
          return Task.FromResult(Result.Success(AgentId.NewId()));
        },
        sessionId =>
        {
          order.Add("retire " + sessionId);
          return Task.CompletedTask;
        });
    Result<PlanCatalog> listed = await service.ListAsync(null, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(listed.IsSuccess, listed.Error?.Message);
    Plan draft = listed.Value.Plans[0];
    Result<Plan> started = await service.StartAsync(draft.Id, draft.Version, DateTimeOffset.UtcNow,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(started.IsSuccess, started.Error?.Message);

    _ = await runner.AdvanceAsync(started.Value.Id, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Equal(["retire " + author, "launch"], order);
  }

  [Fact]
  public async Task Advance_DoesNothingWhileThePlanHasNotStarted()
  {
    (PlanRunner runner, PlanService service, List<Launch> launches) = await NewAsync().ConfigureAwait(true);
    Result<PlanCatalog> listed = await service.ListAsync(null, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(listed.IsSuccess, listed.Error?.Message);
    int planId = listed.Value.Plans[0].Id;

    int? launched = await runner.AdvanceAsync(planId, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Null(launched);
    Assert.Empty(launches);
  }

  [Fact]
  public async Task Advance_LaunchesTheFirstPendingStepOnceThePlanStarted()
  {
    (PlanRunner runner, PlanService service, List<Launch> launches) = await NewAsync().ConfigureAwait(true);
    Plan plan = await StartAsync(service).ConfigureAwait(true);

    int? launched = await runner.AdvanceAsync(plan.Id, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Equal(1, launched);
    Launch single = Assert.Single(launches);
    Assert.Contains("Plan #" + plan.Id + ", step 1 of 2: step 1", single.Brief, StringComparison.Ordinal);
    Assert.Contains("do 1", single.Brief, StringComparison.Ordinal);
    Assert.Equal("#" + plan.Id + " step 1 - step 1", single.Label);
  }

  [Fact]
  public async Task Advance_ClaimsTheStepSoASecondAdvanceLaunchesNothing()
  {
    (PlanRunner runner, PlanService service, List<Launch> launches) = await NewAsync().ConfigureAwait(true);
    Plan plan = await StartAsync(service).ConfigureAwait(true);

    _ = await runner.AdvanceAsync(plan.Id, TestContext.Current.CancellationToken).ConfigureAwait(true);
    int? second = await runner.AdvanceAsync(plan.Id, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Null(second);
    _ = Assert.Single(launches);
    Result<Plan> stored = await service.GetAsync(plan.Id, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(stored.IsSuccess, stored.Error?.Message);
    // The claim becomes the session the launch actually started, so the NEXT launch has a
    // predecessor to retire - a step left carrying the placeholder would leave every session
    // open beside the agents it started.
    Assert.True(Guid.TryParseExact(stored.Value.Steps[0].SessionId, "D", out _),
        "the step should name the launched session, not the placeholder: "
        + stored.Value.Steps[0].SessionId);
  }

  [Fact]
  public async Task Advance_ReleasesTheClaimWhenTheLaunchIsRefused()
  {
    (PlanRunner runner, PlanService service, List<Launch> launches) = await NewAsync(failLaunch: true)
        .ConfigureAwait(true);
    Plan plan = await StartAsync(service).ConfigureAwait(true);

    int? launched = await runner.AdvanceAsync(plan.Id, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Null(launched);
    _ = Assert.Single(launches);
    Result<Plan> stored = await service.GetAsync(plan.Id, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(stored.IsSuccess, stored.Error?.Message);
    Assert.Null(stored.Value.Steps[0].SessionId);
  }

  [Fact]
  public async Task Advance_LaunchingTheSecondStepRetiresTheFirstStepsSession()
  {
    (PlanRunner runner, PlanService service, List<Launch> launches) = await NewAsync().ConfigureAwait(true);
    Plan plan = await StartAsync(service).ConfigureAwait(true);
    _ = await runner.AdvanceAsync(plan.Id, TestContext.Current.CancellationToken).ConfigureAwait(true);

    // Record the real session id the first launch produced, then settle the step, which is what
    // the harness reads to launch the next one.
    Result<Plan> claimed = await service.GetAsync(plan.Id, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(claimed.IsSuccess, claimed.Error?.Message);
    AgentId firstSession = AgentId.NewId();
    Result<Plan> corrected = await service.UpdateStepAsync(plan.Id, 1,
        step => step with { SessionId = firstSession.ToString(), Status = PlanStepStatus.Done },
        claimed.Value.Version, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(corrected.IsSuccess, corrected.Error?.Message);

    int? launched = await runner.AdvanceAsync(plan.Id, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Equal(2, launched);
    Assert.Equal(2, launches.Count);
    Assert.Equal(firstSession, launches[1].Predecessor);
  }

  [Fact]
  public async Task Advance_DoesNothingWhenEveryStepHasSettled()
  {
    (PlanRunner runner, PlanService service, List<Launch> launches) = await NewAsync(steps: 1)
        .ConfigureAwait(true);
    Plan plan = await StartAsync(service).ConfigureAwait(true);
    Result<Plan> done = await service.UpdateStepAsync(plan.Id, 1,
        step => step with { Status = PlanStepStatus.Skipped }, plan.Version, DateTimeOffset.UtcNow,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(done.IsSuccess, done.Error?.Message);

    int? launched = await runner.AdvanceAsync(plan.Id, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Null(launched);
    Assert.Empty(launches);
  }

  [Fact]
  public async Task Advance_DoesNothingForAPlanThatIsNoLongerActive()
  {
    (PlanRunner runner, PlanService service, List<Launch> launches) = await NewAsync().ConfigureAwait(true);
    Plan plan = await StartAsync(service).ConfigureAwait(true);
    Result<Plan> abandoned = await service.SetStatusAsync(plan.Id, PlanStatus.Abandoned,
        plan.Version, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(abandoned.IsSuccess, abandoned.Error?.Message);

    int? launched = await runner.AdvanceAsync(plan.Id, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Null(launched);
    Assert.Empty(launches);
  }

  private static async Task<Plan> StartAsync(PlanService service)
  {
    Result<PlanCatalog> listed = await service.ListAsync(null, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(listed.IsSuccess, listed.Error?.Message);
    Plan draft = listed.Value.Plans[0];
    Result<Plan> started = await service.StartAsync(draft.Id, draft.Version, DateTimeOffset.UtcNow,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(started.IsSuccess, started.Error?.Message);
    return started.Value;
  }
}
