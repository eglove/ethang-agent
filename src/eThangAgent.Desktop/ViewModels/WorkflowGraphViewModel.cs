using System.Collections.ObjectModel;
using System.Globalization;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>One connection between two nodes of a run's graph.
///     <para>AN EDGE IS A FACT ABOUT THE DOCUMENT, not a decoration: it is the sequence the
///     runtime follows, so a graph that drew boxes without their connections would show a list
///     rather than a graph.</para></summary>
/// <param name="FromActionId">The node the edge leaves.</param>
/// <param name="ToActionId">The node the edge enters.</param>
/// <param name="Branch">The branch the edge belongs to, or empty for a plain sequence.</param>
/// <param name="IsUntaken">True when the run passed over this edge: the branch it belongs to
///     did not run.</param>
internal sealed record WorkflowEdgeViewModel(string FromActionId, string ToActionId, string Branch,
    bool IsUntaken)
{
  /// <summary>The edge as one line, which is what a text rendering of the graph shows and what a
  ///     test asserts against.</summary>
  public string Display => Branch.Length > 0
      ? string.Create(CultureInfo.InvariantCulture, $"{FromActionId} -[{Branch}]-> {ToActionId}")
      : string.Create(CultureInfo.InvariantCulture, $"{FromActionId} -> {ToActionId}");
}

/// <summary>The graph of one run: every node the document declares, every edge between them, and
///     where the run has reached.
///     <para>THE SHAPE IS THE DOCUMENT'S AND THE STATE IS THE RUN'S. The node list comes from the
///     shape the validator read, so a start, a render and a graph cannot disagree about what a
///     document declares; the state rows only say where each node stands.</para>
///     <para>A NODE WITH NO STATE ROW IS UNREACHED, NOT ABSENT. That is the whole reason the
///     shape and the state are separate inputs: a run that has not begun has no rows at all and
///     still has a graph.</para>
///     <para>AN UNTAKEN BRANCH IS DRAWN AND DIMMED. Hiding it would make the graph claim the
///     document declares less than it does, and the branch is exactly what a reader wants to see
///     when a run took the other arm.</para>
///     <para>READ-ONLY BY CONSTRUCTION (D5). There is no command here that changes a node, an
///     edge, or the document.</para></summary>
internal sealed class WorkflowGraphViewModel
{
  private WorkflowGraphViewModel(IReadOnlyList<WorkflowNodeViewModel> nodes,
      IReadOnlyList<WorkflowEdgeViewModel> edges, string? message)
  {
    Nodes = [.. nodes];
    Edges = [.. edges];
    Message = message;
  }

  /// <summary>Every node the document declares, in document order.</summary>
  public ObservableCollection<WorkflowNodeViewModel> Nodes { get; }

  /// <summary>Every connection between them, in document order.</summary>
  public ObservableCollection<WorkflowEdgeViewModel> Edges { get; }

  /// <summary>Why the graph area is empty, or null when it has something to draw.
  ///     <para>AN EMPTY GRAPH SAYS WHY. A workflow with no runs and a workflow whose document
  ///     could not be read both draw nothing, and the two must not look the same.</para>
  ///     </summary>
  public string? Message { get; }

  /// <summary>True when there is nothing to draw.</summary>
  public bool IsEmpty => Nodes.Count == 0;

  /// <summary>True when the graph has nodes, so the view shows the canvas rather than the
  ///     message.</summary>
  public bool HasNodes => Nodes.Count > 0;

  /// <summary>The node count, as the header reports it.</summary>
  public int NodeCount => Nodes.Count;

  /// <summary>The edge count, as the header reports it.</summary>
  public int EdgeCount => Edges.Count;

  /// <summary>A graph with nothing in it and a reason.</summary>
  /// <param name="message">Why there is nothing to draw.</param>
  public static WorkflowGraphViewModel Empty(string message) => new([], [], message);

  /// <summary>Builds one run's graph from the document's shape and the run's node states.
  ///     <para>THE STATE IS JOINED BY ACTION ID, which is the node's identity in both the
  ///     document and a checkpoint. A state row for an id the document no longer declares - a
  ///     node renamed after the run started - decorates nothing and is not drawn: the document
  ///     is what the graph shows.</para>
  ///     <para>AN UNTAKEN BRANCH IS RECOGNISED FROM THE RUN, NOT FROM THE DOCUMENT. The document
  ///     declares both arms; the run records a state for the arm it took. So a branch is untaken
  ///     when the run has settled its condition group and recorded nothing for the arm.</para>
  ///     </summary>
  /// <param name="shape">The nodes the document declares.</param>
  /// <param name="nodes">The run's node states, or null when the run has recorded none.</param>
  public static WorkflowGraphViewModel For(WorkflowShape shape,
      IReadOnlyList<WorkflowNodeState>? nodes)
  {
    ArgumentNullException.ThrowIfNull(shape);
    if (shape.Nodes.Count == 0)
    {
      return Empty("this workflow's document declares no node to draw.");
    }

    Dictionary<string, WorkflowNodeState> states = States(nodes);
    HashSet<string> untaken = UntakenArms(shape, states);
    List<WorkflowEdgeViewModel> edges = EdgesOf(shape, untaken);
    Dictionary<string, string> incoming = IncomingOf(edges);
    List<WorkflowNodeViewModel> drawn = [.. shape.Nodes.Select(node =>
        WorkflowNodeViewModel.For(node, StateFor(node, states)) with
        {
          Depth = DepthOf(node, shape),
          BranchLabel = node.Branch,
          IsUntakenBranch = untaken.Contains(BranchKey(node)),
          Incoming = incoming.TryGetValue(node.ActionId, out string? from) ? from : string.Empty,
        })];
    return new WorkflowGraphViewModel(drawn, edges, null);
  }

  /// <summary>The run's states by action id. A duplicate id keeps the first, because the
  ///     validator refuses a document that declares one twice and a store row cannot address
  ///     which of two identical ids it meant.</summary>
  private static Dictionary<string, WorkflowNodeState> States(IReadOnlyList<WorkflowNodeState>? nodes)
  {
    Dictionary<string, WorkflowNodeState> states = [with(StringComparer.Ordinal)];
    foreach (WorkflowNodeState node in nodes ?? [])
    {
      _ = states.TryAdd(node.ActionId, node);
    }

    return states;
  }

  private static WorkflowNodeState? StateFor(WorkflowNode node, Dictionary<string, WorkflowNodeState> states) =>
      states.TryGetValue(node.ActionId, out WorkflowNodeState? state) ? state : null;

  /// <summary>The branches the run passed over: an arm whose own nodes recorded nothing while
  ///     another arm of the same condition group recorded a settled node.
  ///     <para>THE CONDITION GROUP ITSELF IS THE WITNESS. A group that has settled chose an arm,
  ///     and every arm whose nodes recorded nothing is the one it did not choose. A group that
  ///     has not settled has chosen nothing, so nothing is dimmed - the graph must not claim a
  ///     decision the run has not made.</para>
  ///     </summary>
  private static HashSet<string> UntakenArms(WorkflowShape shape,
      Dictionary<string, WorkflowNodeState> states)
  {
    HashSet<string> untaken = [with(StringComparer.Ordinal)];
    foreach (IGrouping<string, WorkflowNode> group in shape.Nodes
        .Where(node => node.ParentActionId.Length > 0)
        .GroupBy(node => node.ParentActionId, StringComparer.Ordinal))
    {
      bool groupSettled = states.TryGetValue(group.Key, out WorkflowNodeState? groupState)
          && groupState.IsSettled;
      if (!groupSettled)
      {
        continue;
      }

      foreach (IGrouping<string, WorkflowNode> arm in group.GroupBy(node => node.Branch, StringComparer.Ordinal))
      {
        bool armRan = arm.Any(node => states.ContainsKey(node.ActionId));
        if (!armRan)
        {
          _ = untaken.Add(BranchKey(group.Key, arm.Key));
        }
      }
    }

    return untaken;
  }

  /// <summary>Each node's incoming connection, as the caption the view draws above it.
  ///     <para>A NODE WITH TWO INCOMING EDGES NAMES BOTH, because a condition group feeds the
  ///     arm it chose and the arms feed nothing else - so the caption is what tells a reader
  ///     which node leads into which.</para></summary>
  private static Dictionary<string, string> IncomingOf(List<WorkflowEdgeViewModel> edges)
  {
    Dictionary<string, string> incoming = [with(StringComparer.Ordinal)];
    foreach (WorkflowEdgeViewModel edge in edges)
    {
      incoming[edge.ToActionId] = incoming.TryGetValue(edge.ToActionId, out string? existing)
          ? string.Create(CultureInfo.InvariantCulture, $"{existing}, {edge.FromActionId}")
          : edge.FromActionId;
    }

    return incoming;
  }

  /// <summary>The key an arm is identified by: its condition group and its branch name.
  ///     </summary>
  private static string BranchKey(string parentActionId, string branch) =>
      string.Create(CultureInfo.InvariantCulture, $"{parentActionId}\u001F{branch}");

  private static string BranchKey(WorkflowNode node) => BranchKey(node.ParentActionId, node.Branch);

  /// <summary>How deep a node sits: the number of enclosing actions between it and the scope
  ///     that declares the sequence it belongs to.
  ///     <para>WALKED THROUGH THE DOCUMENT'S OWN PARENT LINKS, so a nested branch indents by its
  ///     real nesting rather than by a count the reader guessed.</para></summary>
  private static int DepthOf(WorkflowNode node, WorkflowShape shape)
  {
    int depth = 0;
    string parent = node.ParentActionId;
    HashSet<string> seen = [with(StringComparer.Ordinal)];
    while (parent.Length > 0 && seen.Add(parent))
    {
      depth++;
      WorkflowNode? enclosing = shape.Nodes.FirstOrDefault(candidate =>
          string.Equals(candidate.ActionId, parent, StringComparison.Ordinal));
      parent = enclosing?.ParentActionId ?? string.Empty;
    }

    return depth;
  }

  /// <summary>The connections the document declares: each node feeds the next node in its own
  ///     scope, and a node that encloses others feeds the first of them.
  ///     <para>A SEQUENCE IS PER SCOPE, NOT PER DOCUMENT. Two arms of one condition group are
  ///     alternatives, so an edge between them would draw a path the runtime never takes.</para>
  ///     </summary>
  private static List<WorkflowEdgeViewModel> EdgesOf(WorkflowShape shape,
      HashSet<string> untaken)
  {
    List<WorkflowEdgeViewModel> edges = [];
    foreach (IGrouping<string, WorkflowNode> scope in shape.Nodes.GroupBy(
        node => BranchKey(node.ParentActionId, node.Branch), StringComparer.Ordinal))
    {
      WorkflowNode[] ordered = [.. scope.OrderBy(node => node.Position)];
      for (int index = 1; index < ordered.Length; index++)
      {
        WorkflowNode from = ordered[index - 1];
        WorkflowNode to = ordered[index];
        edges.Add(new WorkflowEdgeViewModel(from.ActionId, to.ActionId, to.Branch,
            untaken.Contains(BranchKey(to))));
      }

      // THE ENCLOSING NODE FEEDS ITS OWN FIRST CHILD, so a condition group is connected to the
      // arm it chose rather than floating beside it.
      if (ordered.Length > 0 && ordered[0].ParentActionId.Length > 0)
      {
        WorkflowNode first = ordered[0];
        edges.Add(new WorkflowEdgeViewModel(first.ParentActionId, first.ActionId, first.Branch,
            untaken.Contains(BranchKey(first))));
      }
    }

    return edges;
  }
}
