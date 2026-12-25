using eThangAgent.SharedKernel;

namespace eThangAgent.CapabilityDomain.Tests;

/// <summary>R1 exec-path tests: the filtered capability registry fails denied-but-real
///     actions with GrantViolation (distinguishable from unknown), passes granted ones
///     through untouched, and audits every denial.</summary>
public class FilteredCapabilityRegistryTests
{
  private sealed class StubProvider(params string[] actions) : ICapabilityProvider
  {
    public string Id => "stub";
    public IReadOnlyList<ActionDescriptor> Actions { get; } =
        [.. actions.Select(a => new ActionDescriptor(a, "sum", "desc", [], []))];

    public string? LastAction { get; private set; }
    public string? LastJson { get; private set; }

    public Task<CapabilityInvocationResult> InvokeAsync(string actionName, string jsonArguments, CancellationToken ct = default)
    {
      LastAction = actionName;
      LastJson = jsonArguments;
      return Task.FromResult(new CapabilityInvocationResult("ok", false));
    }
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

  private static CapabilityRegistry Inner()
      => CapabilityRegistry.Create([new StubProvider("read", "exec", "web_fetch")]);

  [Fact]
  public void Resolve_GrantedAction_Resolves()
  {
    FilteredCapabilityRegistry registry = new(Inner(),
        new HashSet<string>(StringComparer.Ordinal) { "read", "web_fetch" });

    Assert.True(registry.Resolve("read").IsSuccess);
  }

  [Fact]
  public void Resolve_DeniedButRealAction_FailsWithGrantViolation()
  {
    FilteredCapabilityRegistry registry = new(Inner(),
        new HashSet<string>(StringComparer.Ordinal) { "read" });

    Result<ResolvedCapability> resolved = registry.Resolve("exec");
    Assert.False(resolved.IsSuccess);
    Assert.Equal("GrantViolation", resolved.Error.Code);
  }

  [Fact]
  public void Resolve_UnknownAction_InnerUnknownActionErrorStands()
  {
    FilteredCapabilityRegistry registry = new(Inner(),
        new HashSet<string>(StringComparer.Ordinal) { "read" });

    Result<ResolvedCapability> resolved = registry.Resolve("nope");
    Assert.False(resolved.IsSuccess);
    Assert.Equal("UnknownAction", resolved.Error.Code);
  }

  [Fact]
  public void Resolve_DeniedDispatch_AuditsTheActionName()
  {
    List<string> denied = [];
    FilteredCapabilityRegistry registry = new(Inner(),
        new HashSet<string>(StringComparer.Ordinal) { "read" }, onDenial: denied.Add);

    _ = registry.Resolve("exec");
    _ = registry.Resolve("nope");

    _ = Assert.Single(denied);
    Assert.Equal("exec", denied[0]);
  }

  [Fact]
  public void Providers_PassesThrough()
  {
    FilteredCapabilityRegistry registry = new(Inner(),
        new HashSet<string>(StringComparer.Ordinal) { "read" });

    Assert.NotEmpty(registry.Providers); // surface metadata is harmless; Resolve is the gate
  }

  [Fact]
  public void Resolve_NullName_Throws()
  {
    FilteredCapabilityRegistry registry = new(new NullTolerantRegistry(),
        new HashSet<string>(StringComparer.Ordinal) { "read" });

    ArgumentNullException ex = Assert.Throws<ArgumentNullException>(() => registry.Resolve(null!));
    Assert.Equal("nameOrRef", ex.ParamName);
  }

  [Fact]
  public void Resolve_DeniedButRealAction_MessageNamesTheAction()
  {
    FilteredCapabilityRegistry registry = new(Inner(),
        new HashSet<string>(StringComparer.Ordinal) { "read" });

    Result<ResolvedCapability> resolved = registry.Resolve("exec");

    Assert.False(resolved.IsSuccess);
    Assert.Equal("action 'exec' is not granted to this agent.", resolved.Error.Message);
  }

  [Fact]
  public async Task InvokeAsync_GrantedCapability_DelegatesToInner()
  {
    StubProvider stub = new("read", "exec");
    CapabilityRegistry inner = CapabilityRegistry.Create([stub]);
    FilteredCapabilityRegistry registry = new(inner,
        new HashSet<string>(StringComparer.Ordinal) { "read" });
    ResolvedCapability capability = inner.Resolve("read").Value!;

    CapabilityInvocationResult result = await registry.InvokeAsync(capability, "{}", ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsError);
    Assert.Equal("read", stub.LastAction);
    Assert.Equal("{}", stub.LastJson);
  }

  [Fact]
  public async Task InvokeAsync_DeniedCapability_FailsGrantViolation_AndAudits()
  {
    List<string> denied = [];
    CapabilityRegistry inner = Inner();
    FilteredCapabilityRegistry registry = new(inner,
        new HashSet<string>(StringComparer.Ordinal) { "read" }, onDenial: denied.Add);
    ResolvedCapability capability = inner.Resolve("exec").Value!;

    CapabilityInvocationResult result = await registry.InvokeAsync(capability, "{}", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsError);
    Assert.Equal("Error [GrantViolation]: action 'exec' is not granted to this agent.", result.Content);
    Assert.Equal("exec", Assert.Single(denied));
  }

  [Fact]
  public async Task InvokeAsync_NullCapability_Throws()
  {
    FilteredCapabilityRegistry registry = new(Inner(),
        new HashSet<string>(StringComparer.Ordinal) { "read" });

    _ = await Assert.ThrowsAsync<ArgumentNullException>(
        () => registry.InvokeAsync(null!, "{}", ct: TestContext.Current.CancellationToken));
  }
}
