using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>A recorder that keeps the turn's conversation in memory, so a test can drive the
///     invoker on its own: every result the invoker records is what a later model call would
///     read, and the loop-voice lines are collected rather than appended to a transcript.
///     <para>IT IS A RECORD, NOT A POLICY: nothing here resolves, refuses, budgets or guards, so a
///     test that asserts a decision is asserting the invoker's own.</para></summary>
internal sealed class RecordingRecorder : ITurnCallRecorder
{
  /// <summary>Every call's result, in the order the invoker recorded it: the call id, the name,
  ///     and the text the model would read.</summary>
  public List<(string CallId, string Name, string Content)> Results { get; } = [];

  /// <summary>Every loop-voice System line the invoker raised.</summary>
  public List<string> SystemLines { get; } = [];

  /// <summary>Every call the invoker answered with the synthetic interrupted result.</summary>
  public List<string> Interrupted { get; } = [];

  public int ToolCalls { get; private set; }

  public int Repairs { get; private set; }

  public bool StopRecorded { get; private set; }

  /// <summary>Set by a test to stand in for work that left the conversation mid-batch.</summary>
  public bool EndTurnAfterCall { get; set; }

  public void CountToolCall() => ToolCalls++;

  /// <summary>The arguments a test staged for a call id, so the invoker's own read is exercised.
  ///     </summary>
  public Dictionary<string, string> Arguments { get; } = [];

  public string? ArgumentsForCall(string callId)
      => Arguments.TryGetValue(callId, out string? arguments) ? arguments : null;

  public ITool BindLedger(ITool tool) => tool;

  public Task<ToolResult> RunToolAsync(string name, string arguments, ITool tool,
      CancellationToken ct) => tool.ExecuteAsync(new RawToolInput(name, arguments), ct);

  public void RecordToolResult(string callId, ToolResult result)
  {
    ArgumentNullException.ThrowIfNull(result);
    Results.Add((callId, string.Empty, result.Content));
  }

  public void RecordRefusal(string callId, string name, string refusal)
      => Results.Add((callId, name, refusal));

  public void RecordInterruptedCall(string callId, string name)
  {
    Interrupted.Add(callId);
    Results.Add((callId, name, Agent.InterruptedToolResult));
  }

  public void RepairInterruptedToolCalls() => Repairs++;

  public void RecordRepeatGuardStop() => StopRecorded = true;

  public void InjectSystemLine(string line) => SystemLines.Add(line);

  public string? BudgetNudgeLine(ToolResult result) => null;

  /// <summary>Set by a test to stand in for the serving model's context window; null means
  ///     unknown, which sizes a result against the flat ceiling alone.</summary>
  public int? ContextWindowTokens { get; set; }

  public bool TurnMustEnd => EndTurnAfterCall;
}
