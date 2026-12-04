using eThangAgent.Desktop.ViewModels;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>D5: the Workflows view's graph is a READ-ONLY RENDERING of the document, and the
///     run's node states only decorate the shape the document declares.
///     <para>THE SHAPE COMES FROM THE DOCUMENT AND THE STATE FROM THE RUN. A node the run has
///     not reached has no state row at all, so every case here builds the shape from a document
///     and the states from a run - never one from the other.</para></summary>
public sealed class WorkflowGraphViewModelTests
{
  private static WorkflowNode Node(string id, int position, string kind = "SendActivity",
      string parent = "", string branch = "", bool reachable = true) =>
      new(id, kind, position, string.Empty, reachable) { ParentActionId = parent, Branch = branch };

  private static WorkflowNodeState State(string id, WorkflowNodeStatus status) =>
      WorkflowNodeState.Checked(id, status, null, null, null);

  /// <summary>A 4-node linear workflow with node 2 running: four boxes, three edges, box 2
  ///     marked running and the rest unreached.</summary>
  [Fact]
  public void AFourNodeLinearRun_DrawsEveryBox_AndMarksTheRunningOne()
  {
    WorkflowShape shape = new("linear",
        [Node("one", 1), Node("two", 2), Node("three", 3), Node("four", 4)]);

    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(shape,
        [State("one", WorkflowNodeStatus.Succeeded), State("two", WorkflowNodeStatus.Running)]);

    Assert.Equal(4, graph.NodeCount);
    Assert.Equal(3, graph.EdgeCount);
    Assert.True(graph.Nodes[1].IsRunning, "the node in flight must be marked running");
    Assert.False(graph.Nodes[0].IsRunning);
    Assert.True(graph.Nodes[2].IsUnreached, "a node with no state row is unreached, not missing");
    Assert.True(graph.Nodes[3].IsUnreached);
    Assert.Equal(["one -> two", "two -> three", "three -> four"],
        [.. graph.Edges.Select(edge => edge.Display)]);
  }

  /// <summary>A node the document declares and the run never reached renders unreached rather
  ///     than absent: the graph must not shrink as a run advances.</summary>
  [Fact]
  public void ANodeTheRunNeverReached_RendersUnreached_NotMissing()
  {
    WorkflowShape shape = new("g", [Node("start", 1), Node("never", 2)]);

    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(shape, []);

    Assert.Equal(2, graph.NodeCount);
    WorkflowNodeViewModel never = graph.Nodes[1];
    Assert.Equal("never", never.ActionId);
    Assert.Equal(WorkflowNodeStatus.Pending, never.Status);
    Assert.True(never.IsUnreached);
    Assert.False(never.IsSettled);
  }

  /// <summary>A condition group draws BOTH branches, and the arm the run passed over is dimmed
  ///     rather than omitted. Hiding it would make the graph lie about the document.</summary>
  [Fact]
  public void AConditionGroup_DrawsBothBranches_AndDimsTheUntakenOne()
  {
    WorkflowShape shape = new("branching",
    [
      Node("choose", 1, "ConditionGroup"),
      Node("taken", 2, parent: "choose", branch: "yes"),
      Node("untaken", 3, parent: "choose", branch: "no"),
      Node("after", 4),
    ]);

    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(shape,
    [
      State("choose", WorkflowNodeStatus.Succeeded),
      State("taken", WorkflowNodeStatus.Succeeded),
    ]);

    Assert.Equal(4, graph.NodeCount);
    WorkflowNodeViewModel taken = graph.Nodes.Single(node => node.ActionId == "taken");
    WorkflowNodeViewModel untaken = graph.Nodes.Single(node => node.ActionId == "untaken");
    Assert.False(taken.IsUntakenBranch, "the arm the run took is not dimmed");
    Assert.True(untaken.IsUntakenBranch, "the arm the run passed over is drawn and dimmed");
    Assert.True(untaken.IsInBranch);
    Assert.Equal(1, untaken.Depth);
  }

  /// <summary>A group that has NOT settled has chosen nothing, so nothing is dimmed: the graph
  ///     must not claim a decision the run has not made.</summary>
  [Fact]
  public void AConditionGroupThatHasNotSettled_DimsNeitherBranch()
  {
    WorkflowShape shape = new("branching",
    [
      Node("choose", 1, "ConditionGroup"),
      Node("left", 2, parent: "choose", branch: "a"),
      Node("right", 3, parent: "choose", branch: "b"),
    ]);

    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(shape,
        [State("choose", WorkflowNodeStatus.Running)]);

    Assert.DoesNotContain(graph.Nodes, node => node.IsUntakenBranch);
  }

  /// <summary>Two arms are alternatives, so no edge runs between them: an edge there would draw
  ///     a path the runtime never takes. Both arms are fed by the group that chose between them.
  ///     </summary>
  [Fact]
  public void TwoArmsOfOneCondition_AreNotConnectedToEachOther()
  {
    WorkflowShape shape = new("branching",
    [
      Node("choose", 1, "ConditionGroup"),
      Node("left", 2, parent: "choose", branch: "a"),
      Node("right", 3, parent: "choose", branch: "b"),
    ]);

    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(shape, []);

    Assert.DoesNotContain(graph.Edges, edge =>
        edge.FromActionId == "left" && edge.ToActionId == "right");
    Assert.Contains(graph.Edges, edge => edge.FromActionId == "choose" && edge.ToActionId == "left");
    Assert.Contains(graph.Edges, edge => edge.FromActionId == "choose" && edge.ToActionId == "right");
  }

  /// <summary>A workflow with no runs has a graph area with a message, not an error and not an
  ///     empty canvas.</summary>
  [Fact]
  public void AnEmptyGraph_SaysWhy_InsteadOfRenderingNothing()
  {
    WorkflowGraphViewModel graph = WorkflowGraphViewModel.Empty("this workflow has no run yet.");

    Assert.True(graph.IsEmpty);
    Assert.False(graph.HasNodes);
    Assert.Equal("this workflow has no run yet.", graph.Message);
  }

  /// <summary>A document that declares no node has a shape but nothing to draw, and the graph
  ///     says so rather than rendering an empty canvas that reads as a broken document.
  ///     </summary>
  [Fact]
  public void ADocumentThatDeclaresNothing_SaysSo()
  {
    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(WorkflowShape.Empty, []);

    Assert.True(graph.IsEmpty);
    Assert.NotNull(graph.Message);
  }

  /// <summary>A state row for an action the document no longer declares decorates nothing: the
  ///     document is what the graph shows, so a renamed node does not appear as a stray box.
  ///     </summary>
  [Fact]
  public void AStateRowForAnActionTheDocumentNoLongerDeclares_DrawsNothing()
  {
    WorkflowShape shape = new("g", [Node("current", 1)]);

    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(shape,
        [State("renamed-away", WorkflowNodeStatus.Succeeded)]);

    Assert.Equal("current", Assert.Single(graph.Nodes).ActionId);
    Assert.True(graph.Nodes[0].IsUnreached);
  }

  /// <summary>A node outside every executable scope is drawn and marked, so a document that
  ///     declares work it will never do is visible rather than silent.</summary>
  [Fact]
  public void ANodeOutsideEveryExecutableScope_IsDrawnAndMarked()
  {
    WorkflowShape shape = new("g", [Node("orphan", 1, reachable: false)]);

    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(shape, []);

    Assert.True(Assert.Single(graph.Nodes).IsUnreachable);
  }

  /// <summary>A nested branch indents by its real nesting, walked through the document's own
  ///     parent links rather than by a count the reader guessed.</summary>
  [Fact]
  public void ANestedBranch_IndentsByItsRealNesting()
  {
    WorkflowShape shape = new("nested",
    [
      Node("outer", 1, "ConditionGroup"),
      Node("inner", 2, "ConditionGroup", parent: "outer", branch: "a"),
      Node("deep", 3, parent: "inner", branch: "b"),
    ]);

    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(shape, []);

    Assert.Equal(0, graph.Nodes.Single(node => node.ActionId == "outer").Depth);
    Assert.Equal(1, graph.Nodes.Single(node => node.ActionId == "inner").Depth);
    Assert.Equal(2, graph.Nodes.Single(node => node.ActionId == "deep").Depth);
  }

  /// <summary>The graph is READ-ONLY (D5): the view model exposes no command that changes a
  ///     node, an edge, or the document. A second editable representation would drift from the
  ///     YAML, so the absence is the contract.</summary>
  [Fact]
  public void TheGraph_ExposesNoEditCommand()
  {
    string[] forbidden =
    [
      "Add", "Remove", "Delete", "Move", "Rename", "Edit", "Update", "Set", "Save", "Drag",
    ];
    string[] commands = [.. typeof(WorkflowGraphViewModel).GetProperties()
        .Where(property => typeof(System.Windows.Input.ICommand).IsAssignableFrom(property.PropertyType))
        .Select(property => property.Name)];
    string[] nodeCommands = [.. typeof(WorkflowNodeViewModel).GetProperties()
        .Where(property => typeof(System.Windows.Input.ICommand).IsAssignableFrom(property.PropertyType))
        .Select(property => property.Name)];

    Assert.Empty(commands);
    Assert.Empty(nodeCommands);
    Assert.DoesNotContain(typeof(WorkflowGraphViewModel).GetMethods(),
        method => forbidden.Any(word => method.Name.StartsWith(word, StringComparison.Ordinal)
            && method.DeclaringType == typeof(WorkflowGraphViewModel)));
  }

  /// <summary>A node's caption names it by the id the document gave it, which is the identity a
  ///     checkpoint and a node record address.</summary>
  [Fact]
  public void ANodeIsCaptionedByItsActionId()
  {
    WorkflowNodeViewModel node = WorkflowNodeViewModel.For(
        new WorkflowNode("build", "InvokeAzureAgent", 3, "worker", true), null);

    Assert.Equal("build", node.DisplayName);
    Assert.Equal("InvokeAzureAgent \u00B7 worker", node.Subtitle);
    Assert.Equal(3, node.Position);
    Assert.Equal(WorkflowNodeStatus.Pending, node.Status);
  }
}
