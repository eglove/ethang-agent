using eThangAgent.SharedKernel;

namespace eThangAgent.CapabilityDomain.Tests;

/// <summary>The plan-mode capability registry: while plan mode is enabled it refuses every
///     action that is not read-only in-band and lets read-only actions through, and loading
///     the plan skill switches it on. Resolution passes through unchanged.</summary>
public class PlanModeCapabilityRegistryTests
{
  private sealed class StubProvider : ICapabilityProvider
  {
    public string Id => "stub";
    public IReadOnlyList<ActionDescriptor> Actions { get; } =
    [
      new ActionDescriptor("read", "sum", "desc", [], []),
      new ActionDescriptor("write", "sum", "desc", [], []),
      new ActionDescriptor("skill_view", "sum", "desc", [], []),
      new ActionDescriptor("skill_invoke", "sum", "desc", [], []),
    ];

    public int Invocations { get; private set; }

    public string? LastAction { get; private set; }

    public bool FailNext { get; set; }

    public Task<CapabilityInvocationResult> InvokeAsync(string actionName, string jsonArguments, CancellationToken ct = default)
    {
      Invocations++;
      LastAction = actionName;
      return Task.FromResult(FailNext
          ? CapabilityInvocationResult.Fail("Error [SkillNotFound]: nope")
          : new CapabilityInvocationResult("ok", false));
    }
  }

  private static (PlanModeCapabilityRegistry Registry, StubProvider Provider, Func<bool> Enabled, Func<int> Entered) Build(bool startEnabled = false)
  {
    StubProvider provider = new();
    ICapabilityRegistry inner = CapabilityRegistry.Create([provider]);
    bool enabled = startEnabled;
    int entered = 0;
    PlanModeCapabilityRegistry registry = new(inner, () => enabled, () =>
    {
      enabled = true;
      entered++;
    });
    return (registry, provider, () => enabled, () => entered);
  }

  private static async Task<CapabilityInvocationResult> CallAsync(PlanModeCapabilityRegistry registry, string action, string json)
  {
    Result<ResolvedCapability> resolved = registry.Resolve(action);
    Assert.True(resolved.IsSuccess, "resolution must not be gated by plan mode");
    return await registry.InvokeAsync(resolved.Value, json, TestContext.Current.CancellationToken).ConfigureAwait(true);
  }

  [Fact]
  public async Task Enabled_WriteIsRefusedInBand_AndNeverReachesTheProvider()
  {
    (PlanModeCapabilityRegistry registry, StubProvider provider, _, _) = Build(startEnabled: true);

    CapabilityInvocationResult result = await CallAsync(registry, "write", "{}").ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [PlanMode]:", result.Content, StringComparison.Ordinal);
    Assert.Equal(0, provider.Invocations);
  }

  [Fact]
  public async Task Enabled_ReadIsAllowed()
  {
    (PlanModeCapabilityRegistry registry, StubProvider provider, _, _) = Build(startEnabled: true);

    CapabilityInvocationResult result = await CallAsync(registry, "read", "{}").ConfigureAwait(true);

    Assert.False(result.IsError);
    Assert.Equal(1, provider.Invocations);
  }

  [Fact]
  public async Task Disabled_WriteIsAllowed()
  {
    (PlanModeCapabilityRegistry registry, StubProvider provider, _, _) = Build();

    CapabilityInvocationResult result = await CallAsync(registry, "write", "{}").ConfigureAwait(true);

    Assert.False(result.IsError);
    Assert.Equal(1, provider.Invocations);
  }

  [Fact]
  public async Task LoadingPlanSkillViaView_EnablesPlanMode()
  {
    (PlanModeCapabilityRegistry registry, _, Func<bool> enabled, Func<int> entered) = Build();

    CapabilityInvocationResult result = await CallAsync(registry, "skill_view", /*lang=json,strict*/ "{\"name\":\"plan\"}").ConfigureAwait(true);

    Assert.False(result.IsError);
    Assert.True(enabled());
    Assert.Equal(1, entered());
  }

  [Fact]
  public async Task LoadingPlanSkillViaInvoke_EnablesPlanMode()
  {
    (PlanModeCapabilityRegistry registry, _, Func<bool> enabled, _) = Build();

    _ = await CallAsync(registry, "skill_invoke", /*lang=json,strict*/ "{\"name\":\"plan\"}").ConfigureAwait(true);

    Assert.True(enabled());
  }

  [Fact]
  public async Task FailedPlanSkillLoad_DoesNotEnablePlanMode()
  {
    (PlanModeCapabilityRegistry registry, StubProvider provider, Func<bool> enabled, Func<int> entered) = Build();
    provider.FailNext = true;

    CapabilityInvocationResult result = await CallAsync(registry, "skill_view", /*lang=json,strict*/ "{\"name\":\"plan\"}").ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.False(enabled());
    Assert.Equal(0, entered());
  }

  [Fact]
  public async Task LoadingAnotherSkill_DoesNotEnablePlanMode()
  {
    (PlanModeCapabilityRegistry registry, _, Func<bool> enabled, _) = Build();

    _ = await CallAsync(registry, "skill_view", /*lang=json,strict*/ "{\"name\":\"writing\"}").ConfigureAwait(true);

    Assert.False(enabled());
  }

  [Fact]
  public async Task LoadingPlanSkillAgain_WhileEnabled_DoesNotReenter()
  {
    (PlanModeCapabilityRegistry registry, _, _, Func<int> entered) = Build(startEnabled: true);

    _ = await CallAsync(registry, "skill_view", /*lang=json,strict*/ "{\"name\":\"plan\"}").ConfigureAwait(true);

    Assert.Equal(0, entered());
  }

  [Theory]
  [InlineData("skill_view", /*lang=json,strict*/ "{\"name\":\"plan\"}", true)]
  [InlineData("skill_invoke", /*lang=json,strict*/ "{\"name\":\" plan \"}", true)]
  [InlineData("skill_view", /*lang=json,strict*/ "{\"name\":\"Plan\"}", true)]
  [InlineData("skill_view", /*lang=json,strict*/ "{\"name\":\"planner\"}", false)]
  [InlineData("skill_list", /*lang=json,strict*/ "{\"name\":\"plan\"}", false)]
  [InlineData("skill_view", "not json", false)]
  public void LoadsPlanSkill_RecognisesOnlyThePlanSkillLoad(string action, string json, bool expected)
      => Assert.Equal(expected, PlanModeCapabilityRegistry.LoadsPlanSkill(action, json));

  [Fact]
  public void Resolve_UnknownAction_InnerErrorStands()
  {
    (PlanModeCapabilityRegistry registry, _, _, _) = Build(startEnabled: true);

    Assert.False(registry.Resolve("nope").IsSuccess);
  }

  [Fact]
  public void Resolve_NullName_ThrowsFromTheGate()
  {
    PlanModeCapabilityRegistry registry = Wrapping(new PermissiveRegistry(), enabled: true);

    ArgumentNullException ex = Assert.Throws<ArgumentNullException>(() => registry.Resolve(null!));

    Assert.Equal("nameOrRef", ex.ParamName);
  }

  [Fact]
  public async Task InvokeAsync_NullCapability_ThrowsFromTheGate()
  {
    PlanModeCapabilityRegistry registry = Wrapping(new PermissiveRegistry(), enabled: false);

    ArgumentNullException ex = await Assert.ThrowsAsync<ArgumentNullException>(
        () => registry.InvokeAsync(null!, "{}", TestContext.Current.CancellationToken)).ConfigureAwait(true);

    Assert.Equal("capability", ex.ParamName);
  }

  [Fact]
  public async Task InvokeAsync_NullArguments_ThrowsFromTheGate()
  {
    PlanModeCapabilityRegistry registry = Wrapping(new PermissiveRegistry(), enabled: false);
    ResolvedCapability capability = new("stub", new ActionDescriptor("write", "sum", "desc", []));

    ArgumentNullException ex = await Assert.ThrowsAsync<ArgumentNullException>(
        () => registry.InvokeAsync(capability, null!, TestContext.Current.CancellationToken)).ConfigureAwait(true);

    Assert.Equal("jsonArguments", ex.ParamName);
  }

  private static PlanModeCapabilityRegistry Wrapping(ICapabilityRegistry inner, bool enabled) =>
      new(inner, () => enabled, static () => { });

  private sealed class PermissiveRegistry : ICapabilityRegistry
  {
    public IReadOnlyList<ProviderCapabilities> Providers { get; } = [];

    public Result<ResolvedCapability> Resolve(string nameOrRef)
        => Result.Success(new ResolvedCapability("stub", new ActionDescriptor("read", "sum", "desc", [])));

    public Task<CapabilityInvocationResult> InvokeAsync(
        ResolvedCapability capability, string jsonArguments, CancellationToken ct = default)
        => Task.FromResult(CapabilityInvocationResult.Ok("ok"));
  }
}
