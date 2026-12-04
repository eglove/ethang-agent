namespace eThangAgent.WorkflowDomain;

/// <summary>Which workflow call recorded a step. Exactly four values: the calls that are
///     checkpoints.
///     <para><c>Value</c>, <c>Log</c> and <c>Fail</c> are absent because none of them is a
///     checkpoint: <c>Value</c> reads a record that already exists, <c>Log</c> is a progress line
///     with nothing to replay, and <c>Fail</c> never returns. A journal row exists to be replayed,
///     so a call with nothing to replay has no row.</para></summary>
public enum WorkflowStepKind
{
  /// <summary>A body that ran and produced a value.</summary>
  Step,

  /// <summary>A harness session that was launched and settled.</summary>
  Agent,

  /// <summary>A concurrent fan-out that fails the run on the first item that fails.</summary>
  Parallel,

  /// <summary>A concurrent fan-out that captures each item's failure as that item's outcome.
  ///     </summary>
  ParallelSettled,
}

/// <summary>The one place a stored step kind is checked. A value outside
///     <see cref="WorkflowStepKind"/> is refused rather than rendered as a number.</summary>
public static class WorkflowStepKinds
{
  /// <summary>Every defined member, in declaration order.</summary>
  public static IReadOnlyList<WorkflowStepKind> All { get; } = [.. Enum.GetValues<WorkflowStepKind>()];

  /// <summary>True when <paramref name="kind"/> is a defined member.</summary>
  /// <param name="kind">The kind to check.</param>
  public static bool IsDefined(WorkflowStepKind kind) => Enum.IsDefined(kind);

  /// <summary>Returns <paramref name="kind"/> when it is defined, and refuses it otherwise with
  ///     a message naming the value and the allowed set.</summary>
  /// <param name="kind">The kind to check.</param>
  public static WorkflowStepKind Require(WorkflowStepKind kind) =>
      IsDefined(kind)
          ? kind
          : throw new WorkflowInputException(
              $"{(int)kind} is not a workflow step kind; the allowed values are "
              + string.Join(", ", Enum.GetNames<WorkflowStepKind>()) + ".");
}
