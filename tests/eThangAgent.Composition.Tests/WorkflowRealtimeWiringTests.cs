using eThangAgent.AgentDomain;
using eThangAgent.ModelDomain;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition.Tests;

/// <summary>The workbench's workflow view is event-driven, and the two registrations it depends on
///     are asserted here.
///     <list type="number">
///     <item>the cross-process change signal must be REGISTERED, or the view's poller never
///     starts (MainViewModel resolves it with GetService and gets null);</item>
///     <item>the change publisher is wired as the runner's own decoration, so resolving the
///     runner is what proves the subscription exists.</item>
///     </list>
///     <para>THE PUBLISH BEHAVIOUR IS ASSERTED ELSEWHERE. This class holds the wiring: a
///     registration that is missing is invisible until a view silently stops updating, which is
///     the defect these two assertions exist to make loud.</para></summary>
[Trait("Category", "Process")]
public class WorkflowRealtimeWiringTests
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
  public void Container_WiresTheChangePublisherOntoTheRunner()
  {
    // The publisher decorates the graph runner, so resolving the runner is what constructs it.
    using ServiceProvider services = Build();

    Assert.NotNull(services.GetService<WorkflowChangePublisher>());
    Assert.NotNull(services.GetService<WorkflowDomain.IWorkflowGraphRunner>());
  }
}
