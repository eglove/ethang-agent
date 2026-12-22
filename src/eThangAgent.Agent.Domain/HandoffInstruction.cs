namespace eThangAgent.AgentDomain;

/// <summary>The verbatim instruction the loop appends at the context ceiling: the one
///     statement of what the turn may now do and why. It names the single act available
///     (agent.launch) and states that the launch prompt becomes the new agent's first
///     turn, because a handoff that did not say so would be written as a summary rather
///     than as the work.</summary>
public static class HandoffInstruction
{
  public const string Text =
      "[context handoff: this conversation has reached its context ceiling and cannot carry"
      + " the work any further. Write your handoff now and call agent.launch with it: the"
      + " 'prompt' you pass becomes the new agent's first turn, so state what the work is,"
      + " what is already done, what is verified, and exactly what remains. Pass requestedBy"
      + " \"self\": the harness replaces your cell with the new agent's, so the work continues"
      + " in the same place. agent.launch is the only action available this turn. If you answer"
      + " without launching, the harness prunes the middle of this conversation and the work"
      + " continues here.]";
}
