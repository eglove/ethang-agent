namespace eThangAgent.WorkflowDomain;

/// <summary>Where a run stands. Exactly six values: a run that has not begun, one in flight, one
///     halted at a node boundary, and the three ways it can stop.</summary>
public enum WorkflowRunStatus
{
  /// <summary>Created and not yet started.</summary>
  Pending,

  /// <summary>Advancing through the graph.</summary>
  Running,

  /// <summary>Halted at a node boundary with its checkpoint intact, so it can resume.</summary>
  Paused,

  /// <summary>Reached the end of the graph.</summary>
  Completed,

  /// <summary>A node failed, so the run stopped.</summary>
  Failed,

  /// <summary>Stopped on request.</summary>
  Cancelled,
}

/// <summary>The one place a stored run status is checked. A value outside
///     <see cref="WorkflowRunStatus"/> is refused rather than rendered as a number.</summary>
public static class WorkflowRunStatuses
{
  /// <summary>Every defined member, in declaration order.</summary>
  public static IReadOnlyList<WorkflowRunStatus> All { get; } = [.. Enum.GetValues<WorkflowRunStatus>()];

  /// <summary>True when <paramref name="status"/> is a defined member.</summary>
  /// <param name="status">The status to check.</param>
  public static bool IsDefined(WorkflowRunStatus status) => Enum.IsDefined(status);

  /// <summary>True when the run can no longer advance: it completed, failed, or was cancelled.
  ///     </summary>
  /// <param name="status">The status to check.</param>
  public static bool IsTerminal(WorkflowRunStatus status) =>
      status is WorkflowRunStatus.Completed or WorkflowRunStatus.Failed or WorkflowRunStatus.Cancelled;

  /// <summary>Returns <paramref name="status"/> when it is defined, and refuses it otherwise
  ///     with a message naming the value and the allowed set.</summary>
  /// <param name="status">The status to check.</param>
  public static WorkflowRunStatus Require(WorkflowRunStatus status) =>
      IsDefined(status)
          ? status
          : throw new WorkflowInputException(
              $"{(int)status} is not a workflow run status; the allowed values are "
              + string.Join(", ", Enum.GetNames<WorkflowRunStatus>()) + ".");
}
