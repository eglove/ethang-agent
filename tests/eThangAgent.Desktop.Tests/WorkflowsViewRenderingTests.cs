using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>D5, asserted against the REAL RENDERED TREE rather than the view-model: the
///     Workflows pane must draw every node the document declares, mark the node in flight
///     differently from a settled one, and draw an unreached node as unreached rather than
///     omitting it.
///     <para>A view-model flag alone never proved a box drew, and the classes are what the
///     difference is made of - so both halves are checked here.</para>
///     <para>PROCESS TIER: the suite drives a real Avalonia UI thread, which is what the trait
///     marks - the fast loop must not spin one up on every edit.</para></summary>
[Trait("Category", "Process")]
public sealed class WorkflowsViewRenderingTests
{
  private const string TwoNodeYaml = """
      kind: Workflow
      name: probe
      beginDialog:
        kind: OnConversationStart
        id: main
        actions:
          - kind: SetVariable
            id: set_one
            variable: Topic.greeting
            value: hello
          - kind: SendActivity
            id: say_it
            activity: "{Topic.greeting}"
      """;

  /// <summary>Builds a tab whose rail lists one workflow with one run, and opens both so the
  ///     graph has something to draw.
  ///     </summary>
  private static (AgentTabViewModel Tab, WorkflowsViewViewModel View) BuildTab()
  {
    WorkflowDefinition definition =
        WorkflowDefinition.New("probe", TwoNodeYaml, null, null, null, DateTimeOffset.UtcNow)
        with
        { Id = 1 };
    WorkflowRun run = WorkflowRun.New(1, 1, "s1") with
    {
      Id = 1,
      Nodes =
      [
        WorkflowNodeState.Checked("set_one", WorkflowNodeStatus.Running, null, null, null),
      ],
    };
    AgentTabViewModel tab = TestFixtures.CreateTabWithWorkflows([(definition, [run])]);
    return (tab, tab.Workbench.Workflows);
  }

  /// <summary>The graph draws one box per node the document declares, and the node in flight
  ///     carries the running class while the node the run has not reached carries the unreached
  ///     one.</summary>
  [AvaloniaFact]
  public void TheGraph_DrawsEveryNode_AndMarksTheRunningOne()
  {
    (AgentTabViewModel tab, WorkflowsViewViewModel view) = BuildTab();
    Window window = new()
    {
      Width = 1200,
      Height = 900,
      Content = new WorkspaceTabView { DataContext = tab },
    };
    window.Show();
    Dispatcher.UIThread.RunJobs();
    WorkspaceTabView surface = (WorkspaceTabView)window.Content;

    tab.Workbench.Select(WorkbenchView.Workflows);
    Dispatcher.UIThread.RunJobs();
    view.SelectAsync(1, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
    view.SelectRunAsync(1, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
    Dispatcher.UIThread.RunJobs();

    List<Border> boxes = [.. surface.GetVisualDescendants().OfType<Border>()
        .Where(box => box.Name == "WorkflowNodeBox")];
    Assert.Equal(2, boxes.Count);

    Border running = Assert.Single(boxes, box => box.Classes.Contains("running"));
    Assert.Equal("set_one", ((WorkflowNodeViewModel)running.DataContext!).ActionId);
    Assert.DoesNotContain(boxes, box => box.Classes.Contains("succeeded"));

    Border unreached = Assert.Single(boxes, box => box.Classes.Contains("unreached"));
    Assert.Equal("say_it", ((WorkflowNodeViewModel)unreached.DataContext!).ActionId);
    window.Close();
  }

  /// <summary>The YAML renders beside the graph, verbatim and selectable, so a reader can take
  ///     the artifact away rather than reconstructing it from the boxes.</summary>
  [AvaloniaFact]
  public void TheYaml_RendersVerbatim_BesideTheGraph()
  {
    (AgentTabViewModel tab, WorkflowsViewViewModel view) = BuildTab();
    Window window = new()
    {
      Width = 1200,
      Height = 900,
      Content = new WorkspaceTabView { DataContext = tab },
    };
    window.Show();
    Dispatcher.UIThread.RunJobs();
    WorkspaceTabView surface = (WorkspaceTabView)window.Content;

    tab.Workbench.Select(WorkbenchView.Workflows);
    Dispatcher.UIThread.RunJobs();
    view.SelectAsync(1, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
    Dispatcher.UIThread.RunJobs();

    SelectableTextBlock yaml = surface.GetVisualDescendants().OfType<SelectableTextBlock>()
        .First(block => block.Name == "WorkflowYamlText");
    Assert.Equal(TwoNodeYaml, yaml.Text);
    Assert.True(yaml.IsEffectivelyVisible, "the YAML must render beside the graph");
    window.Close();
  }

  /// <summary>The Workflows icon is AVAILABLE and its tooltip reads Workflows: a dimmed icon is
  ///     how the rail says a view is not built, and D5 built this one.</summary>
  [AvaloniaFact]
  public void TheWorkflowsIcon_ReadsWorkflows_AndIsSelectable()
  {
    (AgentTabViewModel tab, _) = BuildTab();
    Window window = new()
    {
      Width = 1200,
      Height = 700,
      Content = new WorkspaceTabView { DataContext = tab },
    };
    window.Show();
    Dispatcher.UIThread.RunJobs();

    WorkbenchIconViewModel icon = tab.Workbench.Icons[0];
    Assert.Equal("Workflows", icon.Tooltip);
    Assert.True(icon.IsAvailable, "the Workflows view is built, so its icon must not be dimmed");

    tab.Workbench.Select(WorkbenchView.Git);
    tab.Workbench.Select(WorkbenchView.Workflows);
    Assert.Equal(WorkbenchView.Workflows, tab.Workbench.SelectedView);
    Assert.True(tab.Workbench.IsWorkflowsSelected);
    window.Close();
  }
}
