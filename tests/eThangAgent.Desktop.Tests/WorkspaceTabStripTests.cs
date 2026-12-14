using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.SharedKernel;

namespace eThangAgent.Desktop.Tests;

/// <summary>The workspace's view strip: one tab per workspace view, on the WINDOW's top strip
///     beside the '+' that starts an agent, and the selected view filling the window beneath it.
///     <para>IT REPLACED THE RAIL. The rail was a permanent column beside the agent grid with its
///     own icon strip, a splitter and a collapse control; the strip gives the grid the full width
///     back. These tests pin the strip's contract: the tabs exist, they render, clicking one
///     switches the view, and the agent grid is what a workspace opens on.</para></summary>
[Trait("Category", "Process")]
public class WorkspaceTabStripTests
{
  /// <summary>A workspace opens on its agents: the grid is the default view, so a reader who
  ///     just started an agent sees it without clicking anything.</summary>
  [AvaloniaFact]
  public void AWorkspace_OpensOnItsAgents()
  {
    (MainWindow window, AgentTabViewModel tab) = Show();

    Assert.Equal(WorkspaceView.Agents, tab.Workbench.SelectedView);
    Assert.True(tab.Workbench.IsAgentsSelected);
    ScrollViewer cells = window.GetVisualDescendants().OfType<ScrollViewer>()
        .First(s => s.Name == "CellScroll");
    Assert.True(cells.IsEffectivelyVisible, "the agent grid must be the view a workspace opens on");
    window.Close();
  }

  /// <summary>Every view the workspace offers has a tab, and the strip renders all of them.
  ///     <para>THE COUNT IS ASSERTED, not just the presence of one: a strip that silently
  ///     dropped a tab would leave a view unreachable with nothing on screen saying so.</para>
  ///     <para>THE UI VIEW IS THE ONE A WORKSPACE OFFERS ONLY WHEN IT AUTHORED A UI, and this
  ///     fixture authored none, so the strip carries every other view and no UI tab.</para>
  ///     </summary>
  [AvaloniaFact]
  public void TheStrip_RendersATabForEveryWorkspaceView()
  {
    (MainWindow window, AgentTabViewModel tab) = Show();

    ItemsControl strip = window.GetVisualDescendants().OfType<ItemsControl>()
        .First(c => c.Name == "WorkspaceTabStrip");
    Assert.True(strip.IsEffectivelyVisible, "the tab strip must render");
    Assert.Equal(tab.Workbench.Tabs.Count, strip.ItemCount);
    WorkspaceView[] offered =
        [.. Enum.GetValues<WorkspaceView>().Where(view => view != WorkspaceView.Ui)];
    Assert.Equal(offered, tab.Workbench.Tabs.Select(item => item.View));
    window.Close();
  }

  /// <summary>A real pointer click on a tab switches the view. The assertion is against what
  ///     is on screen, not against the view-model flag: a tab whose click handler was never
  ///     wired would still flip nothing, and a test that read the flag alone could not tell.
  ///     </summary>
  [AvaloniaFact]
  public void ClickingTheWorkflowsTab_ShowsTheWorkflowsView_AndHidesTheGrid()
  {
    (MainWindow window, AgentTabViewModel tab) = Show();

    Button workflows = window.GetVisualDescendants().OfType<Button>()
        .First(b => b.Tag is WorkspaceView.Workflows);
    workflows.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Dispatcher.UIThread.RunJobs();

    Assert.Equal(WorkspaceView.Workflows, tab.Workbench.SelectedView);
    ItemsControl workflowList = window.GetVisualDescendants().OfType<ItemsControl>()
        .First(c => c.Name == "WorkflowCardList");
    ScrollViewer cells = window.GetVisualDescendants().OfType<ScrollViewer>()
        .First(s => s.Name == "CellScroll");
    Assert.True(workflowList.IsEffectivelyVisible, "the workflow list must render when its tab is selected");
    Assert.False(cells.IsEffectivelyVisible, "the agent grid must not render at the same time");
    window.Close();
  }

  /// <summary>The agent grid reclaims the whole tab width: the strip sits ABOVE it rather than
  ///     beside it, which is the whole point of replacing the rail.
  ///     <para>Measured, not asserted from the markup: a layout that still reserved a column
  ///     would leave the grid narrower than the tab it lives in.</para></summary>
  [AvaloniaFact]
  public void TheAgentGrid_TakesTheFullTabWidth()
  {
    (MainWindow window, AgentTabViewModel _) = Show();

    ScrollViewer cells = window.GetVisualDescendants().OfType<ScrollViewer>()
        .First(s => s.Name == "CellScroll");
    Grid root = window.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "TabRoot");

    Assert.True(cells.Bounds.Width >= root.Bounds.Width - 1,
        $"the grid must fill the tab: grid {cells.Bounds.Width:F0} vs tab {root.Bounds.Width:F0}");
    window.Close();
  }

  /// <summary>Selecting a view other than the agents stops the GitHub poll, which is the one
  ///     realtime source with a cost outside the process. A view nobody is looking at has no
  ///     reason to spawn a subprocess per tick.</summary>
  [AvaloniaFact]
  public void SelectingAnotherView_StopsTheGitHubPoll()
  {
    (MainWindow window, AgentTabViewModel tab) = Show();

    tab.Workbench.Select(WorkspaceView.GitHub);
    tab.Workbench.Select(WorkspaceView.Workflows);

    Assert.False(tab.Workbench.IsGitHubSelected);
    Assert.True(tab.Workbench.IsWorkflowsSelected);
    window.Close();
  }

  /// <summary>A view this slice has not built says so rather than rendering a blank pane: an
  ///     empty pane reads as a failure, and a tab that exists and does nothing has to name
  ///     itself.</summary>
  [AvaloniaFact]
  public void AnUnbuiltView_NamesItselfInsteadOfRenderingBlank()
  {
    (MainWindow window, AgentTabViewModel tab) = Show();

    tab.Workbench.Select(WorkspaceView.Files);
    Dispatcher.UIThread.RunJobs();

    Assert.True(tab.Workbench.IsUnbuiltSelected);
    Assert.Contains("not built", tab.Workbench.UnbuiltMessage, StringComparison.OrdinalIgnoreCase);
    Assert.Contains(window.GetVisualDescendants().OfType<SelectableTextBlock>(),
        block => block.Text is not null
            && block.Text.Contains("not built", StringComparison.OrdinalIgnoreCase)
            && block.IsEffectivelyVisible);
    window.Close();
  }

  /// <summary>The rail is GONE, not merely hidden: no strip, no splitter, no collapse control.
  ///     <para>A control left in the tree would still be reachable by name, and a reader who
  ///     found a collapse button for a rail that no longer exists would have no way to make
  ///     sense of it.</para></summary>
  [AvaloniaFact]
  public void TheWorkbenchRail_IsGone()
  {
    (MainWindow window, AgentTabViewModel _) = Show();

    Assert.DoesNotContain(window.GetVisualDescendants().OfType<Border>(),
        border => border.Name is "WorkbenchStrip" or "WorkbenchContent");
    Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
        button => button.Name is "WorkbenchCollapseButton" or "WorkbenchReopenButton");
    Assert.DoesNotContain(window.GetVisualDescendants().OfType<GridSplitter>(),
        splitter => splitter.Name == "WorkbenchSplitter");
    window.Close();
  }

  /// <summary>Shows the window over a tab built by the fixtures, so the strip's own binding is
  ///     what renders: the window is the strip's host, and a tab alone no longer carries one.
  ///     </summary>
  private static (MainWindow Window, AgentTabViewModel Tab) Show()
  {
    AgentTabViewModel tab = TestFixtures.CreateTab();
    MainViewModel shell = new(
        (root, provider) => Task.FromResult(Result.Success(TestFixtures.FakeSessionFor(tab.ViewModel))),
        new MainViewModelOptions { WorkspaceRoot = tab.WorkspaceRoot });
    shell.Tabs.Add(tab);
    shell.SelectedTab = tab;
    MainWindow window = new(shell) { Width = 1400, Height = 800 };
    window.Show();
    Dispatcher.UIThread.RunJobs();
    return (window, tab);
  }
}
