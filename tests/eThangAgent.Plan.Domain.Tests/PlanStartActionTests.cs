using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;
using Xunit;

namespace eThangAgent.PlanDomain.Tests;

/// <summary>The plan.start action: the one way a plan begins executing.
///     <para>THE RECEIPT NAMES THE STEP THE HARNESS WILL LAUNCH NEXT, because that is what a
///     caller needs to know. A start that only replied 'started' would leave the model reading
///     the plan again to learn whether anything is going to happen.</para></summary>
public class PlanStartActionTests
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

  private static PlanCapabilityProvider New(out FakeStore store)
  {
    store = new FakeStore();
    return new PlanCapabilityProvider(new PlanService(store), () => "root-session-1");
  }

  private static async Task<int> SeededPlanAsync(PlanCapabilityProvider provider, int steps = 2)
  {
    System.Text.StringBuilder json = new();
    _ = json.Append("{ \"title\": \"Ship\", \"goal\": \"G\", \"steps\": [");
    for (int i = 1; i <= steps; i++)
    {
      _ = json.Append(i == 1 ? string.Empty : ", ").Append("{ \"title\": \"step ").Append(i).Append("\" }");
    }

    _ = json.Append("] }");
    CapabilityInvocationResult created = await provider.InvokeAsync("create", json.ToString(),
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.False(created.IsError, created.Content);
    return int.Parse(created.Content.Split('#')[1], System.Globalization.CultureInfo.InvariantCulture);
  }

  [Fact]
  public async Task Start_NamesTheStepTheHarnessWillLaunchNext()
  {
    PlanCapabilityProvider provider = New(out _);
    int id = await SeededPlanAsync(provider).ConfigureAwait(true);

    CapabilityInvocationResult started = await provider.InvokeAsync("start",
        "{ \"id\": " + id + " }", TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.False(started.IsError, started.Content);
    Assert.Equal("[plan] started #" + id + "; the harness launches step 1 next", started.Content);
  }

  [Fact]
  public async Task Start_IsRecordedAndShowSaysSo()
  {
    PlanCapabilityProvider provider = New(out _);
    int id = await SeededPlanAsync(provider).ConfigureAwait(true);
    _ = await provider.InvokeAsync("start", "{ \"id\": " + id + " }",
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    CapabilityInvocationResult shown = await provider.InvokeAsync("show",
        "{ \"id\": " + id + " }", TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.False(shown.IsError, shown.Content);
    Assert.DoesNotContain("not started", shown.Content, StringComparison.Ordinal);
    Assert.Contains("started ", shown.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Show_SaysNotStartedBeforeTheStart()
  {
    PlanCapabilityProvider provider = New(out _);
    int id = await SeededPlanAsync(provider).ConfigureAwait(true);

    CapabilityInvocationResult shown = await provider.InvokeAsync("show",
        "{ \"id\": " + id + " }", TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Contains("not started", shown.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Start_Twice_IsRefusedNamingTheReason()
  {
    PlanCapabilityProvider provider = New(out _);
    int id = await SeededPlanAsync(provider).ConfigureAwait(true);
    _ = await provider.InvokeAsync("start", "{ \"id\": " + id + " }",
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    CapabilityInvocationResult second = await provider.InvokeAsync("start",
        "{ \"id\": " + id + " }", TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(second.IsError);
    Assert.StartsWith("Error [InvalidTransition]:", second.Content, StringComparison.Ordinal);
    Assert.Contains("starts once", second.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Start_RefusesAPlanWithNoSteps()
  {
    PlanCapabilityProvider provider = New(out _);
    int id = await SeededPlanAsync(provider, steps: 0).ConfigureAwait(true);

    CapabilityInvocationResult started = await provider.InvokeAsync("start",
        "{ \"id\": " + id + " }", TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(started.IsError);
    Assert.Contains("no steps", started.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Start_RejectsAnUnknownParameter()
  {
    PlanCapabilityProvider provider = New(out _);
    int id = await SeededPlanAsync(provider).ConfigureAwait(true);

    CapabilityInvocationResult started = await provider.InvokeAsync("start",
        "{ \"id\": " + id + ", \"force\": true }",
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(started.IsError);
    Assert.Contains("Unknown parameter 'force'", started.Content, StringComparison.Ordinal);
  }
}
