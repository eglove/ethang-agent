using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.StateDomain;
using eThangAgent.Transport.ACL;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop.Tests;

/// <summary>The Running Agents view, asserted against the real rendered windows: the rail's
///     indicator opens it, it lists every live agent, and each row's acts reach the shell.
///     <para>PROCESS TIER: the suite drives a real Avalonia UI thread.</para></summary>
[Trait("Category", "Process")]
public sealed class RunningAgentsWindowTests
{
  private sealed class Shell
  {
    public FakeRootTurnChannel Host { get; }

    public MainViewModel ViewModel { get; }

    public Shell()
    {
      Host = new FakeRootTurnChannel([], holdOpen: true);
      ViewModel = new MainViewModel((root, provider) =>
          Task.FromResult(Result.Success(Session(root, provider))),
          new MainViewModelOptions { WorkspaceRoot = @"C:\work\alpha" });
    }

    public MainWindow Show()
    {
      MainWindow window = new(ViewModel) { Width = 1000, Height = 700 };
      window.Show();
      Dispatcher.UIThread.RunJobs();
      return window;
    }

    private AgentSession Session(string root, string provider)
    {
      ServiceProvider services = new ServiceCollection()
          .AddSingleton<IAgentStore>(new TestFixtures.StubStore())
          .AddSingleton<IWorkspaceContext>(new FixedWorkspaceContext("ws-alpha", root))
          .AddSingleton<IRootTurnChannel>(Host)
          .BuildServiceProvider();
      return new AgentSession(
          services,
          AgentId.NewId(),
          new Conversation(),
          Handler: null!,
          Lifecycle: new RootSessionLifecycle(new TestFixtures.StubStore()),
          Model: ModelConfig.Create("test/model", 128, 0.1f, 8192).Value!,
          WorkspaceRoot: root,
          ProviderName: provider,
          Inbox: new BoundedAgentMailbox(),
          ChildRuntime: new TestFixtures.StubAgentRuntime());
    }
  }

  /// <summary>Launches one background agent from the caller's cell and returns its id.</summary>
  private static async Task<AgentId> LaunchBackgroundAsync(Shell shell, AgentTabViewModel tab,
      AgentCellViewModel caller, string label)
  {
    await shell.ViewModel.HandleSessionRequestAsync(tab,
        new SessionRequestPayload("req-" + Guid.NewGuid().ToString("N"), "audit the retry path")
        {
          WorkspaceId = tab.WorkspaceId,
          Placement = SessionRequestPlacements.Background,
          Label = label,
        },
        caller.RootId).ConfigureAwait(true);
    (string _, string? sessionId, string? errorCode, string? _) =
        Assert.Single(shell.Host.SessionResponses);
    Assert.Null(errorCode);
    return new AgentId(Guid.Parse(sessionId!));
  }

  [AvaloniaFact]
  public async Task TheIndicator_OpensTheRunningAgentsWindow_ListingEveryLiveAgent()
  {
    Shell shell = new();
    _ = await shell.ViewModel.AddAgentInWorkspaceAsync().ConfigureAwait(true);
    AgentTabViewModel tab = Assert.Single(shell.ViewModel.Tabs);
    AgentCellViewModel caller = Assert.Single(tab.Cells);
    _ = await LaunchBackgroundAsync(shell, tab, caller, "auditor").ConfigureAwait(true);
    MainWindow window = shell.Show();
    try
    {
      Button indicator = window.GetVisualDescendants().OfType<Button>()
          .First(button => button.Name == "ActivityIndicator");
      Assert.NotNull(indicator.Command);

      indicator.Command.Execute(null);
      Dispatcher.UIThread.RunJobs();

      RunningAgentsWindow view = Assert.IsType<RunningAgentsWindow>(
          Assert.Single(window.OwnedWindows));
      RunningAgentsViewModel list = Assert.IsType<RunningAgentsViewModel>(view.DataContext);
      Assert.Equal(2, list.Agents.Count);
      RunningAgentRow background = list.Agents.Single(row => row.Title == "auditor");
      Assert.False(background.InCell);
      Assert.True(background.CanOpenInCell);
      Assert.False(background.CanMoveToBackground);
      Assert.True(background.CanStop);
      RunningAgentRow cell = list.Agents.Single(row => row.Id == caller.RootId);
      Assert.True(cell.InCell);
      Assert.False(cell.CanOpenInCell);
      Assert.True(cell.CanMoveToBackground);

      // The list renders the rows it holds.
      ItemsControl rendered = view.GetVisualDescendants().OfType<ItemsControl>()
          .First(control => control.Name == "AgentList");
      Assert.Equal(2, rendered.ItemCount);

      view.Close();
    }
    finally
    {
      window.Close();
    }
  }

  [AvaloniaFact]
  public async Task TheRowsActs_OpenInCell_MoveToBackground_AndStop()
  {
    Shell shell = new();
    _ = await shell.ViewModel.AddAgentInWorkspaceAsync().ConfigureAwait(true);
    AgentTabViewModel tab = Assert.Single(shell.ViewModel.Tabs);
    AgentCellViewModel caller = Assert.Single(tab.Cells);
    AgentId backgroundId = await LaunchBackgroundAsync(shell, tab, caller, "auditor")
        .ConfigureAwait(true);
    using RunningAgentsViewModel list = new(shell.ViewModel);

    RunningAgentRow background = list.Agents.Single(row => row.Id == backgroundId);
    await background.OpenInCellCommand.ExecuteAsync(null).ConfigureAwait(true);
    Dispatcher.UIThread.RunJobs();

    AgentCellViewModel opened = tab.FindCell(backgroundId)!;
    Assert.NotNull(opened);
    Assert.Equal("auditor", opened.Title);
    RunningAgentRow nowCell = list.Agents.Single(row => row.Id == backgroundId);
    Assert.True(nowCell.InCell);

    nowCell.MoveToBackgroundCommand.Execute(null);
    Dispatcher.UIThread.RunJobs();

    Assert.Null(tab.FindCell(backgroundId));
    Assert.NotNull(tab.FindDetachedViewModel(backgroundId));
    RunningAgentRow nowBackground = list.Agents.Single(row => row.Id == backgroundId);
    Assert.False(nowBackground.InCell);

    nowBackground.StopCommand.Execute(null);
    AgentSessionViewModel stopped = tab.FindDetachedViewModel(backgroundId)!;
    await stopped.WaitForTurnAsync().ConfigureAwait(true);
    Dispatcher.UIThread.RunJobs();

    Assert.False(stopped.IsBusy);
  }
}
