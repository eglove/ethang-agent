using eThangAgent.AgentDomain;
using eThangAgent.ModelDomain;
using eThangAgent.PlanDomain;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition.Tests;

/// <summary>The workbench's Plans view is event-driven (issue #8), and the two registrations it
///     depends on are asserted here.
///     <list type="number">
///     <item>the cross-process change signal must be REGISTERED, or the view's poller never
///     starts (MainViewModel resolves it with GetService and gets null);</item>
///     <item>the change publisher is wired INSIDE the plan service's own factory, because DI is
///     lazy and nothing resolves the publisher by name - so resolving the service is what proves
///     the subscription exists.</item>
///     </list>
///     <para>THE PUBLISH BEHAVIOUR IS NOT ASSERTED HERE. The plan tables are dropped by V50, so a
///     test that writes a plan row cannot run against a migrated database; what survives is the
///     wiring these two registrations provide, which is what this class holds.</para></summary>
[Trait("Category", "Process")]
public class PlanRealtimeWiringTests
{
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
  public void Container_RegistersTheChangeSignal()
  {
    // Without this registration MainViewModel's GetService<IChangeSignal>() returns null, the
    // view skips its poller, and NOTHING re-reads the table until the user switches views.
    using ServiceProvider services = Build();

    IChangeSignal? signal = services.GetService<IChangeSignal>();

    Assert.NotNull(signal);
  }

  [Fact]
  public void Container_WiresTheChangePublisherOntoTheService()
  {
    // The bridge is built inside the service's own factory, so constructing the service is
    // what constructs the subscription.
    using ServiceProvider services = Build();

    Assert.NotNull(services.GetService<PlanService>());
  }
}
