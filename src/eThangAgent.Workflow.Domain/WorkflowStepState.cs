namespace eThangAgent.WorkflowDomain;

/// <summary>One recorded call of one run: the journal row a replay reads.
///     <para>THE STEP ID IS THE CALL'S IDENTITY. A replay re-executes the script from the top
///     and matches each call to its row by id, so renaming an id in the script is a different
///     call and the row recorded under the old id no longer covers it.</para>
///     <para>THE VALUE IS JSON, NEVER A LIVE OBJECT. A recorded value outlives the process that
///     produced it and the assembly that declared its type, so it is stored as the projected
///     JSON <see cref="Value"/> carries and read back through the shape it was written as.
///     </para>
///     <para>A FAILED ROW IS NOT A DEAD ROW. A call recorded as failed re-executes on resume -
///     that is the repair-then-resume contract - so a failure is a fact about the last attempt
///     rather than a verdict on the call.</para></summary>
/// <param name="StepId">The call's id, as the script spells it.</param>
/// <param name="Kind">Which workflow call recorded it.</param>
/// <param name="Status">Where the call stands.</param>
/// <param name="Value">The recorded value as JSON, or null when the call produced none.</param>
/// <param name="StartedAt">When the call began, or null while it has not.</param>
/// <param name="EndedAt">When it settled, or null while it has not.</param>
/// <param name="Detail">What the call produced or why it failed, or null.</param>
public sealed record WorkflowStepState(
    string StepId,
    WorkflowStepKind Kind,
    WorkflowNodeStatus Status,
    string? Value,
    DateTimeOffset? StartedAt,
    DateTimeOffset? EndedAt,
    string? Detail)
{
  /// <summary>Builds a step state, refusing a blank id, an undefined kind, or an undefined
  ///     status.
  ///     <para>A REFUSAL NAMES THE OFFENDING FIELD, because the caller is usually a store reading
  ///     a row or a replay recording a settle, and 'invalid input' tells neither what to fix.
  ///     </para></summary>
  /// <param name="stepId">The call's id.</param>
  /// <param name="kind">Which workflow call recorded it.</param>
  /// <param name="status">Where the call stands.</param>
  /// <param name="value">The recorded value as JSON, or null.</param>
  /// <param name="startedAt">When the call began, or null.</param>
  /// <param name="endedAt">When it settled, or null.</param>
  /// <param name="detail">What it produced or why it failed, or null.</param>
  public static WorkflowStepState Checked(string? stepId, WorkflowStepKind kind,
      WorkflowNodeStatus status, string? value, DateTimeOffset? startedAt, DateTimeOffset? endedAt,
      string? detail)
  {
    string id = string.IsNullOrWhiteSpace(stepId)
        ? throw new WorkflowInputException("a step state needs a step id; the step id was blank.")
        : stepId;
    return new WorkflowStepState(id, WorkflowStepKinds.Require(kind),
        WorkflowNodeStatuses.Require(status), value, startedAt, endedAt, detail);
  }

  /// <summary>True when the call is recorded as having produced its value, so a replay answers
  ///     from the record instead of running the body again.</summary>
  public bool IsSucceeded => Status == WorkflowNodeStatus.Succeeded;

  /// <summary>True when the last attempt at the call failed, so a replay runs the body again.
  ///     </summary>
  public bool IsFailed => Status == WorkflowNodeStatus.Failed;

  /// <summary>True once the call can no longer change: it succeeded, failed, or was skipped.
  ///     </summary>
  public bool IsSettled => Status is WorkflowNodeStatus.Succeeded
      or WorkflowNodeStatus.Failed
      or WorkflowNodeStatus.Skipped;
}
