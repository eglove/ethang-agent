using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using Lucide.Avalonia;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop.Tests;

/// <summary>The start control: it lives in the empty Agents view, one click starts one agent in
///     the bound workspace, and the click really reaches the shell's launch.
///     <para>THE VISUAL TREE IS THE ASSERTION, not the view-model. The defect this covers is a
///     missing SURFACE - a launch path with no control to reach it - so a view-model test alone
///     would be green while no button existed to click. Each test here hosts the real
///     <see cref="MainWindow"/> in a headless window and drives the control the way a user does.
///     </para>
///     <para>THE CLICK IS A REAL POINTER CLICK: raising Button.ClickEvent directly bypasses
///     hit-testing, so it passes even when the control is covered, clipped, or zero-sized.
///     </para></summary>
[Trait("Category", "Process")]
public class AddAgentControlTests
{
  /// <summary>The control renders on a window holding no agent, laid out inside the window so a
  ///     pointer click reaches it.</summary>
  [AvaloniaFact]
  public void TheStartControl_IsReachable_WithNoAgentOpen()
  {
    Shell shell = new();
    Window window = shell.Show(width: 900, height: 600);

    Button add = AddButton(window);
    Assert.True(add.IsEffectivelyVisible, "the start control must render on an empty window");
    Assert.True(add.IsEffectivelyEnabled, "the start control must be clickable on an empty window");
    Point? center = add.TranslatePoint(new Point(add.Bounds.Width / 2, add.Bounds.Height / 2), window);
    Assert.True(center is not null, "the start control must be laid out inside the window");
    Assert.True(window.Bounds.Contains(center.Value),
        $"the start control at {center.Value} must sit inside the window, not off its edge");
    window.Close();
  }

  /// <summary>Clicking the control appends EXACTLY ONE agent card, idle, and the click path is
  ///     what produced it, not a direct call.
  ///     <para>COUNTED FROM THE VISUAL TREE: the collection can hold a card while the grid
  ///     renders none, which is the failure mode this file exists for.</para></summary>
  [AvaloniaFact]
  public void ClickingStart_AppendsOneIdleAgentCell()
  {
    Shell shell = new();
    Window window = shell.Show(width: 1200, height: 800);
    Assert.Empty(shell.ViewModel.Tabs);
    Assert.Empty(RenderedFrames(window));

    ClickAdd(window);
    PumpUntil(() => shell.ViewModel.Tabs.Count == 1 && shell.ViewModel.Tabs[0].Cells.Count == 1);
    Dispatcher.UIThread.RunJobs();

    AgentTabViewModel grid = Assert.Single(shell.ViewModel.Tabs);
    AgentCellViewModel added = Assert.Single(grid.Cells);
    _ = Assert.Single(RenderedFrames(window));
    Assert.False(added.IsFinished, "a hand-added agent starts live, not as a finished card");
    Assert.False(added.IsStreaming, "a hand-added agent is idle until the user types");
    Assert.Equal(grid.WorkspaceRoot, added.ViewModel.WorkspaceRoot);
    window.Close();
  }

  /// <summary>An open agent leaves no start control on screen, and the strip carries none: with
  ///     an agent open, another one is started from that agent's own input.</summary>
  [AvaloniaFact]
  public async Task TheStartControl_IsHidden_OnceAnAgentIsOpen()
  {
    Shell shell = new();
    _ = await shell.ViewModel.AddAgentInWorkspaceAsync().ConfigureAwait(true);
    Window window = shell.Show(width: 1200, height: 800);

    Assert.False(AddButton(window).IsEffectivelyVisible,
        "an open agent leaves no start control on screen");
    Border strip = window.GetControl<Border>("WorkspaceStrip");
    Assert.DoesNotContain(strip.GetVisualDescendants().OfType<Button>(),
        button => button.Name == "AddAgentButton");
    window.Close();
  }

  /// <summary>The click starts nothing by itself: no prompt is submitted, so the new agent's
  ///     transcript holds no user turn and its status shows no running turn.</summary>
  [AvaloniaFact]
  public void TheAddedAgent_StartsNoTurn()
  {
    Shell shell = new();
    Window window = shell.Show(width: 1200, height: 800);

    ClickAdd(window);
    PumpUntil(() => shell.ViewModel.Tabs.Count == 1 && shell.ViewModel.Tabs[0].Cells.Count == 1);

    AgentTabViewModel grid = Assert.Single(shell.ViewModel.Tabs);
    AgentSessionViewModel added = grid.Cells[^1].ViewModel;
    Assert.Empty(added.Transcript.Entries.OfType<UserMessageEntry>());
    Assert.False(added.IsBusy, "a hand-added agent must not be running a turn");
    Assert.Equal(0, shell.TurnsRun);
    window.Close();
  }

  /// <summary>Closing the last card brings the empty view back with its start control, and the
  ///     control starts an agent on a tab that holds NO live card: the tab still knows its
  ///     workspace and its provider, and that is all a launch needs.</summary>
  [AvaloniaFact]
  public async Task TheStartControl_Returns_WhenTheLastCardIsClosed()
  {
    Shell shell = new();
    _ = await shell.ViewModel.AddAgentInWorkspaceAsync().ConfigureAwait(true);
    AgentTabViewModel grid = Assert.Single(shell.ViewModel.Tabs);
    Window window = shell.Show(width: 1200, height: 800);
    Assert.False(AddButton(window).IsEffectivelyVisible,
        "precondition: the start control is hidden while an agent is open");

    await shell.ViewModel.CloseCellAsync(grid.Cells[0]).ConfigureAwait(true);
    Dispatcher.UIThread.RunJobs();
    Assert.Empty(grid.Cells);
    Assert.Null(grid.LiveContainer);
    Assert.True(AddButton(window).IsEffectivelyVisible,
        "closing the last card brings the start control back");
    Assert.True(window.GetControl<StackPanel>("EmptyState").IsEffectivelyVisible,
        "the empty view is what the window shows once its last card is gone");

    ClickAdd(window);
    PumpUntil(() => grid.Cells.Count == 1);

    AgentCellViewModel added = Assert.Single(grid.Cells);
    Assert.Equal(grid.WorkspaceRoot, added.ViewModel.WorkspaceRoot);
    Assert.Null(shell.ViewModel.AddAgentNotice);
    window.Close();
  }

  /// <summary>A creation that fails renders a notice BESIDE THE CONTROL rather than doing
  ///     nothing visible: the click produced no card, so there is no transcript to carry the
  ///     reason.
  ///     <para>THE NOTICE MUST BE ABSENT BEFORE THE CLICK AND PRESENT AFTER IT, and that pair
  ///     is the assertion. A test that only reads the block after the failure is green through
  ///     a block that is ALWAYS visible.</para>
  ///     <para>THE BLOCK EXISTS IN THE TREE EVEN WHEN HIDDEN, which is why the visibility is
  ///     what is asserted rather than its presence.</para></summary>
  [AvaloniaFact]
  public void AFailedAdd_RendersAVisibleNotice()
  {
    Shell shell = new();
    Window window = shell.Show(width: 1200, height: 800);
    SelectableTextBlock notice = window.GetVisualDescendants().OfType<SelectableTextBlock>()
        .First(block => block.Name == "AddAgentNoticeText");
    Assert.False(notice.IsEffectivelyVisible, "a window with no refusal must render no notice");

    shell.FailLaunches = true;
    ClickAdd(window);
    PumpUntil(() => shell.ViewModel.HasAddAgentNotice);
    Dispatcher.UIThread.RunJobs();

    Assert.Empty(shell.ViewModel.Tabs);
    Assert.True(notice.IsEffectivelyVisible, "the refusal must render, not merely be assigned");
    Assert.Contains("SessionLaunchFailed", notice.Text, StringComparison.Ordinal);
    window.Close();
  }

  /// <summary>A later successful click clears the earlier refusal: a stale reason beside the
  ///     control it does not describe would read as that click's failure.</summary>
  [AvaloniaFact]
  public void ASuccessfulAdd_ClearsTheEarlierNotice()
  {
    Shell shell = new();
    Window window = shell.Show(width: 1200, height: 800);

    shell.FailLaunches = true;
    ClickAdd(window);
    PumpUntil(() => shell.ViewModel.HasAddAgentNotice);

    shell.FailLaunches = false;
    ClickAdd(window);
    PumpUntil(() => shell.ViewModel.Tabs.Count == 1);
    Dispatcher.UIThread.RunJobs();

    Assert.False(shell.ViewModel.HasAddAgentNotice,
        "a successful click must not leave the old refusal up");
    SelectableTextBlock notice = window.GetVisualDescendants().OfType<SelectableTextBlock>()
        .First(block => block.Name == "AddAgentNoticeText");
    Assert.False(notice.IsEffectivelyVisible, "the cleared refusal must not render");
    window.Close();
  }

  /// <summary>The control carries the plus icon and names the action, so the button reads as
  ///     what it does rather than as whatever character a font happens to supply.</summary>
  [AvaloniaFact]
  public void TheStartControl_Renders_The_Plus_Icon_And_Its_Label()
  {
    MainWindow window = new Shell().Show(width: 1200, height: 800);

    Button add = AddButton(window);
    LucideIcon icon = Assert.Single(add.GetVisualDescendants().OfType<LucideIcon>());
    Assert.Equal(LucideIconKind.Plus, icon.Kind);
    Assert.Contains(add.GetVisualDescendants().OfType<TextBlock>(),
        text => text.Text is not null && text.Text.Contains("Start an agent", StringComparison.Ordinal));
    window.Close();
  }

  /// <summary>Drives the control the way a user does: a real pointer press and release at its
  ///     own center, translated into window coordinates. A covered, clipped, or zero-sized
  ///     control receives nothing and the click lands elsewhere.</summary>
  /// <param name="window">The hosting window.</param>
  private static void ClickAdd(Window window)
  {
    Button add = AddButton(window);
    Assert.True(add.IsEffectivelyVisible, "the start control must be on screen before it is clicked");
    Point? center = add.TranslatePoint(new Point(add.Bounds.Width / 2, add.Bounds.Height / 2), window);
    Assert.True(center is not null, "the start control must be laid out inside the window");
    window.MouseDown(center.Value, MouseButton.Left);
    window.MouseUp(center.Value, MouseButton.Left);
    Dispatcher.UIThread.RunJobs();
  }

  /// <summary>The start control, found by its own name.
  ///     <para>THE BUTTON EXISTS IN THE TREE WHILE HIDDEN, so a lookup that throws when it is
  ///     absent would fail a test whose subject is its absence.</para></summary>
  /// <param name="window">The hosting window.</param>
  private static Button AddButton(Window window)
      => window.GetVisualDescendants().OfType<Button>().First(button => button.Name == "AddAgentButton");

  /// <summary>Every rendered cell frame, found by the template's own name.</summary>
  /// <param name="window">The hosting window.</param>
  private static List<Border> RenderedFrames(Window window)
      => [.. window.GetVisualDescendants().OfType<Border>().Where(border => border.Name == "CellFrame")];

  /// <summary>Pumps the dispatcher until a click's launch has landed. The launch builds a
  ///     session off the UI thread, so a single <c>RunJobs</c> would race it.</summary>
  /// <param name="condition">The outcome to wait for.</param>
  private static void PumpUntil(Func<bool> condition)
  {
    DateTimeOffset deadline = DateTimeOffset.UtcNow + TestCeiling.Value;
    while (!condition() && DateTimeOffset.UtcNow < deadline)
    {
      Dispatcher.UIThread.RunJobs();
      Thread.Sleep(5);
    }

    Dispatcher.UIThread.RunJobs();
    Assert.True(condition(), "the click path never completed.");
  }

  /// <summary>The shell under test: a session factory that answers every launch, so the click
  ///     path under test is the shell's own. <see cref="FailLaunches"/> turns every launch
  ///     into a typed refusal, which is what the notice path needs.</summary>
  private sealed class Shell
  {
    public FakeRootTurnChannel Host { get; } = new([], holdOpen: false);

    public MainViewModel ViewModel { get; }

    /// <summary>When true every launch is refused with SessionLaunchFailed.</summary>
    public bool FailLaunches { get; set; }

    public Shell()
      => ViewModel = new MainViewModel((root, provider) =>
          Task.FromResult(FailLaunches
              ? Result.Failure<AgentSession>(new DomainError("SessionLaunchFailed",
                  "the workspace could not be opened."))
              : Result.Success(Session(root, provider))),
          new MainViewModelOptions { WorkspaceRoot = @"C:\work\alpha" });

    /// <summary>Shows the real window over this shell, so the control and the grid are really
    ///     built.</summary>
    /// <param name="width">Window width.</param>
    /// <param name="height">Window height.</param>
    public MainWindow Show(double width, double height)
    {
      MainWindow window = new(ViewModel) { Width = width, Height = height };
      window.Show();
      Dispatcher.UIThread.RunJobs();
      return window;
    }

    private AgentSession Session(string root, string provider)
    {
      ServiceProvider services = new ServiceCollection()
          .AddSingleton<IAgentStore>(new TestFixtures.StubStore())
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
          ChildRuntime: new TestFixtures.StubAgentRuntime(),
          Preferences: null);
    }

    /// <summary>How many turns reached the wire: the start control must never fire one.
    ///     Counted at the HOST rather than at a runner, because a turn this shell starts
    ///     travels there.</summary>
    public int TurnsRun => Host.TurnsSent;
  }
}
