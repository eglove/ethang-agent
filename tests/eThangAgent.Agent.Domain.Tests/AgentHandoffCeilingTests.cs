using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>The context ceiling hands the work to a successor (plan #249). At or above the
///     policy's ceiling the loop appends the handoff instruction once, marks the turn, and
///     waits: a launch that succeeds ends the turn, and an answer without one prunes the
///     middle of the conversation and continues. Compaction is gone - nothing here calls a
///     model to summarize.</summary>
public class AgentHandoffCeilingTests
{
  private static readonly ModelConfig Config =
      ModelConfig.Create("test-model", 100, 0.5f, 1_000_000).Value!;

  private const int LargeWindow = 1_000_000;

  /// <summary>Reports one fixed pressure reading at the Large policy's 60% ceiling.</summary>
  private sealed class CeilingMonitor(int window, double utilization, int reportedTokens)
      : IContextMonitor
  {
    public ContextStatus Status { get; set; } =
        new(reportedTokens, reportedTokens, 0, window, utilization);

    public ContextBreakdown? Breakdown => null;

    public void OnRequestUsage(TokenUsage usage, ContextComposition composition)
    {
    }
  }

  /// <summary>One iteration per queued response.</summary>
  private sealed class ScriptedProvider(params ModelResponse[] responses) : IModelProvider
  {
    private readonly Queue<ModelResponse> _responses = new(responses);

    public int Calls { get; private set; }

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request,
        CancellationToken ct = default)
    {
      Calls++;
      return Task.FromResult(Result.Success(_responses.Count > 0
          ? _responses.Dequeue()
          : new ModelResponse("done", [])));
    }

    public Task<Result<ModelResponse>> SendStreamingAsync(ModelConfig config, ModelRequest request,
        Action<string>? onContentDelta = null, Action<string>? onReasoningDelta = null,
        CancellationToken ct = default)
        => SendAsync(config, request, ct);
  }

  /// <summary>Six exchange groups of 300,000 characters behind a small protected head: against
  ///     the 1,000,000-token window the pruner keeps the last groups and evicts the rest.</summary>
  private static Conversation Evictable()
  {
    Conversation conversation = new();
    conversation.Seed([new Message(Role.User, "task", DateTimeOffset.UtcNow)]);
    for (int i = 0; i < 6; i++)
    {
      conversation.Seed(
      [
          new Message(Role.User, new string((char)('a' + i), 300_000), DateTimeOffset.UtcNow),
          new Message(Role.Assistant, "done " + (char)('a' + i), DateTimeOffset.UtcNow),
      ]);
    }

    return conversation;
  }

  private static IReadOnlyList<Message> Lines(Conversation conversation, string prefix)
      => [.. conversation.Messages.Where(m => m.Role is Role.System
          && m.Content.StartsWith(prefix, StringComparison.Ordinal))];

  /// <summary>The launch call the model makes, as the wire shape the tool registry sees.</summary>
  private static ModelResponse LaunchCall(string prompt) => new(null,
      [new ToolCallRequest("call_1", "agent.launch",
          "{\"prompt\":\"" + prompt + "\"}")]);

  [Fact]
  public void HandoffInstruction_NamesTheAct_AndStatesThePromptBecomesTheFirstTurn()
  {
    Assert.Contains("agent.launch", HandoffInstruction.Text, StringComparison.Ordinal);
    Assert.Contains("becomes the new agent's first turn", HandoffInstruction.Text,
        StringComparison.Ordinal);
  }

  [Fact]
  public async Task Ceiling_AppendsTheInstructionOnce_AndTheTurnContinues()
  {
    // Two iterations at the same 61% pressure: exactly one instruction, because the
    // ledger's flag is the guard rather than a per-iteration decision.
    CeilingMonitor monitor = new(LargeWindow, 61.0, 610_000);
    ScriptedProvider provider = new(
        new ModelResponse(null, [new ToolCallRequest("c1", "echo", "{}")]),
        new ModelResponse("done", []));
    Conversation conversation = Evictable();
    Agent agent = new(provider, conversation, Config,
        new ToolRegistry([new FakeTool("echo", "ok")]),
        new AgentOptions { ContextMonitor = monitor });

    _ = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    _ = Assert.Single(Lines(conversation, "[context handoff:"));
    // Three iterations: the tool call, the answer the fallback pruned and continued past, and
    // the answer that ended the turn once the fallback had already run.
    Assert.Equal(3, provider.Calls);
  }

  [Fact]
  public async Task Ceiling_WithASuccessfulLaunch_EndsTheTurn_AndRecordsTheNewId()
  {
    AgentId created = AgentId.NewId();
    CeilingMonitor monitor = new(LargeWindow, 61.0, 610_000);
    ScriptedProvider provider = new(LaunchCall("finish the parser and run the tests"));
    Conversation conversation = Evictable();
    Agent agent = new(provider, conversation, Config,
        new ToolRegistry([new LaunchTool(created)]),
        new AgentOptions { ContextMonitor = monitor });
    List<string> systemMessages = [];

    Result<string> result = await agent.SendMessage("go",
        new TurnCallbacks(OnSystemMessage: systemMessages.Add),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal(1, provider.Calls); // the launch ended the turn, no second iteration
    Assert.Contains(Agent.HandoffLaunchedText, systemMessages);
    // The transcript keeps the whole exchange: the instruction, the call, its result, and
    // the line saying the work continues elsewhere.
    _ = Assert.Single(Lines(conversation, "[context handoff: this conversation"));
    _ = Assert.Single(Lines(conversation, Agent.HandoffLaunchedText));
    Assert.Contains(conversation.Messages, m => m.Role is Role.Tool
        && m.Content.Contains(created.ToString(), StringComparison.Ordinal));
  }

  [Fact]
  public async Task Ceiling_WithAnAnswerAndNoLaunch_PrunesAndContinuesTheTurn()
  {
    CeilingMonitor monitor = new(LargeWindow, 61.0, 610_000);
    ScriptedProvider provider = new(
        new ModelResponse("I cannot continue.", []),
        new ModelResponse("done", []));
    Conversation conversation = Evictable();
    int before = conversation.Messages.Count;
    Agent agent = new(provider, conversation, Config, new ToolRegistry([]),
        new AgentOptions { ContextMonitor = monitor });
    List<string> systemMessages = [];

    Result<string> result = await agent.SendMessage("go",
        new TurnCallbacks(OnSystemMessage: systemMessages.Add),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal(2, provider.Calls); // the answer did not end the turn
    Assert.True(conversation.Messages.Count < before, "the prune really evicted");
    Assert.Contains(systemMessages, m => m.StartsWith(Agent.PruneNoticePrefix, StringComparison.Ordinal));
    Assert.Contains("the middle of the conversation was pruned",
        Assert.Single(Lines(conversation, Agent.PruneNoticePrefix)).Content,
        StringComparison.Ordinal);
    // The handoff is not requested again in the turn that fell back.
    _ = Assert.Single(Lines(conversation, "[context handoff: this conversation"));
  }

  [Fact]
  public async Task Ceiling_WithAFailedLaunch_KeepsTheHandoffRequested_AndTheModelMayAnswer()
  {
    CeilingMonitor monitor = new(LargeWindow, 61.0, 610_000);
    ScriptedProvider provider = new(
        LaunchCall("hand off"),
        new ModelResponse("the launch failed, so I am answering instead.", []),
        new ModelResponse("done", []));
    Conversation conversation = Evictable();
    Agent agent = new(provider, conversation, Config,
        new ToolRegistry([new LaunchTool(error: new DomainError("SessionRequestUnreachable",
            "no live turn can carry the request."))]),
        new AgentOptions { ContextMonitor = monitor });

    Result<string> result = await agent.SendMessage("go",
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    // The typed failure reached the model verbatim, and the answer that followed pruned
    // rather than ending the turn.
    Message failure = Assert.Single(conversation.Messages, m => m.Role is Role.Tool
        && m.Content.StartsWith("Error [SessionRequestUnreachable]", StringComparison.Ordinal));
    Assert.Contains("no live turn can carry the request.", failure.Content, StringComparison.Ordinal);
    _ = Assert.Single(Lines(conversation, Agent.PruneNoticePrefix));
    Assert.Equal(3, provider.Calls);
  }

  [Fact]
  public async Task BelowTheCeiling_NoInstructionIsAppended_AndTheTurnIsUnchanged()
  {
    CeilingMonitor monitor = new(LargeWindow, 55.0, 550_000);
    ScriptedProvider provider = new(new ModelResponse("done", []));
    Conversation conversation = Evictable();
    Agent agent = new(provider, conversation, Config, new ToolRegistry([]),
        new AgentOptions { ContextMonitor = monitor });

    _ = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.Empty(Lines(conversation, "[context handoff:"));
  }

  [Fact]
  public void HandoffLedger_IsScopedToItsPush_AndRestoresThePreviousOnDispose()
  {
    Assert.Null(HandoffLedger.Current);
    using (HandoffLedger.Push())
    {
      HandoffLedger ledger = HandoffLedger.Current!;
      Assert.False(ledger.IsHandoffTurn);
      ledger.RequestHandoff();
      Assert.True(ledger.IsHandoffTurn);
      Assert.Null(ledger.Launched);
      AgentId created = AgentId.NewId();
      ledger.RecordLaunch(created);
      Assert.Equal(created, ledger.Launched);
    }

    Assert.Null(HandoffLedger.Current);
  }

  /// <summary>The agent.launch tool as the loop's registry sees it: it records the launch on
  ///     the turn's ledger exactly as the capability provider does, and answers with the id
  ///     or the typed failure.</summary>
  private sealed class LaunchTool(AgentId? created = null, DomainError? error = null) : ITool
  {
    public ToolDefinition Definition { get; } =
        new("agent.launch", "start a sibling agent", []);

    public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
    {
      if (error is not null)
      {
        return Task.FromResult(new ToolResult($"Error [{error.Code}]: {error.Message}", true));
      }

      AgentId id = created ?? AgentId.NewId();
      HandoffLedger.Current?.RecordLaunch(id);
      return Task.FromResult(new ToolResult($"id={id} status=running", false));
    }
  }
}
