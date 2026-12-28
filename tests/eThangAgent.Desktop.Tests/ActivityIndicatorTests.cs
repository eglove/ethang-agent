using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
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
using eThangAgent.WorkflowDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop.Tests;

/// <summary>The rail's progress indicator, asserted against the real rendered window: it sits
///     above the close-workspace entry, it rests still with nothing running, and the shell's
///     own counts light it.
///     <para>PROCESS TIER: the suite drives a real Avalonia UI thread.</para></summary>
[Trait("Category", "Process")]
public sealed class ActivityIndicatorTests
{
  /// <summary>The indicator is in the rail above close-workspace, and with nothing running it
  ///     carries no running class and says so on hover.</summary>
  [AvaloniaFact]
  public void TheIndicator_SitsAboveCloseWorkspace_AndRestsStill()
  {
    Shell shell = new();
    Window window = shell.Show();
    try
    {
      Control indicator = Indicator(window);
      Button close = window.GetVisualDescendants().OfType<Button>()
          .First(button => button.Name == "CloseWorkspaceMenuItem");
      Assert.True(indicator.IsEffectivelyVisible, "a bound workspace shows the indicator");

      Point at = indicator.TranslatePoint(default, window)
          ?? throw new InvalidOperationException("the indicator is not in the visual tree");
      Point closeAt = close.TranslatePoint(default, window)
          ?? throw new InvalidOperationException("close-workspace is not in the visual tree");
      Assert.True(at.Y < closeAt.Y,
          $"the indicator must sit above close-workspace: {at.Y:F0} vs {closeAt.Y:F0}");

      ActivityRing ring = Ring(window);
      Assert.False(ring.Classes.Contains("running"), "nothing is running, so the ring rests");
      Assert.False(ring.AgentsActive);
      Assert.False(ring.WorkflowsActive);
      Assert.Equal("Nothing running in this workspace", ToolTip.GetTip(indicator) as string);
    }
    finally
    {
      window.Close();
    }
  }

  /// <summary>A session mid-turn lights the agents' arc and turns the ring; the turn ending
  ///     puts it out again.</summary>
  [AvaloniaFact]
  public async Task ABusyAgent_LightsTheRing_AndIdlingPutsItOut()
  {
    Shell shell = new();
    _ = await shell.ViewModel.AddAgentInWorkspaceAsync().ConfigureAwait(true);
    Window window = shell.Show();
    try
    {
      AgentCellViewModel cell = Assert.Single(Assert.Single(shell.ViewModel.Tabs).Cells);
      Control indicator = Indicator(window);
      ActivityRing ring = Ring(window);

      cell.ViewModel.IsBusy = true;
      Dispatcher.UIThread.RunJobs();

      Assert.True(ring.Classes.Contains("running"), "a busy agent turns the ring");
      Assert.True(ring.AgentsActive, "a busy agent draws the agents' arc");
      Assert.False(ring.WorkflowsActive);
      Assert.Equal("1 agent running", ToolTip.GetTip(indicator) as string);

      cell.ViewModel.IsBusy = false;
      Dispatcher.UIThread.RunJobs();

      Assert.False(ring.Classes.Contains("running"), "an idle agent leaves the ring at rest");
      Assert.Equal("Nothing running in this workspace", ToolTip.GetTip(indicator) as string);
    }
    finally
    {
      window.Close();
    }
  }

  /// <summary>A workflow run this process is driving lights the workflows' arc: the shell asks
  ///     the containers it holds, and the answer reaches the rail.</summary>
  [AvaloniaFact]
  public async Task ADrivenWorkflowRun_LightsTheWorkflowArc()
  {
    Shell shell = new();
    _ = await shell.ViewModel.AddAgentInWorkspaceAsync().ConfigureAwait(true);
    Window window = shell.Show();
    try
    {
      Control indicator = Indicator(window);
      ActivityRing ring = Ring(window);

      shell.Liveness.Runs = [7];
      shell.ViewModel.Activity.Refresh();
      Dispatcher.UIThread.RunJobs();

      Assert.True(ring.Classes.Contains("running"), "a driven run turns the ring");
      Assert.True(ring.WorkflowsActive, "a driven run draws the workflows' arc");
      Assert.False(ring.AgentsActive);
      Assert.Equal("1 workflow running", ToolTip.GetTip(indicator) as string);

      shell.Liveness.Runs = [];
      shell.ViewModel.Activity.Refresh();
      Dispatcher.UIThread.RunJobs();

      Assert.False(ring.Classes.Contains("running"), "a settled run leaves the ring at rest");
    }
    finally
    {
      window.Close();
    }
  }

  /// <summary>A BACKGROUND AGENT A MODEL LAUNCHED lights the ring: it has no cell of its own,
  ///     and the rail must still show that something is working in this workspace.</summary>
  [AvaloniaFact]
  public async Task AModelLaunchedBackgroundAgent_LightsTheRing()
  {
    Shell shell = new(holdOpen: true);
    _ = await shell.ViewModel.AddAgentInWorkspaceAsync().ConfigureAwait(true);
    AgentTabViewModel tab = Assert.Single(shell.ViewModel.Tabs);
    AgentCellViewModel caller = Assert.Single(tab.Cells);
    Window window = shell.Show();
    try
    {
      Control indicator = Indicator(window);
      ActivityRing ring = Ring(window);

      await shell.ViewModel.HandleSessionRequestAsync(tab,
          new SessionRequestPayload("req-bg", "audit the retry path")
          {
            WorkspaceId = tab.WorkspaceId,
            Placement = SessionRequestPlacements.Background,
          },
          caller.RootId).ConfigureAwait(true);
      Dispatcher.UIThread.RunJobs();

      Assert.True(ring.Classes.Contains("running"), "a background agent must turn the ring");
      Assert.True(ring.AgentsActive, "a background agent draws the agents' arc");
      Assert.Equal("1 agent running", ToolTip.GetTip(indicator) as string);

      // The background agent's turn ends: the ring rests again.
      AgentSessionViewModel background = Assert.Single(tab.DetachedSessions());
      background.RequestStop();
      await background.WaitForTurnAsync().ConfigureAwait(true);
      Dispatcher.UIThread.RunJobs();

      Assert.False(ring.Classes.Contains("running"), "a settled background agent leaves the ring at rest");
      Assert.Equal("Nothing running in this workspace", ToolTip.GetTip(indicator) as string);
    }
    finally
    {
      window.Close();
    }
  }
  /// <summary>A read that lands after a container was disposed answers 'no run' rather than
  ///     faulting: a refresh queued before a teardown runs after it, and the container it
  ///     walks is gone.</summary>
  [AvaloniaFact]
  public async Task ARefreshAfterAContainerWasDisposed_DoesNotFault()
  {
    Shell shell = new();
    _ = await shell.ViewModel.AddAgentInWorkspaceAsync().ConfigureAwait(true);
    Window window = shell.Show();
    try
    {
      shell.DisposeContainers();
      shell.ViewModel.Activity.Refresh();
      Dispatcher.UIThread.RunJobs();

      Assert.False(shell.ViewModel.Activity.IsRunning);
      Assert.Equal("Nothing running in this workspace",
          ToolTip.GetTip(Indicator(window)) as string);
    }
    finally
    {
      window.Close();
    }
  }

  /// <summary>The pointer over the indicator's tile must land on it: the tooltip service looks
  ///     for a tip on what the pointer hit and walks up from there, so a tile that paints
  ///     nothing is a tile whose tooltip can never open.</summary>
  [AvaloniaFact]
  public void ThePointerOverTheIndicator_LandsOnIt()
  {
    Shell shell = new();
    Window window = shell.Show();
    try
    {
      Control indicator = Indicator(window);
      AvaloniaHeadlessPlatform.ForceRenderTimerTick();

      Visual? hit = window.GetVisualsAt(CenterOf(indicator, window)).FirstOrDefault();
      Assert.True(hit == indicator || (hit is not null && indicator.IsVisualAncestorOf(hit)),
          $"the pointer over the indicator must hit it or its ring, but it hit "
          + $"{hit?.GetType().Name ?? "nothing"} ({hit?.Name ?? "unnamed"})");
    }
    finally
    {
      window.Close();
    }
  }

  /// <summary>Hovering the indicator opens its tooltip, so the reading is reachable with the
  ///     mouse and not only in the view model.</summary>
  [AvaloniaFact]
  public void HoveringTheIndicator_OpensItsTooltip()
  {
    Shell shell = new();
    Window window = shell.Show();
    try
    {
      Control indicator = Indicator(window);
      ToolTip.SetShowDelay(indicator, 0);
      AvaloniaHeadlessPlatform.ForceRenderTimerTick();

      window.MouseMove(CenterOf(indicator, window));
      Dispatcher.UIThread.RunJobs();

      Assert.True(ToolTip.GetIsOpen(indicator), "hovering the indicator must open its tooltip");
      Assert.Equal("Nothing running in this workspace", ToolTip.GetTip(indicator) as string);
    }
    finally
    {
      window.Close();
    }
  }

  /// <summary>The centre of a control, in the window's coordinates.</summary>
  /// <param name="control">The control to locate.</param>
  /// <param name="window">The hosting window.</param>
  private static Point CenterOf(Control control, Window window)
      => control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)
          ?? throw new InvalidOperationException("the control is not in the visual tree");

  /// <summary>The indicator's own button, found by its name.</summary>
  /// <param name="window">The hosting window.</param>
  private static Control Indicator(Window window)
      => window.GetVisualDescendants().OfType<Control>()
          .First(control => control.Name == "ActivityIndicator");

  /// <summary>The ring itself, found by its name.</summary>
  /// <param name="window">The hosting window.</param>
  private static ActivityRing Ring(Window window)
      => window.GetVisualDescendants().OfType<ActivityRing>()
          .First(ring => ring.Name == "ActivityRing");

  /// <summary>The shell under test: a session factory that answers every launch, over a
  ///     liveness answer the test sets.</summary>
  private sealed class Shell
  {
    public FakeRootTurnChannel Host { get; }

    public LivenessAnswer Liveness { get; } = new();

    public MainViewModel ViewModel { get; }

    /// <summary>Every session container this shell built, so a test can tear one down.
    ///     </summary>
    private readonly List<ServiceProvider> _containers = [];

    public Shell(bool holdOpen = false)
    {
      Host = new FakeRootTurnChannel([], holdOpen);
      ViewModel = new MainViewModel((root, provider) =>
          Task.FromResult(Result.Success(Session(root, provider))),
          new MainViewModelOptions { WorkspaceRoot = @"C:\work\alpha" });
    }

    /// <summary>Disposes every session container, leaving the cells that name them.</summary>
    public void DisposeContainers()
    {
      foreach (ServiceProvider container in _containers)
      {
        container.Dispose();
      }
    }

    /// <summary>Shows the real window over this shell.</summary>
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
          .AddSingleton<IWorkflowRunLiveness>(Liveness)
          .BuildServiceProvider();
      _containers.Add(services);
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
          ChildRuntime: new TestFixtures.StubAgentRuntime(),
          Preferences: null);
    }
  }

  /// <summary>Liveness the test states: the runs this process is driving, and nothing else.
  ///     </summary>
  private sealed class LivenessAnswer : IWorkflowRunLiveness
  {
    /// <summary>The runs the container reports as driven.</summary>
    public IReadOnlyCollection<int> Runs { get; set; } = [];

    public bool IsBeingDriven(int runId) => Runs.Contains(runId);

    public IReadOnlyCollection<int> DrivenRunIds() => Runs;
  }
}
