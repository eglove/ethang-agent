using eThangAgent.SharedKernel;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>How one turn of a session ended, as a caller waiting on that session's work reads it.
///     <para>IT IS THE TURN'S OWN ANSWER, NOT THE ROW'S STATUS. A root session's row stays Running
///     between turns by design, so a caller that asked 'is this session's work over' can only be
///     answered by the turn: <see cref="AgentSessionViewModel.LaunchedTurnOutcome"/> completes when
///     the turn the session was launched with is done.</para>
///     <para>A FAILED TURN CARRIES ITS TYPED LINE, so the caller's node reports the same
///     <c>Error [code]: message</c> a reader of the transcript would see rather than a bare
///     'it failed'.</para></summary>
/// <param name="Succeeded">Whether the turn produced an answer.</param>
/// <param name="Text">The answer, or the failure line.</param>
internal sealed record TurnOutcome(bool Succeeded, string Text)
{
  /// <summary>The outcome a turn's own result states, or a named failure when the turn produced
  ///     no result at all (a faulted turn, or one whose stream sink faulted before an answer).
  ///     </summary>
  /// <param name="result">The turn's result, or null when it produced none.</param>
  public static TurnOutcome From(Result<string>? result) => result switch
  {
    null => Failed("the turn ended without producing an outcome."),
    { IsSuccess: true } answered => new TurnOutcome(true, answered.Value),
    _ => Failed($"Error [{result.Error.Code}]: {result.Error.Message}"),
  };

  /// <summary>A turn that did not produce an answer, stating why.</summary>
  /// <param name="reason">Why the turn produced nothing.</param>
  public static TurnOutcome Failed(string reason) => new(false, reason);
}
