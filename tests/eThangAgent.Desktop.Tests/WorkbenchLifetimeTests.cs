using eThangAgent.Composition;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.WorkflowDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop.Tests;

/// <summary>The window's workbench is the one the SELECTED tab owns, and it is alive: a tab
///     that closes takes only its own workbench with it.
///     <para>THE SYMPTOM THESE GUARD: a window left holding a DISPOSED workbench renders every
///     harness tab at its constructor default - 'no workflows', 'no ledgers', an empty git
///     pane - and never updates again until the app restarts, because every refresh returns
///     early once the view is disposed.</para></summary>
public class WorkbenchLifetimeTests
{
  private static MainViewModel CreateShell()
  {
    static Task<Result<AgentSession>> create(string root, string provider) =>
        Task.FromResult(Result.Success(Session(root, provider)));
    return new MainViewModel(create, new MainViewModelOptions
    {
      WorkspaceRoot = @"C:\work\alpha",
      UiMarshal = action => action(),
    });
  }

  /// <summary>A session whose container answers the Workflows view with one seeded
  ///     definition, so a live view renders a card and a disposed one renders nothing.</summary>
  private static AgentSession Session(string root, string provider)
  {
    TestFixtures.FakeWorkflowStore workflows = new();
    workflows.Seed(
        WorkflowDefinition.New("demo", "var x = 1;", null, null, null, DateTimeOffset.UtcNow),
        []);
    ServiceProvider services = new ServiceCollection()
        .AddSingleton(new TestFixtures.StubStore())
        .AddSingleton<IWorkflowStore>(workflows)
        .BuildServiceProvider();
    return new AgentSession(
        services,
        AgentDomain.AgentId.NewId(),
        new ConversationDomain.Conversation(),
        Handler: null!,
        Lifecycle: new RootSessionLifecycle(new TestFixtures.StubStore()),
        Model: ModelConfig.Create("test/model", 128, 0.1f, 8192).Value!,
        WorkspaceRoot: root,
        ProviderName: provider,
        Inbox: new AgentDomain.BoundedAgentMailbox(),
        ChildRuntime: new TestFixtures.StubAgentRuntime(),
        Preferences: null);
  }

  [Fact]
  public async Task Closing_A_Tab_Leaves_The_Window_On_A_Live_Workbench()
  {
    MainViewModel vm = CreateShell();
    _ = await vm.OpenAgentAsync(@"C:\work\alpha", "openrouter");
    AgentTabViewModel second = (await vm.OpenAgentAsync(@"C:\work\alpha", "local")).Value!;
    Assert.Equal(2, vm.Tabs.Count);

    await vm.CloseTabAsync(second);

    AgentTabViewModel remaining = Assert.Single(vm.Tabs);
    Assert.Same(remaining.Workbench, vm.Workbench);
    await vm.Workbench!.Workflows.RefreshAsync(CancellationToken.None)
        .WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken);
    Assert.NotEmpty(vm.Workbench.Workflows.Workflows);
  }

  [Fact]
  public async Task Selecting_A_Tab_Shows_That_Tabs_Workbench()
  {
    MainViewModel vm = CreateShell();
    AgentTabViewModel first = (await vm.OpenAgentAsync(@"C:\work\alpha", "openrouter")).Value!;
    _ = await vm.OpenAgentAsync(@"C:\work\alpha", "local");

    vm.SelectedTab = first;

    Assert.Same(first.Workbench, vm.Workbench);
  }
}
