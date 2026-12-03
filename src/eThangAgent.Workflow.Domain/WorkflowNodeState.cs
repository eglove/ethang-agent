namespace eThangAgent.WorkflowDomain;

/// <summary>Where one node of one run stands, keyed by the node's action id.
///     <para>THE ACTION ID IS THE NODE'S IDENTITY. A checkpoint recorded against an id keeps
///     addressing that node for as long as the id is unchanged, so renaming an id in the YAML
///     is a different node and a checkpoint taken before the rename no longer covers it.</para>
///     <para>THE STORE REHYDRATES THROUGH <see cref="Checked"/>, which refuses a blank action id
///     or a status outside <see cref="WorkflowNodeStatus"/> rather than rendering a corrupt row
///     as a number.</para></summary>
/// <param name="ActionId">The node's action id, as the YAML spells it.</param>
/// <param name="Status">Where the node stands.</param>
/// <param name="StartedAt">When the node began, or null while it has not.</param>
/// <param name="EndedAt">When it settled, or null while it has not.</param>
/// <param name="Detail">What the node produced or why it failed, or null.</param>
public sealed record WorkflowNodeState(
    string ActionId,
    WorkflowNodeStatus Status,
    DateTimeOffset? StartedAt,
    DateTimeOffset? EndedAt,
    string? Detail)
{
  /// <summary>Builds a Pending node state for a node the run has not reached.</summary>
  /// <param name="actionId">The node's action id.</param>
  public static WorkflowNodeState Unreached(string actionId) =>
      Checked(actionId, WorkflowNodeStatus.Pending, null, null, null);

  /// <summary>Builds a node state, refusing a blank action id or an undefined status.
  ///     <para>A refusal names the offending field, because the caller is usually a store
  ///     reading a row or a runner recording a fact and 'invalid input' tells neither what to
  ///     fix.</para></summary>
  /// <param name="actionId">The node's action id.</param>
  /// <param name="status">Where the node stands.</param>
  /// <param name="startedAt">When the node began, or null.</param>
  /// <param name="endedAt">When it settled, or null.</param>
  /// <param name="detail">What it produced or why it failed, or null.</param>
  public static WorkflowNodeState Checked(string? actionId, WorkflowNodeStatus status,
      DateTimeOffset? startedAt, DateTimeOffset? endedAt, string? detail)
  {
    string id = string.IsNullOrWhiteSpace(actionId)
        ? throw new WorkflowInputException("a node state needs an action id; the action id was blank.")
        : actionId;
    return new WorkflowNodeState(id, WorkflowNodeStatuses.Require(status), startedAt, endedAt, detail);
  }

  /// <summary>True once the node can no longer change: it succeeded, failed, or was skipped.
  ///     </summary>
  public bool IsSettled => Status is WorkflowNodeStatus.Succeeded
      or WorkflowNodeStatus.Failed
      or WorkflowNodeStatus.Skipped;
}
