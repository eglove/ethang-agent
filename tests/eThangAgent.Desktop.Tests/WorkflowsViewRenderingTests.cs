using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>D5, asserted against the REAL RENDERED TREE rather than the view-model: the
///     Workflows pane must draw the steps a run recorded, mark the step in flight differently
///     from a settled one, and render the script verbatim beside the graph.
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

  /// <summary>The graph draws one box per step the run recorded, and the step in flight carries
  ///     the running class while the settled one carries the succeeded class.</summary>
  [AvaloniaFact]
  public void TheGraph_DrawsEveryRecordedStep_AndMarksTheRunningOne()
  {
    (AgentTabViewModel tab, WorkflowsViewViewModel view) = BuildTab();
    Window window = new()
    {
      Width = 1200,
      Height = 900,
      Content = new WorkspaceViewsView { DataContext = tab.Workbench },
    };
    window.Show();
    Dispatcher.UIThread.RunJobs();
    WorkspaceViewsView surface = (WorkspaceViewsView)window.Content;

    tab.Workbench.Select(WorkspaceView.Workflows);
    Dispatcher.UIThread.RunJobs();
    view.SelectAsync(1, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
    view.SelectRunAsync(1, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
    Dispatcher.UIThread.RunJobs();

    List<Border> boxes = [.. surface.GetVisualDescendants().OfType<Border>()
        .Where(box => box.Name == "WorkflowNodeBox")];
    Assert.Equal(2, boxes.Count);

    Border running = Assert.Single(boxes, box => box.Classes.Contains("running"));
    Assert.Equal("say_it", ((WorkflowNodeViewModel)running.DataContext!).ActionId);

    Border succeeded = Assert.Single(boxes, box => box.Classes.Contains("succeeded"));
    Assert.Equal("set_one", ((WorkflowNodeViewModel)succeeded.DataContext!).ActionId);
    window.Close();
  }

  /// <summary>The script renders beside the graph, verbatim and selectable, so a reader can take
  ///     the artifact away rather than reconstructing it from the boxes.</summary>
  [AvaloniaFact]
  public void TheScript_RendersVerbatim_BesideTheGraph()
  {
    (AgentTabViewModel tab, WorkflowsViewViewModel view) = BuildTab();
    Window window = new()
    {
      Width = 1200,
      Height = 900,
      Content = new WorkspaceViewsView { DataContext = tab.Workbench },
    };
    window.Show();
    Dispatcher.UIThread.RunJobs();
    WorkspaceViewsView surface = (WorkspaceViewsView)window.Content;

    tab.Workbench.Select(WorkspaceView.Workflows);
    Dispatcher.UIThread.RunJobs();
    view.SelectAsync(1, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
    Dispatcher.UIThread.RunJobs();

    SelectableTextBlock script = surface.GetVisualDescendants().OfType<SelectableTextBlock>()
        .First(block => block.Name == "WorkflowScriptText");
    Assert.Equal(TwoSteps, script.Text);
    Assert.True(script.IsEffectivelyVisible, "the script must render beside the graph");
    window.Close();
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
