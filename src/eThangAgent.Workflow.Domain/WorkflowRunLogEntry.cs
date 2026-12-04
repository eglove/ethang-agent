namespace eThangAgent.WorkflowDomain;

/// <summary>What kind of line a run's log carries.</summary>
public enum WorkflowRunLogKind
{
  /// <summary>The run began advancing.</summary>
  RunStarted,

  /// <summary>A step began.</summary>
  StepStarted,

  /// <summary>A step finished and counted as done.</summary>
  StepSucceeded,

  /// <summary>A step settled as refused.</summary>
  StepFailed,

  /// <summary>A step was deliberately not run.</summary>
  StepSkipped,

  /// <summary>A line the script itself wrote with <c>Workflow.Log</c>.</summary>
  Message,

  /// <summary>The run reached the end of its script.</summary>
  RunCompleted,

  /// <summary>The run stopped on a fault.</summary>
  RunFailed,

  /// <summary>The run halted at a step boundary and can resume.</summary>
  RunPaused,

  /// <summary>The run stopped on request.</summary>
  RunCancelled,
}

/// <summary>The one place a stored log kind is checked. A value outside
///     <see cref="WorkflowRunLogKind"/> is refused rather than rendered as a number.</summary>
public static class WorkflowRunLogKinds
{
  /// <summary>Every defined member, in declaration order.</summary>
  public static IReadOnlyList<WorkflowRunLogKind> All { get; } = [.. Enum.GetValues<WorkflowRunLogKind>()];

  /// <summary>True when <paramref name="kind"/> is a defined member.</summary>
  /// <param name="kind">The kind to check.</param>
  public static bool IsDefined(WorkflowRunLogKind kind) => Enum.IsDefined(kind);

  /// <summary>Returns <paramref name="kind"/> when it is defined, and refuses it otherwise with
  ///     a message naming the value and the allowed set.</summary>
  /// <param name="kind">The kind to check.</param>
  public static WorkflowRunLogKind Require(WorkflowRunLogKind kind) =>
      IsDefined(kind)
          ? kind
          : throw new WorkflowInputException(
              $"{(int)kind} is not a workflow run log kind; the allowed values are "
              + string.Join(", ", Enum.GetNames<WorkflowRunLogKind>()) + ".");
}

/// <summary>One line of one run's log: what the run reported as it advanced, in the order it
///     reported it.
///     <para>THE LOG IS APPEND-ONLY AND SURVIVES THE PROCESS. A run that is watched while it
///     executes and read again tomorrow must say the same thing both times, so a line is a
///     stored row rather than a transient event.</para>
///     <para>IT IS NOT THE JOURNAL. The journal is the replay's input - one row per settled
///     call, replaced when that call re-runs - and it exists so a resume can skip work. The log
///     is what a person reads, so it keeps every line including the ones the script wrote
///     itself and the ones a replay would never consult.</para></summary>
/// <param name="At">When the line was written.</param>
/// <param name="Kind">What kind of line this is.</param>
/// <param name="Text">What it says.</param>
/// <param name="StepId">The step the line is about, or null for a run-level line.</param>
public sealed record WorkflowRunLogEntry(
    DateTimeOffset At,
    WorkflowRunLogKind Kind,
    string Text,
    string? StepId)
{
  /// <summary>Builds a line, refusing a blank text and an undefined kind.
  ///     <para>A REFUSAL NAMES THE OFFENDING FIELD, because the caller is usually the publisher
  ///     translating a runtime fact, and 'invalid input' tells it nothing about what to fix.
  ///     </para></summary>
  /// <param name="at">When the line was written.</param>
  /// <param name="kind">What kind of line this is.</param>
  /// <param name="text">What it says.</param>
  /// <param name="stepId">The step the line is about, or null.</param>
  public static WorkflowRunLogEntry Checked(DateTimeOffset at, WorkflowRunLogKind kind,
      string? text, string? stepId)
  {
    string said = string.IsNullOrWhiteSpace(text)
        ? throw new WorkflowInputException("a run log line needs text; the text was blank.")
        : text;
    return new WorkflowRunLogEntry(at, WorkflowRunLogKinds.Require(kind), said, stepId);
  }

  /// <summary>True when the line reports a step that settled as refused, which the view marks so
  ///     a failure does not read like an ordinary line.</summary>
  public bool IsFailure => Kind is WorkflowRunLogKind.StepFailed or WorkflowRunLogKind.RunFailed;

  /// <summary>True when the line is about one step rather than the run.</summary>
  public bool IsStep => StepId is not null;
}
