using eThangAgent.AgentDomain;
using eThangAgent.CapabilityDomain;
using eThangAgent.ModelDomain;
using eThangAgent.PlanDomain;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition.Tests;

[Trait("Category", "Process")]
public class PlanWiringTests
{
  // Fixture copied from ToolSurfaceTests.Build() — the established way to build the
  // composition's ServiceProvider in tests (FixedWorkspaceContext scopes the stores to "app").
  private static ServiceProvider Build()
  {
    using TestAppDatabase db = TestAppDatabase.Create();
    AgentSettings settings = new(
        new OpenRouterSettings("sk-or-test", new Uri("https://openrouter.test")),
        new AgentRunOptions(null, 2));
    return new ServiceCollection()
        .AddEThangAgentCore(settings, Providers.OpenRouter,
            ModelConfig.Create("test/model", 512, 0.5f, 8192).Value!,
            new AgentHostOptions(
                FixedWorkspaceContext.ForPath("app"), new UnrootedPathResolver()), db.Database)
        .BuildServiceProvider();
  }

  [Fact]
  public void Container_ResolvesPlanProvider_WithTenValidActions()
  {
    using ServiceProvider services = Build();
    PlanCapabilityProvider provider = services.GetRequiredService<PlanCapabilityProvider>();
    Assert.Equal("plan", provider.Id);
    // 'review' is the eighth (issue #320): the writer a reviewer records its verdict through.
    // 'move-step' is the ninth: the only action that changes a plan's step order. 'start' is the
    // tenth: the act that hands a plan to the harness, which runs its steps.
    Assert.Equal(10, provider.Actions.Count);
    Assert.All(provider.Actions, a => Assert.True(CapabilityNameRules.IsValidActionName(a.Name)));
  }

  [Fact]
  public void RootSurface_ResolvesPlanActions()
  {
    using ServiceProvider services = Build();
    Func<ICapabilityRegistry> surface = services.GetRequiredService<Func<ICapabilityRegistry>>();
    Assert.True(surface().Resolve("plan.create").IsSuccess);
    Assert.True(surface().Resolve("plan.start").IsSuccess);
    Assert.True(surface().Resolve("plan.set-status").IsSuccess);
  }
}
