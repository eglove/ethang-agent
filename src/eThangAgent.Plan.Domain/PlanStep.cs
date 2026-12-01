namespace eThangAgent.PlanDomain;

/// <summary>One ordered step of a plan: 1-based position, title, optional detail, and status.
///     <para><see cref="SessionId"/> names the session the harness launched to work this step,
///     or null while no session has been launched for it. It is how the runner knows which
///     session to retire when the step settles, and how it refuses to launch a second session
///     for a step that already has one.</para></summary>
public sealed record PlanStep(int Position, string Title, string? Detail, PlanStepStatus Status)
{
  /// <summary>The session launched to work this step, or null when none has been. Written by
  ///     the harness at launch time, never by the session itself: a session that named its own
  ///     owner could claim a step it was not started for.</summary>
  public string? SessionId { get; init; }

  /// <summary>Creates a new step in the default Pending state; trims the title, rejects empties.</summary>
  public static PlanStep New(int position, string title, string? detail)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(title);
    return new PlanStep(position, title.Trim(), detail, PlanStepStatus.Pending);
  }
}
