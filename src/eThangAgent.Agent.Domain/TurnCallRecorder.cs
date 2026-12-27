using eThangAgent.ConversationDomain;
using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain;

/// <summary>One turn's recorder: it is where a tool call's outcome becomes part of the harness's
///     conversation, and where the turn's observers hear about it.
///     <para>THE CONVERSATION IS THE RECORD. The runtime keeps its own message list for the run it
///     is driving, but every later model call is built from <see cref="Conversation"/>, so a result
///     that is not written here is a result the model never sees.</para></summary>
internal sealed class TurnCallRecorder(Agent agent, Agent.TurnState state, TurnCallbacks? callbacks)
    : ITurnCallRecorder
{
  /// <summary>Counts one tool call this turn made.</summary>
  public void CountToolCall() => agent.LastTurnToolCalls++;

  /// <summary>The arguments the model sent for one call, verbatim.</summary>
  public string? ArgumentsForCall(string callId) => agent.ArgumentsForCall(callId);

  /// <summary>Binds the turn's read-freshness ledger to a tool that carries none yet.</summary>
  public ITool BindLedger(ITool tool)
  {
    ArgumentNullException.ThrowIfNull(tool);
    return tool is ILedgerBoundTool { HasLedger: false } ledgerTool
        ? ledgerTool.WithLedger(agent._readLedger)
        : tool;
  }

  /// <summary>Runs one resolved tool under the serving model's ambient scope, and counts
  ///     the call and its wall time into the turn's measurement.</summary>
  public async Task<ToolResult> RunToolAsync(string name, string arguments, ITool tool,
      CancellationToken ct)
  {
    long started = System.Diagnostics.Stopwatch.GetTimestamp();
    try
    {
      return await agent.ExecuteToolAsync(name, arguments, tool, ct).ConfigureAwait(false);
    }
    finally
    {
      state.ToolCalls++;
      state.ToolMs += (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }
  }

  /// <summary>Writes one call's result into the conversation, images included.</summary>
  public void RecordToolResult(string callId, ToolResult result)
      => agent.RecordToolResult(callId, result);

  /// <summary>Writes a refusal into the conversation so the model reads it on its next call.
  ///     </summary>
  public void RecordRefusal(string callId, string name, string refusal)
      => agent.RecordRefusal(callId, refusal);

  /// <summary>Answers a call the turn never ran with the synthetic interrupted result.</summary>
  public void RecordInterruptedCall(string callId, string name)
  {
    ArgumentNullException.ThrowIfNull(name);
    agent.RecordInterruptedCall(callId);
  }

  /// <summary>Repairs every unanswered call of the trailing batch.</summary>
  public void RepairInterruptedToolCalls() => agent.RepairInterruptedToolCalls();

  /// <summary>Appends the guard's stop line and reports the stop, so the turn fails with the
  ///     guard's own code rather than continuing to another model call.</summary>
  public void RecordRepeatGuardStop()
  {
    agent.RecordRepeatGuardStop(callbacks);
    state.RepeatGuardStopped = true;
  }

  /// <summary>Appends one loop-voice System line and reports it to the host.</summary>
  public void InjectSystemLine(string line) => agent.InjectSystemLine(line, callbacks);

  /// <summary>The over-provisioned nudge, or null when it must stay quiet.</summary>
  public string? BudgetNudgeLine(ToolResult result) => agent.BudgetNudgeLine(result);

  /// <summary>The serving model's context window in tokens, or null when it is unknown.</summary>
  public int? ContextWindowTokens => agent.ContextWindowTokens(state);

  /// <summary>True when the work has left this conversation.</summary>
  public bool TurnMustEnd => Agent.TurnMustEnd;
}
