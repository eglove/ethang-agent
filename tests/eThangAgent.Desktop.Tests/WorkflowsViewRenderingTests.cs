using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>D5, asserted against the REAL RENDERED TREE rather than the view-model: the
///     Workflows pane draws the steps a run recorded, marks the step in flight differently
///     from a settled one, renders the script verbatim in a read-only highlighted editor, and
///     lays its rail, graph and log/script panes side by side.
///     <para>A view-model flag alone never proved a box drew, and the classes are what the
///     difference is made of - so both halves are checked here.</para>
///     <para>PROCESS TIER: the suite drives a real Avalonia UI thread, which is what the trait
///     marks - the fast loop must not spin one up on every edit.</para></summary>
[Trait("Category", "Process")]
public sealed class WorkflowsViewRenderingTests
{
  private const string TwoSteps = """
      var first = Workflow.Step("set_one", () => "hello");
      var second = Workflow.Step("say_it", () => first + " again");
      return second;
      """;

  /// <summary>Builds a tab whose rail lists one workflow with one run, and opens both so the
  ///     graph has something to draw.
  ///     <para>THE RUN'S JOURNAL IS THE GRAPH. A script declares no node list, so the two steps
  ///     drawn here are the two the run recorded - one settled and one in flight.</para>
  ///     </summary>
  private static (AgentTabViewModel Tab, WorkflowsViewViewModel View) BuildTab()
  {
    WorkflowDefinition definition =
        WorkflowDefinition.New("probe", TwoSteps, null, null, null, DateTimeOffset.UtcNow)
        with
        { Id = 1 };
    WorkflowRun run = WorkflowRun.New(1, 1, "s1") with
    {
      Id = 1,
      Journal = WorkflowJournal.Of(
      [
        WorkflowStepState.Checked("set_one", WorkflowStepKind.Step,
            WorkflowNodeStatus.Succeeded, "\"hello\"", null, null, "hello"),
        WorkflowStepState.Checked("say_it", WorkflowStepKind.Step,
            WorkflowNodeStatus.Running, null, null, null, null),
      ]),
    };
    AgentTabViewModel tab = TestFixtures.CreateTabWithWorkflows([(definition, [run])]);
    return (tab, tab.Workbench.Workflows);
  }

  /// <summary>The control's origin in the window's coordinates, so two panes in different
  ///     containers can be compared.
  ///     </summary>
  private static Point OriginIn(Visual visual, Visual root) =>
      visual.TranslatePoint(default, root)
          ?? throw new InvalidOperationException("the control is not in the visual tree");

  private static Window Show(AgentTabViewModel tab)
  {
    // The view is selected before the window shows, so the first layout pass measures the
    // visible pane and its bounds are readable.
    tab.Workbench.Select(WorkspaceView.Workflows);
    Window window = new()
    {
      Width = 1200,
      Height = 900,
      Content = new WorkspaceViewsView { DataContext = tab.Workbench },
    };
    window.Show();
    Dispatcher.UIThread.RunJobs();
    return window;
  }

  /// <summary>The graph draws one box per step the run recorded, and the step in flight carries
  ///     the running class while the settled one carries the succeeded class.</summary>
  [AvaloniaFact]
  public void TheGraph_DrawsEveryRecordedStep_AndMarksTheRunningOne()
  {
    (AgentTabViewModel tab, WorkflowsViewViewModel view) = BuildTab();
    Window window = Show(tab);
    try
    {
      view.SelectAsync(1, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
      view.SelectRunAsync(1, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();

      List<Border> boxes = [.. window.GetVisualDescendants().OfType<Border>()
          .Where(box => box.Name == "WorkflowNodeBox")];
      Assert.Equal(2, boxes.Count);

      Border running = Assert.Single(boxes, box => box.Classes.Contains("running"));
      Assert.Equal("say_it", ((WorkflowNodeViewModel)running.DataContext!).ActionId);

      Border succeeded = Assert.Single(boxes, box => box.Classes.Contains("succeeded"));
      Assert.Equal("set_one", ((WorkflowNodeViewModel)succeeded.DataContext!).ActionId);
    }
    finally
    {
      window.Close();
    }
  }

  /// <summary>The script renders verbatim, read-only, and syntax-highlighted by the TextMate
  ///     colorizer, so a reader can take the artifact away and read it as code.</summary>
  [AvaloniaFact]
  public void TheScript_RendersVerbatim_InAReadOnlyHighlightedEditor()
  {
    (AgentTabViewModel tab, WorkflowsViewViewModel view) = BuildTab();
    Window window = Show(tab);
    try
    {
      view.SelectAsync(1, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();

      TextEditor editor = window.GetVisualDescendants().OfType<TextEditor>()
          .First(candidate => candidate.Name == "WorkflowScriptEditor");
      Assert.Equal(TwoSteps, editor.Text);
      Assert.True(editor.IsReadOnly, "the script is rendered, never edited here");
      Assert.True(editor.IsEffectivelyVisible, "the script must render beside the graph");
      Assert.Contains(editor.TextArea.TextView.LineTransformers,
          transformer => transformer is TextMateColoringTransformer);
      Assert.Contains(editor.GetVisualDescendants().OfType<ScrollViewer>(),
          scroller => scroller.Name == "PART_ScrollViewer");
    }
    finally
    {
      window.Close();
    }
  }

  /// <summary>The rail, the graph and the log/script column render at once, left to right, so the
  ///     full desktop width is used rather than one stacked column.</summary>
  [AvaloniaFact]
  public void ThePanes_RenderSideBySide()
  {
    (AgentTabViewModel tab, WorkflowsViewViewModel view) = BuildTab();
    Window window = Show(tab);
    try
    {
      view.SelectAsync(1, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
      view.SelectRunAsync(1, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();

      ItemsControl cards = window.GetVisualDescendants().OfType<ItemsControl>()
          .First(control => control.Name == "WorkflowCardList");
      ItemsControl nodes = window.GetVisualDescendants().OfType<ItemsControl>()
          .First(control => control.Name == "WorkflowNodeList");
      ItemsControl log = window.GetVisualDescendants().OfType<ItemsControl>()
          .First(control => control.Name == "WorkflowLogList");
      TextEditor script = window.GetVisualDescendants().OfType<TextEditor>()
          .First(editor => editor.Name == "WorkflowScriptEditor");

      Assert.True(cards.IsEffectivelyVisible, "the rail must render");
      Assert.True(nodes.IsEffectivelyVisible, "the graph must render");
      Assert.True(log.IsEffectivelyVisible, "the log must render");
      Assert.True(script.IsEffectivelyVisible, "the script must render");
      Point rail = OriginIn(cards, window);
      Point graph = OriginIn(nodes, window);
      Point logAt = OriginIn(log, window);
      Assert.True(rail.X < graph.X,
          $"the rail must sit left of the graph: rail {rail.X:F0} vs graph {graph.X:F0}");
      Assert.True(graph.X < logAt.X,
          $"the graph must sit left of the log: graph {graph.X:F0} vs log {logAt.X:F0}");
    }
    finally
    {
      window.Close();
    }
  }

  /// <summary>A click on a workflow row opens it: the row is the click target, and the open row
  ///     carries the selected class.</summary>
  [AvaloniaFact]
  public void ClickingAWorkflowRow_OpensIt_AndMarksItSelected()
  {
    (AgentTabViewModel tab, WorkflowsViewViewModel view) = BuildTab();
    Window window = Show(tab);
    try
    {
      view.RefreshAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();

      Button row = window.GetVisualDescendants().OfType<Button>()
          .First(button => button.Classes.Contains("rail-row") && button.Tag is int);
      row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
      Dispatcher.UIThread.RunJobs();

      Assert.Equal(1, view.SelectedWorkflowId);
      Button open = window.GetVisualDescendants().OfType<Button>()
          .First(button => button.Classes.Contains("rail-row") && button.Tag is int);
      Assert.True(open.Classes.Contains("selected"),
          "the open workflow's row must carry the selected class");
    }
    finally
    {
      window.Close();
    }
  }

  /// <summary>The Workflows tab is on the strip and selecting it shows the pane: the strip is
  ///     how a workspace view is reached, so a view with no tab is a view nobody can open.
  ///     </summary>
  [AvaloniaFact]
  public void TheWorkflowsTab_IsOnTheStrip_AndSelectable()
  {
    (AgentTabViewModel tab, _) = BuildTab();
    Window window = new()
    {
      Width = 1200,
      Height = 700,
      Content = new WorkspaceViewsView { DataContext = tab.Workbench },
    };
    window.Show();
    Dispatcher.UIThread.RunJobs();

    WorkspaceTabStripItem strip = tab.Workbench.Tabs.First(item => item.View == WorkspaceView.Workflows);
    Assert.Equal("Workflows", strip.Title);

    tab.Workbench.Select(WorkspaceView.Git);
    tab.Workbench.Select(WorkspaceView.Workflows);
    Assert.Equal(WorkspaceView.Workflows, tab.Workbench.SelectedView);
    Assert.True(tab.Workbench.IsWorkflowsSelected);
    Assert.True(strip.IsSelected, "the selected view's tab must say it is the selected one");
    window.Close();
  }
}
