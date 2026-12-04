namespace eThangAgent.WorkflowDomain;

/// <summary>The ordered record of the calls one run has settled: what a replay reads to decide
///     which calls to skip and which to execute.
///     <para>THE ORDER IS THE SCRIPT'S, NOT THE CLOCK'S. A replay re-executes the script from the
///     top and walks this journal forward as it matches each call to its row, so the sequence is
///     what aligns a run with the script that produced it. A row whose id the script no longer
///     reaches is never consulted, which is why an edited script can still replay: the calls it
///     still makes find their rows, and the ones it no longer makes are simply not asked for.
///     </para>
///     <para>A ROW IS REPLACED, NOT APPENDED, WHEN ITS CALL RE-RUNS. A call recorded as failed
///     re-executes on resume, and the record must show where that call stands now rather than
///     every attempt it made - the same rule a node state follows.</para>
///     <para>IMMUTABLE. Every mutation returns a copy.</para></summary>
public sealed record WorkflowJournal
{
  /// <summary>No recorded calls: the journal a run starts with.</summary>
  public static WorkflowJournal Empty { get; } = new();

  private WorkflowJournal() => Steps = [];

  private WorkflowJournal(IReadOnlyList<WorkflowStepState> steps) => Steps = steps;

  /// <summary>Every recorded call, in the order the script reached them.</summary>
  public IReadOnlyList<WorkflowStepState> Steps { get; }

  /// <summary>Builds a journal over <paramref name="steps"/>, refusing a blank or duplicated
  ///     step id.
  ///     <para>A DUPLICATE ID IS REFUSED HERE AS WELL AS AT VALIDATION, because a journal is
  ///     also built from stored rows: two rows for one id would make a replay's answer depend on
  ///     which one it happened to read first.</para></summary>
  /// <param name="steps">The recorded calls, in order.</param>
  public static WorkflowJournal Of(IEnumerable<WorkflowStepState> steps)
  {
    ArgumentNullException.ThrowIfNull(steps);
    List<WorkflowStepState> ordered = [];
    HashSet<string> seen = [];
    foreach (WorkflowStepState step in steps)
    {
      ArgumentNullException.ThrowIfNull(step);
      if (!seen.Add(step.StepId))
      {
        throw new WorkflowInputException(
            $"the step id '{step.StepId}' appears twice in one journal; a step id names one call.");
      }

      ordered.Add(step);
    }

    return new WorkflowJournal(ordered);
  }

  /// <summary>The row recorded for <paramref name="stepId"/>, or null when the call has not
  ///     been recorded.</summary>
  /// <param name="stepId">The call's id.</param>
  public WorkflowStepState? Find(string stepId) =>
      Steps.FirstOrDefault(step => string.Equals(step.StepId, stepId, StringComparison.Ordinal));

  /// <summary>True when <paramref name="stepId"/> is recorded as having succeeded, so a replay
  ///     answers from the record instead of running the body again.</summary>
  /// <param name="stepId">The call's id.</param>
  public bool IsReplayable(string stepId) => Find(stepId) is { IsSucceeded: true };

  /// <summary>Records <paramref name="step"/>, replacing any row already recorded for its id.
  ///     </summary>
  /// <param name="step">The state to record.</param>
  public WorkflowJournal Record(WorkflowStepState step)
  {
    ArgumentNullException.ThrowIfNull(step);
    List<WorkflowStepState> steps = [.. Steps];
    int at = steps.FindIndex(existing =>
        string.Equals(existing.StepId, step.StepId, StringComparison.Ordinal));
    if (at >= 0)
    {
      steps[at] = step;
    }
    else
    {
      steps.Add(step);
    }

    return new WorkflowJournal(steps);
  }

  /// <summary>The first call recorded as failed, in script order, or null when none is.
  ///     <para>IT ANSWERS WHERE A REPLAY STANDS. A journal whose last settled call failed is a
  ///     run that stopped there, so a replay that reaches a call the journal does not have has
  ///     passed the point the run died and is out of alignment with it.</para></summary>
  public WorkflowStepState? FirstFailure => Steps.FirstOrDefault(step => step.IsFailed);

  /// <summary>True when the call <paramref name="stepId"/> sits after a recorded failure in the
  ///     journal's own order, so a replay reaching it has skipped past the point the run stopped.
  ///     </summary>
  /// <param name="stepId">The call the replay has reached.</param>
  public bool IsAfterAFailure(string stepId)
  {
    int at = Steps.ToList().FindIndex(step =>
        string.Equals(step.StepId, stepId, StringComparison.Ordinal));
    int failure = Steps.ToList().FindIndex(step => step.IsFailed);
    return failure >= 0 && at > failure;
  }
}
