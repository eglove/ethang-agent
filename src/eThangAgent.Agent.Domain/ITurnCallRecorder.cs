using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain;

/// <summary>What one tool call needs from the turn it belongs to: the conversation the result
///     enters, the ambient model a tool attributes its work to, and the loop-voice lines a call
///     can raise.
///     <para>THE INVOKER OWNS THE DECISION, THE RECORDER OWNS THE RECORD. Resolving, refusing,
///     budgeting and guarding are the invoker's; writing into the conversation and telling the
///     host are the turn's. Keeping them apart is what lets the invoker be driven on its own.
///     </para></summary>
public interface ITurnCallRecorder
{
  /// <summary>Counts one tool call this turn made.</summary>
  void CountToolCall();

  /// <summary>The arguments the model sent for one call, verbatim, or null when the turn holds no
  ///     call with that id. The runtime hands over a parsed dictionary, and a body that is not JSON
  ///     does not survive that round trip, so the recorded text is what a tool is given.</summary>
  string? ArgumentsForCall(string callId);

  /// <summary>Binds the turn's read-freshness ledger to a tool that carries none yet, so a
  ///     re-read inside the turn can elide what the model already holds.</summary>
  ITool BindLedger(ITool tool);

  /// <summary>Runs one resolved tool under the serving model's ambient scope, so a tool that
  ///     attributes its work names the model that actually ran and no other flow sees it.
  ///     </summary>
  Task<ToolResult> RunToolAsync(string name, string arguments, ITool tool, CancellationToken ct);

  /// <summary>Writes one call's result into the conversation, so the next model call carries it:
  ///     the text, plus one message part per attached image, so a screenshot or a rendered page
  ///     reaches the model rather than only the tool's words.
  ///     </summary>
  void RecordToolResult(string callId, ToolResult result);

  /// <summary>Writes a refusal into the conversation so the model reads it on its next call.
  ///     </summary>
  void RecordRefusal(string callId, string name, string refusal);

  /// <summary>Answers a call the turn never ran with the synthetic interrupted result, so the
  ///     conversation keeps one result per call.</summary>
  void RecordInterruptedCall(string callId, string name);

  /// <summary>Repairs every unanswered call of the trailing batch with the synthetic interrupted
  ///     result, so no later request carries a dangling call.</summary>
  void RepairInterruptedToolCalls();

  /// <summary>Appends the guard's stop line and reports the stop: the conversation ends on WHY
  ///     the turn stopped, never on a bare tool result.</summary>
  void RecordRepeatGuardStop();

  /// <summary>Appends one loop-voice System line to the conversation and reports it to the host.
  ///     </summary>
  void InjectSystemLine(string line);

  /// <summary>The over-provisioned nudge, or null when it must stay quiet.</summary>
  string? BudgetNudgeLine(ToolResult result);

  /// <summary>The serving model's context window in tokens, or null when it is unknown: the
  ///     bound a tool result is sized against.</summary>
  int? ContextWindowTokens { get; }

  /// <summary>True when the work has left this conversation: a launch the handoff asked for
  ///     started the successor, or a plan this session wrote has started.</summary>
  bool TurnMustEnd { get; }
}
