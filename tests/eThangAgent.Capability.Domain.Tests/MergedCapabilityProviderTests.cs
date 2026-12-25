using eThangAgent.CapabilityDomain;

namespace eThangAgent.Capability.Domain.Tests;

/// <summary>Several providers behind one id: the action lists merge in source order, and a
///     dispatch goes to the first source that exposes the action.</summary>
public class MergedCapabilityProviderTests
{
  private static ActionDescriptor Act(string name) => new(name, "sum", "desc", []);

  [Fact]
  public void Actions_MergeEverySource_InOrder()
  {
    MergedCapabilityProvider provider = new("merged",
        [new StubProvider("a", Act("read"), Act("grep")), new StubProvider("b", Act("exec"))]);

    Assert.Equal("merged", provider.Id);
    Assert.Collection(provider.Actions,
        a => Assert.Equal("read", a.Name),
        a => Assert.Equal("grep", a.Name),
        a => Assert.Equal("exec", a.Name));
  }

  [Fact]
  public async Task InvokeAsync_DispatchesToTheOwningSource_WithTheArguments()
  {
    StubProvider first = new("a", Act("exec"));
    StubProvider second = new("b", Act("read"), Act("grep"));
    MergedCapabilityProvider provider = new("merged", [first, second]);

    CapabilityInvocationResult result = await provider.InvokeAsync("read",
        /*lang=json,strict*/
        "{\"x\":1}", ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsError);
    Assert.Equal("b:read:{\"x\":1}", result.Content);
    Assert.Null(first.LastAction);
    Assert.Equal("read", second.LastAction);
  }

  [Fact]
  public async Task InvokeAsync_FirstSourceExposingTheActionWins()
  {
    StubProvider first = new("a", Act("read"));
    StubProvider second = new("b", Act("read"));
    MergedCapabilityProvider provider = new("merged", [first, second]);

    CapabilityInvocationResult result = await provider.InvokeAsync("read", "{}", ct: TestContext.Current.CancellationToken);

    Assert.Equal("a:read:{}", result.Content);
    Assert.Null(second.LastAction);
  }

  [Fact]
  public async Task InvokeAsync_UnknownAction_FailsWithUnknownAction()
  {
    MergedCapabilityProvider provider = new("merged", [new StubProvider("a", Act("read"))]);

    CapabilityInvocationResult result = await provider.InvokeAsync("nope", "{}", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsError);
    Assert.Equal("Error [UnknownAction]: Unknown action: nope.", result.Content);
  }

  [Fact]
  public void Constructor_NullSources_Throws()
      => Assert.Throws<ArgumentNullException>(() => new MergedCapabilityProvider("merged", null!));

  private sealed class StubProvider(string id, params ActionDescriptor[] actions) : ICapabilityProvider
  {
    public string Id { get; } = id;
    public IReadOnlyList<ActionDescriptor> Actions { get; } = actions;
    public string? LastAction { get; private set; }

    public Task<CapabilityInvocationResult> InvokeAsync(
        string actionName, string jsonArguments, CancellationToken ct = default)
    {
      LastAction = actionName;
      return Task.FromResult(CapabilityInvocationResult.Ok($"{Id}:{actionName}:{jsonArguments}"));
    }
  }
}
