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

  /// <summary>Stopped on a fault, with its journal intact, so it can resume.</summary>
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

  /// <summary>True when the run reached its end and nothing is left to do: it completed, or it
  ///     was cancelled on request.
  ///     <para>A FAILED RUN HAS NOT ENDED. Its journal records every call that settled before it
  ///     stopped, so resuming it continues from there - which is what recording a journal is
  ///     for.</para></summary>
  /// <param name="status">The status to check.</param>
  public static bool HasEnded(WorkflowRunStatus status) =>
      status is WorkflowRunStatus.Completed or WorkflowRunStatus.Cancelled;

  /// <summary>The status as a reader reads it: one lowercase word, never the enum's own
  ///     name.</summary>
  /// <param name="status">The status to word.</param>
  public static string Word(WorkflowRunStatus status) =>
      Require(status) switch
      {
        WorkflowRunStatus.Pending => "pending",
        WorkflowRunStatus.Running => "running",
        WorkflowRunStatus.Paused => "paused",
        WorkflowRunStatus.Completed => "completed",
        WorkflowRunStatus.Failed => "failed",
        WorkflowRunStatus.Cancelled => "cancelled",
        _ => throw new System.Diagnostics.UnreachableException(
            "Require refused every value outside the enum."),
      };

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
