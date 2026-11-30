namespace eThangAgent.Roslyn.ACL;

/// <summary>The refusal a spawned command gets during a context-handoff turn.
///     <para>WHY IT IS A SCRIPT-GLOBAL GUARD AND NOT A CAPABILITY: <c>Shell</c> is a script
///     global, not a capability action, so narrowing the capability registry does not reach
///     it. Without this the model keeps working through Shell while being told to hand the
///     work off.</para>
///     <para>IT LIVES IN THIS ASSEMBLY because this is where the spawn happens: the ACL owns
///     the refusal, and the Agent Domain never learns that a process exists.</para></summary>
public static class HandoffTurn
{
  /// <summary>The refusal sentence a handoff turn's Shell call carries on stderr.</summary>
  public const string Refusal =
      "Error [HandoffTurn]: this turn is a context handoff - no command may be spawned."
      + " Write your handoff and call agent.launch: the 'prompt' you pass becomes the new"
      + " agent's first turn.";
}
