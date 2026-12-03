namespace eThangAgent.WorkflowDomain;

/// <summary>Where one node of a run stands. Exactly five values.</summary>
public enum WorkflowNodeStatus
{
  /// <summary>Not yet reached.</summary>
  Pending,

  /// <summary>In flight.</summary>
  Running,

  /// <summary>Finished and counted as done.</summary>
  Succeeded,

  /// <summary>Finished and refused, which fails the run.</summary>
  Failed,

  /// <summary>Deliberately not run: an untaken branch, or a node the run stepped past.</summary>
  Skipped,
}

/// <summary>The one place a stored node status is checked. A value outside
///     <see cref="WorkflowNodeStatus"/> is refused rather than rendered as a number.
///     </summary>
public static class WorkflowNodeStatuses
{
  /// <summary>Every defined member, in declaration order.</summary>
  public static IReadOnlyList<WorkflowNodeStatus> All { get; } = [.. Enum.GetValues<WorkflowNodeStatus>()];

  /// <summary>True when <paramref name="status"/> is a defined member.</summary>
  /// <param name="status">The status to check.</param>
  public static bool IsDefined(WorkflowNodeStatus status) => Enum.IsDefined(status);

  /// <summary>Returns <paramref name="status"/> when it is defined, and refuses it otherwise
  ///     with a message naming the value and the allowed set.</summary>
  /// <param name="status">The status to check.</param>
  public static WorkflowNodeStatus Require(WorkflowNodeStatus status) =>
      IsDefined(status)
          ? status
          : throw new WorkflowInputException(
              $"{(int)status} is not a workflow node status; the allowed values are "
              + string.Join(", ", Enum.GetNames<WorkflowNodeStatus>()) + ".");
}
