namespace eThangAgent.HookDomain;

/// <summary>Read-only facts about the turn a hook runs at. A hook script reads these;
///     it cannot mutate the turn through this record.</summary>
public sealed record HookTurn(string Outcome, int Iteration, int MessageCount)
{
  /// <summary>The turn's state at the hook point: "starting" before the first model call,
  ///     "success" or "failure" after the turn settles.</summary>
  public string Outcome { get; } = Outcome;

  /// <summary>How many model calls the turn made so far.</summary>
  public int Iteration { get; } = Iteration;

  /// <summary>How many messages the conversation holds at the hook point.</summary>
  public int MessageCount { get; } = MessageCount;
}
