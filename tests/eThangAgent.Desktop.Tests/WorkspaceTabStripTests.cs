using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.DependencyInjection;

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
    (MainWindow window, MainViewModel shell, AgentTabViewModel _) = Show();

    Assert.Equal(WorkspaceView.Agents, shell.Workbench!.SelectedView);
    Assert.True(shell.Workbench.IsAgentsSelected);
    ScrollViewer cells = window.GetVisualDescendants().OfType<ScrollViewer>()
        .First(s => s.Name == "CellScroll");
    Assert.True(cells.IsEffectivelyVisible, "the agent grid must be the view a workspace opens on");
    window.Close();
  }

  /// <summary>Every view the workspace offers has a tab, and the strip renders all of them.
  ///     <para>THE COUNT IS ASSERTED, not just the presence of one: a strip that silently
  ///     dropped a tab would leave a view unreachable with nothing on screen saying so.</para>
  ///     <para>THE UI TAB IS ALWAYS THERE, first in the strip: this fixture authored no UI, so
  ///     that tab shows its placeholder page rather than being absent.</para>
  ///     </summary>
  [AvaloniaFact]
  public void TheStrip_RendersATabForEveryWorkspaceView()
  {
    (MainWindow window, MainViewModel shell, AgentTabViewModel _) = Show();

    ItemsControl strip = window.GetVisualDescendants().OfType<ItemsControl>()
        .First(c => c.Name == "WorkspaceTabStrip");
    Assert.True(strip.IsEffectivelyVisible, "the tab strip must render");
    Assert.Equal(shell.Workbench!.Tabs.Count, strip.ItemCount);
    WorkspaceView[] offered = [.. Enum.GetValues<WorkspaceView>()];
    Assert.Equal(offered, shell.Workbench.Tabs.Select(item => item.View));
    window.Close();
  }

  /// <summary>The UI tab opens the placeholder page when the workspace authored no UI: the page
  ///     says what the tab is for and names the skill that carries the contract, so the tab
  ///     reads as empty rather than broken.</summary>
  [AvaloniaFact]
  public void ClickingTheUiTab_WithNoWorkspaceUi_ShowsThePlaceholder()
  {
    (MainWindow window, MainViewModel shell, AgentTabViewModel _) = Show();

    Button ui = window.GetVisualDescendants().OfType<Button>()
        .First(b => b.Tag is WorkspaceView.Ui);
    ui.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Dispatcher.UIThread.RunJobs();

    Assert.Equal(WorkspaceView.Ui, shell.Workbench!.SelectedView);
    Border placeholder = window.GetVisualDescendants().OfType<Border>()
        .First(b => b.Name == "UiPlaceholder");
    Assert.True(placeholder.IsEffectivelyVisible,
        "the UI tab must show the placeholder page when the workspace authored no UI");
    Assert.Contains(placeholder.GetVisualDescendants().OfType<TextBlock>(),
        text => text.Text?.Contains("workspace-ui", StringComparison.Ordinal) == true);
    window.Close();
  }

  /// <summary>A real pointer click on a tab switches the view. The assertion is against what
  ///     is on screen, not against the view-model flag: a tab whose click handler was never
  ///     wired would still flip nothing, and a test that read the flag alone could not tell.
  ///     </summary>
  [AvaloniaFact]
  public void ClickingTheWorkflowsTab_ShowsTheWorkflowsView_AndHidesTheGrid()
  {
    (MainWindow window, MainViewModel shell, AgentTabViewModel _) = Show();

    Button workflows = window.GetVisualDescendants().OfType<Button>()
        .First(b => b.Tag is WorkspaceView.Workflows);
    workflows.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Dispatcher.UIThread.RunJobs();

    Assert.Equal(WorkspaceView.Workflows, shell.Workbench!.SelectedView);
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
    (MainWindow window, _, _) = Show();

    ScrollViewer cells = window.GetVisualDescendants().OfType<ScrollViewer>()
        .First(s => s.Name == "CellScroll");
    Grid root = window.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "TabRoot");

    Assert.True(cells.Bounds.Width >= root.Bounds.Width - 1,
        $"the grid must fill the tab: grid {cells.Bounds.Width:F0} vs tab {root.Bounds.Width:F0}");
    window.Close();
  }

  /// <summary>The Database tab opens the database pane and hides the agent grid: the pane the
  ///     strip's Database tab opens, never a blank one.</summary>
  [AvaloniaFact]
  public void ClickingTheDatabaseTab_ShowsTheDatabasePane_AndHidesTheGrid()
  {
    (MainWindow window, MainViewModel shell, AgentTabViewModel _) = Show();

    Button database = window.GetVisualDescendants().OfType<Button>()
        .First(b => b.Tag is WorkspaceView.Database);
    database.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Dispatcher.UIThread.RunJobs();

    Assert.Equal(WorkspaceView.Database, shell.Workbench!.SelectedView);
    Assert.True(shell.Workbench.IsDatabaseSelected);
    ItemsControl objects = window.GetVisualDescendants().OfType<ItemsControl>()
        .First(c => c.Name == "ObjectList");
    Assert.True(objects.IsEffectivelyVisible, "the object list must render when its tab is selected");
    ScrollViewer cells = window.GetVisualDescendants().OfType<ScrollViewer>()
        .First(s => s.Name == "CellScroll");
    Assert.False(cells.IsEffectivelyVisible, "the agent grid must not render at the same time");
    window.Close();
  }

  /// <summary>The Files tab opens the workspace's tree and hides the agent grid: the pane the
  ///     strip's Files tab opens, not a 'not built yet' sentence.</summary>
  [AvaloniaFact]
  public void ClickingTheFilesTab_ShowsTheFilesPane_AndHidesTheGrid()
  {
    (MainWindow window, MainViewModel shell, AgentTabViewModel _) = Show();

    Button files = window.GetVisualDescendants().OfType<Button>()
        .First(b => b.Tag is WorkspaceView.Files);
    files.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Dispatcher.UIThread.RunJobs();

    Assert.Equal(WorkspaceView.Files, shell.Workbench!.SelectedView);
    Assert.True(shell.Workbench.IsFilesSelected);
    ItemsControl tree = window.GetVisualDescendants().OfType<ItemsControl>()
        .First(c => c.Name == "FileTree");
    Assert.True(tree.IsEffectivelyVisible, "the file tree must render when its tab is selected");
    ScrollViewer cells = window.GetVisualDescendants().OfType<ScrollViewer>()
        .First(s => s.Name == "CellScroll");
    Assert.False(cells.IsEffectivelyVisible, "the agent grid must not render at the same time");
    window.Close();
  }

  /// <summary>The rail is GONE, not merely hidden: no strip, no splitter, no collapse control.
  ///     <para>A control left in the tree would still be reachable by name, and a reader who
  ///     found a collapse button for a rail that no longer exists would have no way to make
  ///     sense of it.</para></summary>
  [AvaloniaFact]
  public void TheWorkbenchRail_IsGone()
  {
    (MainWindow window, _, _) = Show();

    Assert.DoesNotContain(window.GetVisualDescendants().OfType<Border>(),
        border => border.Name is "WorkbenchStrip" or "WorkbenchContent");
    Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
        button => button.Name is "WorkbenchCollapseButton" or "WorkbenchReopenButton");
    Assert.DoesNotContain(window.GetVisualDescendants().OfType<GridSplitter>(),
        splitter => splitter.Name == "WorkbenchSplitter");
    window.Close();
  }

  /// <summary>THE FILES VIEW READS BEFORE ANY AGENT EXISTS: the workspace's own container answers
  ///     the file seams, so a workspace with no session open shows a file's text rather than a
  ///     sentence about unavailable services.</summary>
  [Fact]
  public async Task TheFilesView_ReadsAFile_WithNoAgentOpen()
  {
    string root = Path.Combine(TestTempRoot.Root, "ethang-noagent-" + Guid.NewGuid().ToString("N"));
    _ = Directory.CreateDirectory(root);
    try
    {
      await File.WriteAllTextAsync(
          Path.Combine(root, "notes.txt"),
          "hello from the workspace",
          TestContext.Current.CancellationToken);
      using TestAppDatabase db = TestAppDatabase.Create();
      WorkspaceServices workspace = WorkspaceComposition.CreateWorkspace(
          new AgentSettings(
              new OpenRouterSettings(null, new Uri("https://openrouter.test")),
              new AgentRunOptions(null, 2)),
          root,
          db.Database);
      await using (workspace)
      {
        IServiceProvider services = workspace.Provider;
        // CA2000: ownership of the viewer transfers to the Files view, which disposes it.
#pragma warning disable CA2000 // Ownership is transferred to the Files view, which disposes the viewer.
        FilesViewViewModel files = new(
            root,
            new FileViewerViewModel(root, services.GetService<IFileSystemAccess>()),
            services.GetService<IFileSearchAccess>(),
            services.GetService<IContentSearchAccess>(),
            marshal: render => render());
#pragma warning restore CA2000

        await files.RefreshAsync(TestContext.Current.CancellationToken);
        FileTreeRowViewModel row = files.Rows.Single(candidate => candidate.Name == "notes.txt");
        await files.SelectAsync(row);

        Assert.Equal(FileViewerKind.Text, files.Viewer.Kind);
        Assert.Equal("hello from the workspace", files.Viewer.Text);
        files.Dispose();
      }
    }
    finally
    {
      try
      {
        Directory.Delete(root, true);
      }
      catch (IOException)
      {
        // best-effort temp cleanup
      }
      catch (UnauthorizedAccessException)
      {
        // best-effort temp cleanup
      }
    }
  }

  /// <summary>Shows the window over a tab built by the fixtures, so the strip's own binding is
  ///     what renders: the window is the strip's host, and the strip reads the SHELL's workbench
  ///     - the workspace's views, not any one agent's.
  ///     </summary>
  private static (MainWindow Window, MainViewModel Shell, AgentTabViewModel Tab) Show()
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
    return (window, shell, tab);
  }
}
