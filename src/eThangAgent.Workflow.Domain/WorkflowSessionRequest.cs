namespace eThangAgent.WorkflowDomain;

/// <summary>What a session node asks the harness to launch.
///     <para>A BLANK PROMPT IS REFUSED, naming the field. A session launched with nothing to do
///     would settle without evidence and fail the completion gate for a reason that has nothing
///     to do with the work.</para>
///     <para><see cref="PredecessorSessionId"/> NAMES THE SESSION THAT RAN THE PREVIOUS NODE, so
///     a node can be handed the work it continues. <see cref="MaxConcurrency"/> travels with the
///     request because the limit belongs to the workflow, and the launcher is what enforces it.
///     </para></summary>
/// <param name="Prompt">What the session is asked to do. Non-blank.</param>
/// <param name="Label">The cell label the session opens under.</param>
/// <param name="PredecessorSessionId">The session that ran the previous node, or null.</param>
/// <param name="MaxConcurrency">How many sessions this workflow may run at once; at least 1.
///     </param>
public sealed record WorkflowSessionRequest(
    string Prompt,
    string Label,
    string? PredecessorSessionId,
    int MaxConcurrency)
{
  /// <summary>Builds a request, refusing a blank prompt or label and a concurrency below 1.
  ///     <para>A null <paramref name="maxConcurrency"/> takes
  ///     <see cref="WorkflowDefinition.DefaultMaxConcurrency"/>; a supplied value below 1 is
  ///     refused, naming the value.</para></summary>
  /// <param name="prompt">What the session is asked to do.</param>
  /// <param name="label">The cell label.</param>
  /// <param name="predecessorSessionId">The previous node's session, or null.</param>
  /// <param name="maxConcurrency">Optional concurrency limit; null takes the default.</param>
  public static WorkflowSessionRequest New(string? prompt, string? label,
      string? predecessorSessionId, int? maxConcurrency)
  {
    string checkedPrompt = string.IsNullOrWhiteSpace(prompt)
        ? throw new WorkflowInputException(
            "a session request needs a prompt; the prompt was blank.")
        : prompt;
    string checkedLabel = string.IsNullOrWhiteSpace(label)
        ? throw new WorkflowInputException(
            "a session request needs a label; the label was blank.")
        : label.Trim();
    int limit = maxConcurrency is { } supplied
        ? RequireConcurrency(supplied)
        : WorkflowDefinition.DefaultMaxConcurrency;
    return new WorkflowSessionRequest(checkedPrompt, checkedLabel, predecessorSessionId, limit);
  }

  /// <summary>Returns <paramref name="maxConcurrency"/> when it is at least 1, and refuses it
  ///     otherwise with a message naming the value.</summary>
  /// <param name="maxConcurrency">The limit to check.</param>
  public static int RequireConcurrency(int maxConcurrency) =>
      maxConcurrency < 1
          ? throw new WorkflowInputException(
              $"maxConcurrency is {maxConcurrency}; it must be at least 1, where 1 means one session at a time.")
          : maxConcurrency;
}
