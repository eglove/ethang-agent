using System.Globalization;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>One node of a run's graph, as the Workflows view draws it: the action the document
///     declares, where it sits, and where the run has reached.
///     <para>THE SHAPE COMES FROM THE DOCUMENT AND THE STATE ONLY DECORATES IT. A node the run
///     has not reached has no state row at all, so a graph built from node states would omit
///     the work still to come - and a graph that shrinks as a run advances is worse than no
///     graph. Every node the document declares is drawn; <see cref="Status"/> is Pending for
///     the ones nothing has recorded.</para>
///     <para>READ-ONLY BY CONSTRUCTION (D5). There is no edit command and no mutable field: the
///     YAML is the artifact, and a second editable representation would drift from it.</para>
///     </summary>
internal sealed record WorkflowNodeViewModel
{
  /// <summary>The node's action id, which is its identity in the document and in a checkpoint.
  ///     </summary>
  public required string ActionId { get; init; }

  /// <summary>The action's kind token, as the document spells it.</summary>
  public required string Kind { get; init; }

  /// <summary>The action's 1-based position in document order.</summary>
  public required int Position { get; init; }

  /// <summary>The agent the action names, or the empty string when it names none.</summary>
  public required string AgentName { get; init; }

  /// <summary>Where the run has reached, or Pending for a node nothing has recorded.</summary>
  public required WorkflowNodeStatus Status { get; init; }

  /// <summary>The action whose branch this node sits in, or the empty string.</summary>
  public string ParentActionId { get; init; } = string.Empty;

  /// <summary>Which branch of <see cref="ParentActionId"/> this node sits in, or empty.
  ///     </summary>
  public string Branch { get; init; } = string.Empty;

  /// <summary>True when the action sits in a scope the runtime builds an executor for. A node
  ///     that does not is drawn, marked, and never runs.</summary>
  public bool Reachable { get; init; } = true;

  /// <summary>What the node produced or why it failed, or null.</summary>
  public string? Detail { get; init; }

  /// <summary>How many enclosing branches this node sits inside: 0 for a step in an executable
  ///     scope's own sequence, 1 for one arm of a branch, and deeper for a nested one. The view
  ///     indents by it, so an alternative reads as an alternative.</summary>
  public int Depth { get; init; }

  /// <summary>The branch this node's own group was declared in, or empty. The view labels the
  ///     group so two arms of one condition are distinguishable.</summary>
  public string BranchLabel { get; init; } = string.Empty;

  /// <summary>True when this node sits in a branch the run has already passed over: the
  ///     condition settled and nothing in this arm ran. The view dims it rather than hiding it,
  ///     because a hidden branch makes the graph lie about the document.</summary>
  public bool IsUntakenBranch { get; init; }

  /// <summary>The nodes that feed this one, as a caption. Empty for a node nothing feeds.
  ///     </summary>
  public string Incoming { get; init; } = string.Empty;

  /// <summary>The node's caption: its action id, which is the name the document gave it.
  ///     </summary>
  public string DisplayName => ActionId.Length > 0
      ? ActionId
      : string.Create(CultureInfo.InvariantCulture, $"(action {Position})");

  /// <summary>The node's second line: its kind and the agent it asks, when it asks one.
  ///     <para>THE AGENT IS NAMED BECAUSE IT IS WHAT A SESSION NODE IS ASKED BY, so a reader
  ///     scanning the graph can tell a deterministic action from one that launches a session.
  ///     </para></summary>
  public string Subtitle => AgentName.Length > 0
      ? string.Create(CultureInfo.InvariantCulture, $"{Kind} \u00B7 {AgentName}")
      : Kind;

  /// <summary>The status as one word, for the box's own label.</summary>
  public string StatusText => Status.ToString();

  /// <summary>True while the node is in flight, which the view draws differently from a
  ///     settled node.</summary>
  public bool IsRunning => Status == WorkflowNodeStatus.Running;

  /// <summary>True once the node can no longer change.</summary>
  public bool IsSettled => Status is WorkflowNodeStatus.Succeeded
      or WorkflowNodeStatus.Failed
      or WorkflowNodeStatus.Skipped;

  /// <summary>True when the node finished and counted as done. Distinct from
  ///     <see cref="IsSettled"/>, which a failure also satisfies: a view that drew both alike
  ///     would hide the node that stopped the run.</summary>
  public bool IsSucceeded => Status == WorkflowNodeStatus.Succeeded;

  /// <summary>True for a node the run has not reached, which the view draws dimmed rather than
  ///     omitting.</summary>
  public bool IsUnreached => Status == WorkflowNodeStatus.Pending;

  /// <summary>True when the node is one arm of a branch.</summary>
  public bool IsInBranch => ParentActionId.Length > 0;

  /// <summary>True when the node sits outside every executable scope: declared, drawn, and
  ///     never run.</summary>
  public bool IsUnreachable => !Reachable;

  /// <summary>True when the node settled as refused, which fails the run and must not read like
  ///     a node that merely finished.</summary>
  public bool IsFailed => Status == WorkflowNodeStatus.Failed;

  /// <summary>Draws one node of a run: the document's declaration, decorated with whatever
  ///     state the run recorded for that action id.
  ///     <para>A NODE WITH NO STATE ROW IS PENDING, not missing. <see cref="WorkflowNodeState.Unreached"/>
  ///     is the same fact the store would write, so the two paths cannot disagree.</para>
  ///     </summary>
  /// <param name="node">The document's declaration.</param>
  /// <param name="state">The run's state for that action id, or null when it has none.</param>
  public static WorkflowNodeViewModel For(WorkflowNode node, WorkflowNodeState? state)
  {
    ArgumentNullException.ThrowIfNull(node);
    return new WorkflowNodeViewModel
    {
      ActionId = node.ActionId,
      Kind = node.Kind,
      Position = node.Position,
      AgentName = node.AgentName,
      Status = state?.Status ?? WorkflowNodeStatus.Pending,
      ParentActionId = node.ParentActionId,
      Branch = node.Branch,
      Reachable = node.Reachable,
      Detail = state?.Detail,
    };
  }
}
