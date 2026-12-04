namespace eThangAgent.WorkflowDomain;

/// <summary>What kind of fact a graph event carries.</summary>
public enum WorkflowGraphEventKind
{
  /// <summary>The run began advancing.</summary>
  RunStarted,

  /// <summary>A node began.</summary>
  NodeStarted,

  /// <summary>A node settled as done.</summary>
  NodeSucceeded,

  /// <summary>A node settled as refused.</summary>
  NodeFailed,

  /// <summary>A node was deliberately not run.</summary>
  NodeSkipped,

  /// <summary>A node emitted a message for a person to read.
  ///     <para>IT IS NOT A STATUS. A node that speaks is still the node it was, so a reader that
  ///     treated this as progress would report a node settling twice. The text travels on
  ///     <see cref="WorkflowGraphEvent.Detail"/>.</para></summary>
  NodeSpoke,

  /// <summary>The run reached the end of the graph.</summary>
  RunCompleted,

  /// <summary>The run stopped on a fault.</summary>
  RunFailed,

  /// <summary>The run halted at a node boundary and can resume.</summary>
  RunPaused,

  /// <summary>The run stopped on request.</summary>
  RunCancelled,

  /// <summary>The runtime checkpointed the run at a superstep boundary.</summary>
  Checkpointed,
}

/// <summary>One fact a run produced, as the domain sees it.
///     <para>THE RUNTIME'S OWN EVENT TYPES STAY IN THE ACL. The mapper there translates each of
///     them into this record, so a view model or a publisher reacts to a fact it can name rather
///     than to a type it would have to reference the runtime to understand.</para></summary>
/// <param name="RunId">The run the fact belongs to.</param>
/// <param name="Kind">What kind of fact this is.</param>
/// <param name="ActionId">The node the fact belongs to, or null for a run-level fact.</param>
/// <param name="Detail">What happened, or null when the kind says it.</param>
/// <param name="At">When it happened.</param>
public sealed record WorkflowGraphEvent(
    int RunId,
    WorkflowGraphEventKind Kind,
    string? ActionId,
    string? Detail,
    DateTimeOffset At)
{
  /// <summary>Builds a run-level fact.</summary>
  /// <param name="runId">The run the fact belongs to.</param>
  /// <param name="kind">What kind of fact this is.</param>
  /// <param name="detail">What happened, or null.</param>
  /// <param name="at">When it happened.</param>
  public static WorkflowGraphEvent Run(int runId, WorkflowGraphEventKind kind, string? detail,
      DateTimeOffset at) =>
      new(runId, kind, null, detail, at);

  /// <summary>Builds a node-level fact.</summary>
  /// <param name="runId">The run the fact belongs to.</param>
  /// <param name="kind">What kind of fact this is.</param>
  /// <param name="actionId">The node the fact belongs to.</param>
  /// <param name="detail">What happened, or null.</param>
  /// <param name="at">When it happened.</param>
  public static WorkflowGraphEvent Node(int runId, WorkflowGraphEventKind kind, string actionId,
      string? detail, DateTimeOffset at) =>
      new(runId, kind, actionId, detail, at);

  /// <summary>True when the fact is about one node rather than the run.</summary>
  public bool IsNodeEvent => ActionId is not null;
}
