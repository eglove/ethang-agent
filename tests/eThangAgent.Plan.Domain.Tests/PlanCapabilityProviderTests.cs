using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;
using Xunit;

namespace eThangAgent.PlanDomain.Tests;

public class PlanCapabilityProviderTests
{
  // Full copy of PlanServiceTests' private FakeStore: the store fake is small and
  // duplication beats cross-test coupling.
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
        : Result.Failure<Plan>(new DomainError("PlanNotFound", $"no plan #{id}")));
    public Task<Result<PlanCatalog>> ListAsync(PlanStatus? status, CancellationToken ct = default) =>
      Task.FromResult(Result.Success(new PlanCatalog(
        [.. _plans.Values.Where(p => status is null || p.Status == status)], [])));
    public Task<Result<Plan>> SaveAsync(Plan plan, int expectedVersion, CancellationToken ct = default)
    {
      if (!_plans.TryGetValue(plan.Id, out Plan? current))
      {
        return Task.FromResult(Result.Failure<Plan>(new DomainError("PlanNotFound", $"no plan #{plan.Id}")));
      }

      if (current.Version != expectedVersion)
      {
        return Task.FromResult(Result.Failure<Plan>(new DomainError("VersionConflict",
          $"plan #{plan.Id} is at v{current.Version}; expectedVersion was {expectedVersion}")));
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

  private static async Task<PlanCapabilityProvider> SeededAsync()
  {
    PlanCapabilityProvider provider = New(out _);
    CapabilityInvocationResult created = await provider.InvokeAsync("create",
      /*lang=json,strict*/"{ \"title\": \"Ship\", \"goal\": \"G\", \"steps\": [ { \"title\": \"one\" }, { \"title\": \"two\", \"detail\": \"d\" } ] }",
      TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.False(created.IsError);
    return provider;
  }

  /// <summary>Marks every step of a plan Done, so a completion attempt satisfies the
  ///     invariant issue #271 added (a plan cannot be completed with unfinished steps).</summary>
  private static async Task FinishAllStepsAsync(PlanCapabilityProvider provider, int planId, int stepCount)
  {
    for (int position = 1; position <= stepCount; position++)
    {
      CapabilityInvocationResult r = await provider.InvokeAsync("update-step",
        $"{{ \"id\": {planId}, \"position\": {position}, \"status\": \"Done\" }}",
        TestContext.Current.CancellationToken).ConfigureAwait(true);
      Assert.False(r.IsError, r.Content);
    }
  }

  // ---- create -------------------------------------------------------------

  [Fact]
  public async Task Create_WithSteps_OutputsCreatedLine_AndStampsSession()
  {
    PlanCapabilityProvider provider = New(out _);
    string args =
      /*lang=json,strict*/"{ \"title\": \"Ship\", \"goal\": \"G\", \"steps\": [ { \"title\": \"one\" }, { \"title\": \"two\", \"detail\": \"d\" } ] }";
    CapabilityInvocationResult r = await provider.InvokeAsync("create", args, TestContext.Current.CancellationToken);
    Assert.False(r.IsError);
    Assert.StartsWith("[plan] created #", r.Content, StringComparison.Ordinal);
    CapabilityInvocationResult shown = await provider.InvokeAsync("show", /*lang=json,strict*/"{ \"id\": 1 }", TestContext.Current.CancellationToken);
    string get1 = shown.Content;
    Assert.Contains("session root-session-1", get1, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Create_BlankTitle_FailsInvalidActionInput()
  {
    PlanCapabilityProvider provider = New(out _);
    CapabilityInvocationResult r = await provider.InvokeAsync("create",
      /*lang=json,strict*/"{ \"title\": \"   \", \"goal\": \"G\" }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", r.Content, StringComparison.Ordinal);
    CapabilityInvocationResult idx = await provider.InvokeAsync("index", "{ }", TestContext.Current.CancellationToken);
    Assert.Equal("[plan] 0 plan(s)", idx.Content);
  }

  [Fact]
  public async Task Create_BlankGoal_FailsInvalidActionInput()
  {
    PlanCapabilityProvider provider = New(out _);
    CapabilityInvocationResult r = await provider.InvokeAsync("create",
      /*lang=json,strict*/"{ \"title\": \"T\", \"goal\": \"\" }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Create_StepBlankTitle_FailsInvalidActionInput()
  {
    PlanCapabilityProvider provider = New(out _);
    CapabilityInvocationResult r = await provider.InvokeAsync("create",
      /*lang=json,strict*/"{ \"title\": \"T\", \"goal\": \"G\", \"steps\": [ { \"title\": \"ok\" }, { \"title\": \" \" } ] }",
      TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Create_UnknownStepMember_FailsInvalidActionInput()
  {
    // The step shape is title + detail (issue #310 retired todoId), and an unknown member
    // is refused rather than silently dropped: a caller that still sends the retired link
    // must be told, not quietly served a step without it.
    PlanCapabilityProvider provider = New(out _);
    CapabilityInvocationResult r = await provider.InvokeAsync("create",
      /*lang=json,strict*/"{ \"title\": \"T\", \"goal\": \"G\", \"steps\": [ { \"title\": \"s\", \"todoId\": 0 } ] }",
      TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", r.Content, StringComparison.Ordinal);
    Assert.Contains("todoId", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Create_StepsNotArray_FailsInvalidActionInput()
  {
    PlanCapabilityProvider provider = New(out _);
    CapabilityInvocationResult r = await provider.InvokeAsync("create",
      /*lang=json,strict*/"{ \"title\": \"T\", \"goal\": \"G\", \"steps\": \"nope\" }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Create_StepNotObject_FailsInvalidActionInput()
  {
    PlanCapabilityProvider provider = New(out _);
    CapabilityInvocationResult r = await provider.InvokeAsync("create",
      /*lang=json,strict*/"{ \"title\": \"T\", \"goal\": \"G\", \"steps\": [ \"nope\" ] }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Create_UnknownParameter_FailsInvalidActionInput()
  {
    PlanCapabilityProvider provider = New(out _);
    CapabilityInvocationResult r = await provider.InvokeAsync("create",
      /*lang=json,strict*/"{ \"title\": \"T\", \"goal\": \"G\", \"bogus\": 1 }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.Contains("bogus", r.Content, StringComparison.Ordinal);
    Assert.StartsWith("Error [InvalidActionInput]:", r.Content, StringComparison.Ordinal);
  }

  // ---- show ---------------------------------------------------------------

  [Fact]
  public async Task Show_RendersEnvelope_Session_Steps_AndDetail()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult shown = await provider.InvokeAsync("show", /*lang=json,strict*/"{ \"id\": 1 }", TestContext.Current.CancellationToken);
    Assert.False(shown.IsError);
    Assert.Contains("[plan #1 v1 | Active | session root-session-1] Ship", shown.Content, StringComparison.Ordinal);
    Assert.Contains("\nG\n", shown.Content, StringComparison.Ordinal);
    Assert.Contains("2 step(s):", shown.Content, StringComparison.Ordinal);
    Assert.Contains("  1. [ Pending ] one", shown.Content, StringComparison.Ordinal);
    // A STEP'S DETAIL SITS UNDER ITS OWN LINE, every line of it: it is where the instruction
    // lives, so a render that dropped it made show useless for the one thing it is opened for.
    Assert.Contains("  2. [ Pending ] two\n       d", shown.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Show_NoSteps_PrintsZeroStepHeader_AndNoStepLines()
  {
    PlanCapabilityProvider provider = New(out _);
    _ = await provider.InvokeAsync("create", /*lang=json,strict*/"{ \"title\": \"T\", \"goal\": \"G\" }", TestContext.Current.CancellationToken);
    CapabilityInvocationResult shown = await provider.InvokeAsync("show", /*lang=json,strict*/"{ \"id\": 1 }", TestContext.Current.CancellationToken);
    Assert.Contains("0 step(s):", shown.Content, StringComparison.Ordinal);
    Assert.DoesNotContain("1. [", shown.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Show_MultiLineGoal_PrintsEveryGoalLine()
  {
    PlanCapabilityProvider provider = New(out _);
    _ = await provider.InvokeAsync("create",
      /*lang=json,strict*/"{ \"title\": \"T\", \"goal\": \"line one\\nline two\" }", TestContext.Current.CancellationToken);
    CapabilityInvocationResult shown = await provider.InvokeAsync("show", /*lang=json,strict*/"{ \"id\": 1 }", TestContext.Current.CancellationToken);
    Assert.Contains("\nline one\nline two\n", shown.Content, StringComparison.Ordinal);
  }

  [Theory]
  [InlineData("{ }")]
  [InlineData(/*lang=json,strict*/"{ \"id\": \"x\" }")]
  [InlineData(/*lang=json,strict*/"{ \"id\": 0 }")]
  public async Task Show_BadId_FailsInvalidActionInput(string args)
  {
    PlanCapabilityProvider provider = New(out _);
    CapabilityInvocationResult r = await provider.InvokeAsync("show", args, TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Show_UnknownPlan_FailsPlanNotFound()
  {
    PlanCapabilityProvider provider = New(out _);
    CapabilityInvocationResult r = await provider.InvokeAsync("show", /*lang=json,strict*/"{ \"id\": 9 }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [PlanNotFound]:", r.Content, StringComparison.Ordinal);
  }

  // ---- index ----------------------------------------------------------------

  [Fact]
  public async Task Index_Empty_PrintsHeaderOnly()
  {
    PlanCapabilityProvider provider = New(out _);
    CapabilityInvocationResult r = await provider.InvokeAsync("index", "{ }", TestContext.Current.CancellationToken);
    Assert.False(r.IsError);
    Assert.Equal("[plan] 0 plan(s)", r.Content);
  }

  [Fact]
  public async Task Index_ListsEveryPlan_WithStepCounts_AndSessions()
  {
    PlanCapabilityProvider provider = New(out _);
    _ = await provider.InvokeAsync("create", /*lang=json,strict*/"{ \"title\": \"T1\", \"goal\": \"G\" }", TestContext.Current.CancellationToken);
    _ = await provider.InvokeAsync("create", /*lang=json,strict*/"{ \"title\": \"T2\", \"goal\": \"G\", \"steps\": [ { \"title\": \"s\" } ] }",
      TestContext.Current.CancellationToken);
    CapabilityInvocationResult r = await provider.InvokeAsync("index", "{ }", TestContext.Current.CancellationToken);
    Assert.StartsWith("[plan] 2 plan(s)", r.Content, StringComparison.Ordinal);
    Assert.Contains("#1 [ Active ] T1 (0 step(s), session root-session-1)", r.Content, StringComparison.Ordinal);
    Assert.Contains("#2 [ Active ] T2 (1 step(s), session root-session-1)", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Index_StatusFilter_ListsOnlyMatching()
  {
    PlanCapabilityProvider provider = New(out _);
    _ = await provider.InvokeAsync("create", /*lang=json,strict*/"{ \"title\": \"T1\", \"goal\": \"G\" }", TestContext.Current.CancellationToken);
    _ = await provider.InvokeAsync("create", /*lang=json,strict*/"{ \"title\": \"T2\", \"goal\": \"G\" }", TestContext.Current.CancellationToken);
    _ = await provider.InvokeAsync("set-status", /*lang=json,strict*/"{ \"id\": 1, \"status\": \"Completed\" }", TestContext.Current.CancellationToken);
    CapabilityInvocationResult done = await provider.InvokeAsync("index", /*lang=json,strict*/"{ \"status\": \"Completed\" }", TestContext.Current.CancellationToken);
    Assert.StartsWith("[plan] 1 plan(s)", done.Content, StringComparison.Ordinal);
    Assert.Contains("#1 [ Completed ] T1", done.Content, StringComparison.Ordinal);
    CapabilityInvocationResult active = await provider.InvokeAsync("index", /*lang=json,strict*/"{ \"status\": \"Active\" }", TestContext.Current.CancellationToken);
    Assert.Contains("#2 [ Active ] T2", active.Content, StringComparison.Ordinal);
    Assert.DoesNotContain("T1", active.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Index_InvalidStatusToken_FailsInvalidActionInput()
  {
    PlanCapabilityProvider provider = New(out _);
    CapabilityInvocationResult r = await provider.InvokeAsync("index", /*lang=json,strict*/"{ \"status\": \"done\" }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", r.Content, StringComparison.Ordinal);
    Assert.Contains("Active", r.Content, StringComparison.Ordinal);
  }

  // ---- add-step ------------------------------------------------------------------

  [Fact]
  public async Task AddStep_Appends_AndRendersPosition()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("add-step",
      /*lang=json,strict*/"{ \"id\": 1, \"title\": \"extra\" }", TestContext.Current.CancellationToken);
    Assert.False(r.IsError);
    Assert.Equal("[plan] added step 3 to #1", r.Content);
    CapabilityInvocationResult shown = await provider.InvokeAsync("show", /*lang=json,strict*/"{ \"id\": 1 }", TestContext.Current.CancellationToken);
    Assert.Contains("  3. [ Pending ] extra", shown.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task AddStep_MissingTitle_FailsInvalidActionInput()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("add-step",
      /*lang=json,strict*/"{ \"id\": 1 }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task AddStep_OnFrozenPlan_FailsInvalidTransition()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    await FinishAllStepsAsync(provider, 1, 2).ConfigureAwait(true);
    _ = await provider.InvokeAsync("set-status", /*lang=json,strict*/"{ \"id\": 1, \"status\": \"Completed\" }", TestContext.Current.CancellationToken);
    CapabilityInvocationResult r = await provider.InvokeAsync("add-step",
      /*lang=json,strict*/"{ \"id\": 1, \"title\": \"extra\" }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidTransition]:", r.Content, StringComparison.Ordinal);
    Assert.Contains("frozen", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task AddStep_UnknownPlan_FailsPlanNotFound()
  {
    PlanCapabilityProvider provider = New(out _);
    CapabilityInvocationResult r = await provider.InvokeAsync("add-step",
      /*lang=json,strict*/"{ \"id\": 7, \"title\": \"s\" }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [PlanNotFound]:", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task AddStep_WithPosition_InsertsAndRenumbers()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("add-step",
      /*lang=json,strict*/"{ \"id\": 1, \"title\": \"inserted\", \"position\": 2 }",
      TestContext.Current.CancellationToken);
    Assert.False(r.IsError);
    Assert.Equal("[plan] added step 2 to #1", r.Content);
    CapabilityInvocationResult shown = await provider.InvokeAsync("show", /*lang=json,strict*/"{ \"id\": 1 }", TestContext.Current.CancellationToken);
    Assert.Contains("  1. [ Pending ] one", shown.Content, StringComparison.Ordinal);
    Assert.Contains("  2. [ Pending ] inserted", shown.Content, StringComparison.Ordinal);
    Assert.Contains("  3. [ Pending ] two", shown.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task AddStep_PositionPastTheEnd_FailsInvalidTransition_NamingTheHighestPosition()
  {
    // A REFUSED INSERTION IS NOT A MISSING STEP: the position named is an insert point, so the
    // aggregate's own message - which names the highest position it would accept - is rendered
    // rather than remapped to PlanStepNotFound.
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("add-step",
      /*lang=json,strict*/"{ \"id\": 1, \"title\": \"x\", \"position\": 9 }",
      TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidTransition]:", r.Content, StringComparison.Ordinal);
    Assert.Contains("highest new position is 3", r.Content, StringComparison.Ordinal);
  }

  [Theory]
  [InlineData(/*lang=json,strict*/"{ \"id\": 1, \"title\": \"x\", \"position\": 0 }")]
  [InlineData(/*lang=json,strict*/"{ \"id\": 1, \"title\": \"x\", \"position\": \"2\" }")]
  public async Task AddStep_InvalidPosition_FailsInvalidActionInput(string args)
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("add-step", args,
      TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", r.Content, StringComparison.Ordinal);
  }

  // ---- move-step -------------------------------------------------------------

  [Fact]
  public async Task MoveStep_ReordersThePlan()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("move-step",
      /*lang=json,strict*/"{ \"id\": 1, \"from\": 1, \"to\": 2 }", TestContext.Current.CancellationToken);
    Assert.False(r.IsError);
    Assert.Equal("[plan] moved step 1 to 2 in #1", r.Content);
    CapabilityInvocationResult shown = await provider.InvokeAsync("show", /*lang=json,strict*/"{ \"id\": 1 }", TestContext.Current.CancellationToken);
    Assert.Contains("  1. [ Pending ] two", shown.Content, StringComparison.Ordinal);
    Assert.Contains("  2. [ Pending ] one", shown.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task MoveStep_UnknownPosition_FailsPlanStepNotFound()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("move-step",
      /*lang=json,strict*/"{ \"id\": 1, \"from\": 1, \"to\": 9 }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidTransition]:", r.Content, StringComparison.Ordinal);
    Assert.Contains("1..2", r.Content, StringComparison.Ordinal);
  }

  [Theory]
  [InlineData(/*lang=json,strict*/"{ \"id\": 1, \"from\": 1 }")]
  [InlineData(/*lang=json,strict*/"{ \"id\": 1, \"to\": 2 }")]
  [InlineData(/*lang=json,strict*/"{ \"id\": 1, \"from\": 0, \"to\": 1 }")]
  public async Task MoveStep_MissingOrBadPosition_FailsInvalidActionInput(string args)
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("move-step", args,
      TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task MoveStep_OnFrozenPlan_FailsInvalidTransition()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    await FinishAllStepsAsync(provider, 1, 2).ConfigureAwait(true);
    _ = await provider.InvokeAsync("set-status", /*lang=json,strict*/"{ \"id\": 1, \"status\": \"Completed\" }", TestContext.Current.CancellationToken);
    CapabilityInvocationResult r = await provider.InvokeAsync("move-step",
      /*lang=json,strict*/"{ \"id\": 1, \"from\": 1, \"to\": 2 }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidTransition]:", r.Content, StringComparison.Ordinal);
  }

  // ---- update-step ---------------------------------------------------------------

  [Fact]
  public async Task UpdateStep_TitleAndDetail_Renders()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("update-step",
      /*lang=json,strict*/"{ \"id\": 1, \"position\": 2, \"title\": \"rewritten\", \"detail\": \"new detail\" }",
      TestContext.Current.CancellationToken);
    Assert.False(r.IsError);
    Assert.Equal("[plan] updated step 2 in #1", r.Content);
    CapabilityInvocationResult shown = await provider.InvokeAsync("show", /*lang=json,strict*/"{ \"id\": 1 }", TestContext.Current.CancellationToken);
    Assert.Contains("  2. [ Pending ] rewritten\n       new detail", shown.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task UpdateStep_Status_InProgress_Renders()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("update-step",
      /*lang=json,strict*/"{ \"id\": 1, \"position\": 1, \"status\": \"InProgress\" }", TestContext.Current.CancellationToken);
    Assert.False(r.IsError);
    Assert.Equal("[plan] updated step 1 in #1", r.Content);
    CapabilityInvocationResult shown = await provider.InvokeAsync("show", /*lang=json,strict*/"{ \"id\": 1 }", TestContext.Current.CancellationToken);
    Assert.Contains("  1. [ InProgress ] one", shown.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task UpdateStep_InvalidStatusToken_FailsInvalidActionInput()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("update-step",
      /*lang=json,strict*/"{ \"id\": 1, \"position\": 1, \"status\": \"done\" }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task UpdateStep_NoFields_FailsInvalidActionInput()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("update-step",
      /*lang=json,strict*/"{ \"id\": 1, \"position\": 1 }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task UpdateStep_UnknownPosition_FailsPlanStepNotFound_NamingPositionAndPlan()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("update-step",
      /*lang=json,strict*/"{ \"id\": 1, \"position\": 5, \"title\": \"x\" }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [PlanStepNotFound]:", r.Content, StringComparison.Ordinal);
    Assert.Contains("5", r.Content, StringComparison.Ordinal);
    Assert.Contains("#1", r.Content, StringComparison.Ordinal);
  }

  // ---- remove-step -------------------------------------------------------------

  [Fact]
  public async Task RemoveStep_Removes_AndRenumbersTail()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("remove-step",
      /*lang=json,strict*/"{ \"id\": 1, \"position\": 1 }", TestContext.Current.CancellationToken);
    Assert.False(r.IsError);
    Assert.Equal("[plan] removed step 1 from #1", r.Content);
    CapabilityInvocationResult shown = await provider.InvokeAsync("show", /*lang=json,strict*/"{ \"id\": 1 }", TestContext.Current.CancellationToken);
    Assert.Contains("1 step(s):", shown.Content, StringComparison.Ordinal);
    Assert.Contains("  1. [ Pending ] two\n       d", shown.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task RemoveStep_UnknownPosition_FailsPlanStepNotFound()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("remove-step",
      /*lang=json,strict*/"{ \"id\": 1, \"position\": 9 }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [PlanStepNotFound]:", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task RemoveStep_MissingPosition_FailsInvalidActionInput()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("remove-step",
      /*lang=json,strict*/"{ \"id\": 1 }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", r.Content, StringComparison.Ordinal);
  }

  // ---- set-status -------------------------------------------------------------

  [Fact]
  public async Task SetStatus_Completes_RendersCanonicalStatus()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    await FinishAllStepsAsync(provider, 1, 2).ConfigureAwait(true);
    CapabilityInvocationResult r = await provider.InvokeAsync("set-status",
      /*lang=json,strict*/"{ \"id\": 1, \"status\": \"Completed\" }", TestContext.Current.CancellationToken);
    Assert.False(r.IsError);
    Assert.Equal("[plan] #1 is now Completed", r.Content);
    CapabilityInvocationResult shown = await provider.InvokeAsync("show", /*lang=json,strict*/"{ \"id\": 1 }", TestContext.Current.CancellationToken);
    Assert.Contains("[plan #1 v4 | Completed | session root-session-1]", shown.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task SetStatus_InvalidToken_FailsInvalidActionInput()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("set-status",
      /*lang=json,strict*/"{ \"id\": 1, \"status\": \"completed\" }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", r.Content, StringComparison.Ordinal);
    Assert.Contains("Active", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task SetStatus_MissingStatus_FailsInvalidActionInput()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("set-status",
      /*lang=json,strict*/"{ \"id\": 1 }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task SetStatus_FromTerminal_FailsInvalidTransition_NamingAllowedMoves()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    await FinishAllStepsAsync(provider, 1, 2).ConfigureAwait(true);
    _ = await provider.InvokeAsync("set-status", /*lang=json,strict*/"{ \"id\": 1, \"status\": \"Completed\" }", TestContext.Current.CancellationToken);
    CapabilityInvocationResult r = await provider.InvokeAsync("set-status",
      /*lang=json,strict*/"{ \"id\": 1, \"status\": \"Active\" }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidTransition]:", r.Content, StringComparison.Ordinal);
    Assert.Contains("'active'", r.Content, StringComparison.Ordinal);
    Assert.Contains("'completed'", r.Content, StringComparison.Ordinal);
    Assert.Contains("'abandoned'", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task SetStatus_UnknownPlan_FailsPlanNotFound()
  {
    PlanCapabilityProvider provider = New(out _);
    CapabilityInvocationResult r = await provider.InvokeAsync("set-status",
      /*lang=json,strict*/"{ \"id\": 4, \"status\": \"Completed\" }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [PlanNotFound]:", r.Content, StringComparison.Ordinal);
  }

  // ---- completion invariant (issue #271) -------------------------------------

  [Fact]
  public async Task SetStatus_Completed_WithPendingStep_FailsInvalidTransition_NamingPositions_AndLeavesStatus()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    _ = await provider.InvokeAsync("update-step",
      /*lang=json,strict*/"{ \"id\": 1, \"position\": 1, \"status\": \"Done\" }", TestContext.Current.CancellationToken);
    CapabilityInvocationResult r = await provider.InvokeAsync("set-status",
      /*lang=json,strict*/"{ \"id\": 1, \"status\": \"Completed\" }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidTransition]:", r.Content, StringComparison.Ordinal);
    Assert.Contains("2 (Pending)", r.Content, StringComparison.Ordinal);
    Assert.Contains("Skipped", r.Content, StringComparison.Ordinal);
    CapabilityInvocationResult shown = await provider.InvokeAsync("show", /*lang=json,strict*/"{ \"id\": 1 }", TestContext.Current.CancellationToken);
    Assert.Contains("[plan #1 v2 | Active | session root-session-1]", shown.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task SetStatus_Completed_WhenEveryStepDoneOrSkipped_Succeeds()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    _ = await provider.InvokeAsync("update-step",
      /*lang=json,strict*/"{ \"id\": 1, \"position\": 1, \"status\": \"Done\" }", TestContext.Current.CancellationToken);
    _ = await provider.InvokeAsync("update-step",
      /*lang=json,strict*/"{ \"id\": 1, \"position\": 2, \"status\": \"Skipped\" }", TestContext.Current.CancellationToken);
    CapabilityInvocationResult r = await provider.InvokeAsync("set-status",
      /*lang=json,strict*/"{ \"id\": 1, \"status\": \"Completed\" }", TestContext.Current.CancellationToken);
    Assert.False(r.IsError);
    Assert.Equal("[plan] #1 is now Completed", r.Content);
  }

  [Fact]
  public async Task SetStatus_Abandoned_WithPendingSteps_StillSucceeds()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("set-status",
      /*lang=json,strict*/"{ \"id\": 1, \"status\": \"Abandoned\" }", TestContext.Current.CancellationToken);
    Assert.False(r.IsError);
    Assert.Equal("[plan] #1 is now Abandoned", r.Content);
  }

  [Fact]
  public async Task UpdateStep_Status_Skipped_Renders()
  {
    PlanCapabilityProvider provider = await SeededAsync();
    CapabilityInvocationResult r = await provider.InvokeAsync("update-step",
      /*lang=json,strict*/"{ \"id\": 1, \"position\": 1, \"status\": \"Skipped\" }", TestContext.Current.CancellationToken);
    Assert.False(r.IsError);
    Assert.Equal("[plan] updated step 1 in #1", r.Content);
    CapabilityInvocationResult shown = await provider.InvokeAsync("show", /*lang=json,strict*/"{ \"id\": 1 }", TestContext.Current.CancellationToken);
    Assert.Contains("  1. [ Skipped ] one", shown.Content, StringComparison.Ordinal);
  }

  [Fact]
  public void SetStatus_Description_StatesTheCompletionInvariant()
  {
    PlanCapabilityProvider provider = New(out _);
    ActionDescriptor setStatus = provider.Actions.Single(a => a.Name == "set-status");
    Assert.Contains("Skipped", setStatus.Description, StringComparison.Ordinal);
    Assert.Contains("InvalidTransition", setStatus.Description, StringComparison.Ordinal);
  }

  // ---- surface ---------------------------------------------------------------

  [Fact]
  public void Provider_ExposesTenValidUniqueActions_UnderIdPlan()
  {
    PlanCapabilityProvider provider = New(out _);
    Assert.Equal("plan", provider.Id);
    // 'review' is the eighth (issue #320): the writer a reviewer records its verdict through.
    // 'move-step' is the ninth: the only action that changes a plan's step order.
    // 'start' is the tenth: the act that hands a plan to the harness, which runs its steps.
    string[] expected = ["create", "show", "index", "add-step", "move-step", "update-step",
        "remove-step", "review", "start", "set-status"];
    Assert.Equal(expected.Length, provider.Actions.Count);
    Assert.Equal(expected, provider.Actions.Select(a => a.Name));
    Assert.All(provider.Actions, a => Assert.True(CapabilityNameRules.IsValidActionName(a.Name)));
    Assert.Equal(expected, provider.Actions.Select(a => a.Name).Distinct());
  }

  [Fact]
  public async Task UnknownAction_FailsUnknownAction()
  {
    PlanCapabilityProvider provider = New(out _);
    CapabilityInvocationResult r = await provider.InvokeAsync("rename", "{ }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [UnknownAction]:", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task MalformedJson_FailsInvalidActionInput()
  {
    PlanCapabilityProvider provider = New(out _);
    CapabilityInvocationResult r = await provider.InvokeAsync("create", "not json", TestContext.Current.CancellationToken);
    Assert.True(r.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", r.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task NullOptionalFields_Accepted_AndRenderAsAbsent()
  {
    PlanCapabilityProvider provider = New(out _);
    CapabilityInvocationResult r = await provider.InvokeAsync("add-step",
      /*lang=json,strict*/"{ \"id\": 1, \"title\": \"s\", \"detail\": null }", TestContext.Current.CancellationToken);
    Assert.True(r.IsError); // no plan #1 yet -> PlanNotFound, proving the parse layer accepted nulls
    Assert.StartsWith("Error [PlanNotFound]:", r.Content, StringComparison.Ordinal);
    _ = await provider.InvokeAsync("create", /*lang=json,strict*/"{ \"title\": \"T\", \"goal\": \"G\" }", TestContext.Current.CancellationToken);
    CapabilityInvocationResult added = await provider.InvokeAsync("add-step",
      /*lang=json,strict*/"{ \"id\": 1, \"title\": \"s\", \"detail\": null }", TestContext.Current.CancellationToken);
    Assert.False(added.IsError);
    CapabilityInvocationResult shown = await provider.InvokeAsync("show", /*lang=json,strict*/"{ \"id\": 1 }", TestContext.Current.CancellationToken);
    Assert.Contains("  1. [ Pending ] s", shown.Content, StringComparison.Ordinal);
    Assert.DoesNotContain("\u2014", shown.Content, StringComparison.Ordinal);
  }
}
