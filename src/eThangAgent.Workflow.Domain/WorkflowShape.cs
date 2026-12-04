namespace eThangAgent.WorkflowDomain;

/// <summary>One node a document declares, as the document spells it.
///     <para>THE SHAPE COMES FROM THE DOCUMENT, NOT FROM THE RUNTIME. The runtime builds a
///     document into executors and reports no per-node graph, so the node list a caller reads -
///     the count a validation report carries, the boxes a graph view draws, the ids a checkpoint
///     addresses - comes from reading the document itself.</para>
///     <para>THE AGENT NAME IS WHAT A SESSION NODE IS ASKED BY. The runtime invokes an agent by
///     the name the document gives it and never passes the action id to that seam, so the name is
///     the only handle that seam carries back to the action that asked for it.</para>
///     <para>A DECLARED NODE IS NOT NECESSARILY A REACHABLE ONE. An action written at the
///     document's root is parsed and never executed: the runtime builds one executor for the
///     document and reaches only the actions inside a conversation-start trigger or a declared
///     trigger. <see cref="Reachable"/> is what separates the two, so a caller can refuse a
///     document that declares work it will never do.</para></summary>
/// <param name="ActionId">The action's id, or the empty string when the document gives none.
///     </param>
/// <param name="Kind">The action's kind token, or the empty string when it gives none.</param>
/// <param name="Position">The action's 1-based position in document order.</param>
/// <param name="AgentName">The agent the action names, or the empty string when it names none.
///     </param>
/// <param name="Reachable">True when the action sits in a scope the runtime builds an executor
///     for.</param>
public sealed record WorkflowNode(string ActionId, string Kind, int Position, string AgentName,
    bool Reachable)
{
  /// <summary>The action whose branch this node sits in, or the empty string when it sits
  ///     directly in an executable scope.
  ///     <para>THIS IS WHAT MAKES A BRANCH VISIBLE. A condition group's taken and untaken
  ///     branches declare different nodes, and document order alone cannot say which branch a
  ///     node belongs to - so a reader that draws the branches apart needs the enclosing
  ///     action, not just the sequence.</para></summary>
  public string ParentActionId { get; init; } = string.Empty;

  /// <summary>Which branch of <see cref="ParentActionId"/> this node sits in: <c>body</c> for
  ///     the action's own action list, <c>else</c> for its else list, or the branch's declared
  ///     id for one arm of a condition group. Empty when the node has no enclosing action.
  ///     </summary>
  public string Branch { get; init; } = string.Empty;

  /// <summary>True when this node has an id and a kind, so it names something the runtime can
  ///     execute.</summary>
  public bool IsRunnable =>
      Reachable && !string.IsNullOrWhiteSpace(ActionId) && !string.IsNullOrWhiteSpace(Kind);

  /// <summary>True when this node is one arm of a branch rather than a step in a plain
  ///     sequence.</summary>
  public bool IsInBranch => ParentActionId.Length > 0;
}

/// <summary>The shape a workflow document declares: its name and its nodes in document order.
///     <para>THIS IS THE DOMAIN'S OWN READING OF A DOCUMENT, produced by the validator seam and
///     carried on the report. A capability provider that has to answer 'what does this document
///     declare' - to refuse a start with no runnable node, to render a graph, to name the nodes a
///     run reached - reads this rather than re-parsing YAML, so the document's shape has one
///     reader.</para>
///     <para>AN EMPTY NODE LIST IS A VALID SHAPE. A document that declares no action is
///     well-formed and has nothing to run; whether that is acceptable is the caller's question,
///     not this record's.</para></summary>
/// <param name="Name">The document's name, or null when it declares none.</param>
/// <param name="Nodes">Every node the document declares, in document order.</param>
public sealed record WorkflowShape(string? Name, IReadOnlyList<WorkflowNode> Nodes)
{
  /// <summary>A shape with no nodes.</summary>
  public static WorkflowShape Empty { get; } = new(null, []);

  /// <summary>True when the document declares a node the runtime will actually execute.
  ///     <para>A NODE RUNS WHEN IT SITS IN AN EXECUTABLE SCOPE, HAS AN ID AND HAS A KIND. A
  ///     document made only of root-level actions would start a run that does nothing, which is
  ///     the failure this answers.</para></summary>
  public bool HasRunnableNode => Nodes.Any(node => node.IsRunnable);

  /// <summary>The nodes the runtime will never reach: declared, and outside every executable
  ///     scope.</summary>
  public IReadOnlyList<WorkflowNode> Unreachable => [.. Nodes.Where(node => !node.Reachable)];

  /// <summary>The node an agent name resolves to, or null when no node names that agent.
  ///     <para>THE FIRST MATCH WINS, in document order, because a name several actions share
  ///     has no better answer than the order the document lists them in.</para></summary>
  /// <param name="agentName">The agent name the runtime reported.</param>
  public WorkflowNode? NodeForAgent(string? agentName) =>
      string.IsNullOrWhiteSpace(agentName)
          ? null
          : Nodes.FirstOrDefault(node =>
              string.Equals(node.AgentName, agentName, StringComparison.Ordinal));
}
