using eThangAgent.AgentDomain;
using eThangAgent.CapabilityDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition.Tests;

/// <summary>The handoff surface (plan #249): while a turn is a context-handoff turn the
///     capability surface exposes exactly one action, agent.launch, and every other name is
///     refused with the grant-violation sentence. The narrowing is read at RESOLVE time, so
///     the same container serves the narrowed surface to that turn and the full one to every
///     other.</summary>
[Trait("Category", "Process")]
public class HandoffSurfaceTests
{
  private static ServiceProvider Build(string workspaceRoot)
  {
    AgentSettings settings = new(
        new OpenRouterSettings("sk-or-test", new Uri("https://openrouter.test")),
        new AgentRunOptions(null, 2));
    using TestAppDatabase db = TestAppDatabase.Create();
    return new ServiceCollection()
        .AddEThangAgentCore(settings, Providers.OpenRouter,
            ModelConfig.Create("test/model", 512, 0.5f, 8192).Value!,
            new AgentHostOptions(
                FixedWorkspaceContext.ForPath(workspaceRoot), new UnrootedPathResolver()), db.Database)
        .BuildServiceProvider();
  }

  [Fact]
  public void HandoffTurn_Surface_ExposesExactlyOneProvider_WithExactlyOneAction()
  {
    DirectoryInfo ws = TestTempRoot.CreateDirectory("ethang-handoff-surface");
    try
    {
      using ServiceProvider services = Build(ws.FullName);
      Func<ICapabilityRegistry> factory = services.GetRequiredService<Func<ICapabilityRegistry>>();

      using (HandoffLedger.Push())
      {
        HandoffLedger.Current!.RequestHandoff();
        ICapabilityRegistry narrowed = factory();

        ProviderCapabilities provider = Assert.Single(narrowed.Providers);
        Assert.Equal(AgentCapabilityProvider.ProviderId, provider.Id);
        ActionDescriptor action = Assert.Single(provider.Actions);
        Assert.Equal(AgentCapabilityProvider.LaunchActionName, action.Name);
      }
    }
    finally
    {
      ws.Delete(true);
    }
  }

  [Fact]
  public void HandoffTurn_RefusesEveryOtherAction_WithTheGrantViolationSentence()
  {
    DirectoryInfo ws = TestTempRoot.CreateDirectory("ethang-handoff-refusal");
    try
    {
      using ServiceProvider services = Build(ws.FullName);
      Func<ICapabilityRegistry> factory = services.GetRequiredService<Func<ICapabilityRegistry>>();

      using (HandoffLedger.Push())
      {
        HandoffLedger.Current!.RequestHandoff();
        ICapabilityRegistry narrowed = factory();

        Assert.True(narrowed.Resolve("agent.launch").IsSuccess);
        Result<ResolvedCapability> denied = narrowed.Resolve("read");
        Assert.False(denied.IsSuccess);
        Assert.Equal("GrantViolation", denied.Error.Code);
        Assert.Equal("action 'read' is not granted to this agent.", denied.Error.Message);
        // An unknown name keeps the registry's own error: a typo stays distinguishable
        // from a policy refusal.
        Assert.Equal("UnknownAction", narrowed.Resolve("nope").Error!.Code);
      }
    }
    finally
    {
      ws.Delete(true);
    }
  }

  [Fact]
  public void NonHandoffTurn_KeepsTheFullSurface_AfterAHandoffTurnEnded()
  {
    DirectoryInfo ws = TestTempRoot.CreateDirectory("ethang-handoff-restore");
    try
    {
      using ServiceProvider services = Build(ws.FullName);
      Func<ICapabilityRegistry> factory = services.GetRequiredService<Func<ICapabilityRegistry>>();

      using (HandoffLedger.Push())
      {
        HandoffLedger.Current!.RequestHandoff();
        _ = Assert.Single(factory().Providers);
      }

      // The narrowing was read at resolve time, so nothing was captured: the next turn's
      // surface is the full one again.
      ICapabilityRegistry full = factory();
      Assert.True(full.Providers.Count > 1, $"the surface did not come back: {full.Providers.Count}");
      Assert.True(full.Resolve("read").IsSuccess);
    }
    finally
    {
      ws.Delete(true);
    }
  }
}
