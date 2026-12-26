using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Capability.Domain.Tests;

/// <summary>The surface a turn exposes when the harness hands the work to a successor: one
///     provider advertising one action, every other real action refused as a grant violation
///     and audited once, and an unknown name keeping the inner registry's own error.</summary>
public class SingleActionCapabilityRegistryTests
{
  private static ActionDescriptor Act(string name) => new(name, "sum", "desc", []);

  private static CapabilityRegistry Inner(params ActionDescriptor[] actions)
      => CapabilityRegistry.Create([new StubProvider("agent", actions)]);

  [Fact]
  public void Providers_NarrowToTheOneAction_UnderTheGivenProviderId()
  {
    SingleActionCapabilityRegistry registry = new(Inner(Act("read"), Act("exec")), "handoff", "read");

    ProviderCapabilities provider = Assert.Single(registry.Providers);
    Assert.Equal("handoff", provider.Id);
    Assert.Equal("read", Assert.Single(provider.Actions).Name);
  }

  [Fact]
  public void Providers_PicksTheProviderThatExposesTheAction()
  {
    CapabilityRegistry inner = CapabilityRegistry.Create(
        [new StubProvider("a", Act("exec")), new StubProvider("b", Act("read"), Act("grep"))]);
    SingleActionCapabilityRegistry registry = new(inner, "handoff", "read");

    ProviderCapabilities provider = Assert.Single(registry.Providers);
    Assert.Equal("handoff", provider.Id);
    Assert.Equal("read", Assert.Single(provider.Actions).Name);
  }

  [Fact]
  public void Providers_ActionNotExposed_IsEmpty()
  {
    SingleActionCapabilityRegistry registry = new(Inner(Act("read")), "handoff", "exec");

    Assert.Empty(registry.Providers);
  }

  [Fact]
  public void Resolve_TheGrantedAction_Resolves()
  {
    SingleActionCapabilityRegistry registry = new(Inner(Act("read"), Act("exec")), "handoff", "read");

    Result<ResolvedCapability> resolved = registry.Resolve("read");

    Assert.True(resolved.IsSuccess);
    Assert.Equal("read", resolved.Value.Action.Name);
  }

  [Fact]
  public void Resolve_AnotherRealAction_FailsGrantViolation_AndAudits()
  {
    List<string> denied = [];
    SingleActionCapabilityRegistry registry = new(Inner(Act("read"), Act("exec")), "handoff", "read", denied.Add);

    Result<ResolvedCapability> resolved = registry.Resolve("exec");

    Assert.False(resolved.IsSuccess);
    Assert.Equal("GrantViolation", resolved.Error.Code);
    Assert.Equal("action 'exec' is not granted to this agent.", resolved.Error.Message);
    Assert.Equal("exec", Assert.Single(denied));
  }

  [Fact]
  public void Resolve_UnknownName_KeepsTheInnerError_WithoutAuditing()
  {
    List<string> denied = [];
    SingleActionCapabilityRegistry registry = new(Inner(Act("read")), "handoff", "read", denied.Add);

    Result<ResolvedCapability> resolved = registry.Resolve("nope");

    Assert.False(resolved.IsSuccess);
    Assert.Equal("UnknownAction", resolved.Error.Code);
    Assert.Empty(denied);
  }

  [Fact]
  public void Resolve_NullName_Throws()
  {
    SingleActionCapabilityRegistry registry = new(new NullTolerantRegistry(), "handoff", "read");

    ArgumentNullException ex = Assert.Throws<ArgumentNullException>(() => registry.Resolve(null!));
    Assert.Equal("nameOrRef", ex.ParamName);
  }

  [Fact]
  public async Task InvokeAsync_GrantedCapability_DelegatesToInner()
  {
    RecordingRegistry inner = new(Inner(Act("read"), Act("exec")));
    SingleActionCapabilityRegistry registry = new(inner, "handoff", "read");
    ResolvedCapability capability = inner.Resolve("read").Value!;

    CapabilityInvocationResult result = await registry.InvokeAsync(capability, "{}", ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsError);
    Assert.Equal("read", inner.LastAction);
    Assert.Equal("{}", inner.LastJson);
  }

  [Fact]
  public async Task InvokeAsync_DeniedCapability_FailsGrantViolation_AndAudits()
  {
    List<string> denied = [];
    CapabilityRegistry inner = Inner(Act("read"), Act("exec"));
    SingleActionCapabilityRegistry registry = new(inner, "handoff", "read", denied.Add);
    ResolvedCapability capability = inner.Resolve("exec").Value!;

    CapabilityInvocationResult result = await registry.InvokeAsync(capability, "{}", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsError);
    Assert.Equal("Error [GrantViolation]: action 'exec' is not granted to this agent.", result.Content);
    Assert.Equal("exec", Assert.Single(denied));
  }

  [Fact]
  public async Task InvokeAsync_NullCapability_Throws()
  {
    SingleActionCapabilityRegistry registry = new(Inner(Act("read")), "handoff", "read");

    _ = await Assert.ThrowsAsync<ArgumentNullException>(
        () => registry.InvokeAsync(null!, "{}", ct: TestContext.Current.CancellationToken));
  }

  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("   ")]
  public void Constructor_BlankActionName_Throws(string? actionName)
  {
    ArgumentException ex = Assert.Throws<ArgumentException>(
        () => new SingleActionCapabilityRegistry(Inner(Act("read")), "handoff", actionName!));

    Assert.Contains("An action name is required.", ex.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Constructor_NullInner_Throws()
  {
    _ = Assert.Throws<ArgumentNullException>(
        () => new SingleActionCapabilityRegistry(null!, "handoff", "read"));
  }

  private sealed class StubProvider(string id, params ActionDescriptor[] actions) : ICapabilityProvider
  {
    public string Id { get; } = id;
    public IReadOnlyList<ActionDescriptor> Actions { get; } = actions;

    public Task<CapabilityInvocationResult> InvokeAsync(
        string actionName, string jsonArguments, CancellationToken ct = default)
        => Task.FromResult(CapabilityInvocationResult.Ok("ok"));
  }

  private sealed class NullTolerantRegistry : ICapabilityRegistry
  {
    public IReadOnlyList<ProviderCapabilities> Providers => [];

    public Result<ResolvedCapability> Resolve(string nameOrRef)
        => Result.Failure<ResolvedCapability>(new DomainError("UnknownAction", "stub"));

    public Task<CapabilityInvocationResult> InvokeAsync(
        ResolvedCapability capability, string jsonArguments, CancellationToken ct = default)
        => Task.FromResult(CapabilityInvocationResult.Fail("stub"));
  }

  private sealed class RecordingRegistry(CapabilityRegistry inner) : ICapabilityRegistry
  {
    public string? LastAction { get; private set; }
    public string? LastJson { get; private set; }

    public IReadOnlyList<ProviderCapabilities> Providers => inner.Providers;

    public Result<ResolvedCapability> Resolve(string nameOrRef) => inner.Resolve(nameOrRef);

    public Task<CapabilityInvocationResult> InvokeAsync(
        ResolvedCapability capability, string jsonArguments, CancellationToken ct = default)
    {
      LastAction = capability.Action.Name;
      LastJson = jsonArguments;
      return inner.InvokeAsync(capability, jsonArguments, ct);
    }
  }
}
