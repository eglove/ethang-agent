namespace eThangAgent.WorkflowDomain;

/// <summary>One workflow row the store could not materialize, named so a listing can render a
///     marker instead of failing. The id is always known - it is read before the corrupt column -
///     and <paramref name="Reason"/> carries the store's own diagnosis.</summary>
/// <param name="WorkflowId">The id of the row that could not be read.</param>
/// <param name="Reason">Why the row could not be materialized.</param>
public sealed record CorruptWorkflowRow(int WorkflowId, string Reason);

/// <summary>The result of listing workflows: the readable definitions plus the rows that could
///     not be read. <see cref="Corrupt"/> is empty for a healthy workspace, so a caller that does
///     not care about corruption reads <see cref="Workflows"/> and ignores the rest.</summary>
/// <param name="Workflows">The definitions that could be read.</param>
/// <param name="Corrupt">The rows that could not.</param>
public sealed record WorkflowCatalog(
    IReadOnlyList<WorkflowDefinition> Workflows,
    IReadOnlyList<CorruptWorkflowRow> Corrupt)
{
  /// <summary>An empty catalog: no workflows, nothing corrupt.</summary>
  public static WorkflowCatalog Empty { get; } = new([], []);
}
