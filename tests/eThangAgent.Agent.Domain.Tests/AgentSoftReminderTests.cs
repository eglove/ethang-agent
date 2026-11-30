using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>The soft reminder fires on the CROSSING into the derived policy's soft
///     level (below the ceiling): one System reminder naming the pressure, the context_edit
///     tool, and the ceiling. It stays quiet while the context remains above the level, and
///     it fires again after the context is observed back below it — whether the drop came
///     from a harness prune, a context-shrinking tool result, or the model's own trimming.</summary>
public class AgentSoftReminderTests
{
  private static readonly ModelConfig Config = ModelConfig.Create("test-model", 100, 0.5f, 1000).Value!;

  /// <summary>Monitor whose pressure report the test drives directly: window 1_000_000
  ///     resolves the Large policy (soft 50, ceiling 60).</summary>
  private sealed class PressureMonitor(int window, double utilization, int reportedTokens) : IContextMonitor
  {
    public ContextStatus Status { get; set; } =
        new(reportedTokens, reportedTokens, 0, window, utilization);

    public ContextBreakdown? Breakdown => null;

    public void OnRequestUsage(TokenUsage usage, ContextComposition composition)
    {
    }
  }

  /// <summary>A conversation carrying enough evictable exchange groups that a ceiling prune
  ///     succeeds: six groups of 300,000 characters behind a small protected head, against the
  ///     1,000,000-token window whose 30% target (1.2M characters) keeps only the last three
  ///     groups. The head is deliberately small so the turnover estimate stays believable.
  ///     <para>The 65% step below crosses the Large policy's ceiling, so the prune line lands in
  ///     the conversation beside the reminder the test counts.</para></summary>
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

  private sealed class StubProvider : IModelProvider
  {
    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request, CancellationToken ct = default)
        => Task.FromResult(Result.Success(new ModelResponse("final", [])));

    public Task<Result<ModelResponse>> SendStreamingAsync(ModelConfig config, ModelRequest request,
        Action<string>? onContentDelta = null, Action<string>? onReasoningDelta = null, CancellationToken ct = default)
        => SendAsync(config, request, ct);
  }

  /// <summary>One iteration per queued response; a tool-call response forces another
  ///     iteration against the same turn.</summary>
  private sealed class ScriptedProvider(params ModelResponse[] responses) : IModelProvider
  {
    private readonly Queue<ModelResponse> _responses = new(responses);

    public System.Collections.ObjectModel.Collection<string> Prompts { get; } = [];

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request, CancellationToken ct = default)
    {
      Prompts.Add(request.Messages.Last(m => m.Role is Role.User).Content);
      return Task.FromResult(Result.Success(_responses.Dequeue()));
    }

    public Task<Result<ModelResponse>> SendStreamingAsync(ModelConfig config, ModelRequest request,
        Action<string>? onContentDelta = null, Action<string>? onReasoningDelta = null, CancellationToken ct = default)
        => SendAsync(config, request, ct);
  }

  private static Agent NewAgent(IContextMonitor monitor, IModelProvider provider,
      Conversation? conversation = null)
  {
    conversation ??= Evictable();
    return new Agent(provider, conversation, Config, new ToolRegistry([]),
        new AgentOptions { ContextMonitor = monitor });
  }

  private static int ReminderCount(Conversation conversation)
      => conversation.Messages.Count(m => m.Role is Role.System
          && m.Content.StartsWith(Agent.SoftReminderPrefix, StringComparison.Ordinal)
          && m.Content.Contains("full", StringComparison.Ordinal));

  [Fact]
  public async Task Reminder_FiresOnce_AtSoftLevel_BelowCeiling()
  {
    // Window 1_000_000 -> Large policy: soft 50, ceiling 60. 55% sits between them.
    PressureMonitor monitor = new(1_000_000, 55.0, 550);
    List<string> systemMessages = [];
    Agent agent = NewAgent(monitor, new StubProvider());
    Conversation conversation = agent.Conversation;
    int before = conversation.Messages.Count;

    Result<string> result = await agent.SendMessage("go",
        new TurnCallbacks(OnSystemMessage: systemMessages.Add), ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal(1, ReminderCount(conversation));
    string reminder = Assert.Single(systemMessages, m => m.StartsWith(Agent.SoftReminderPrefix, StringComparison.Ordinal));
    Assert.Contains("55% full", reminder, StringComparison.Ordinal);
    Assert.Contains("context_edit", reminder, StringComparison.Ordinal);
    Assert.Contains("at 60% the harness hands this work to a new agent", reminder,
        StringComparison.Ordinal);
    // Below the ceiling nothing was evicted: the reminder, the user message, and the
    // answer are the only additions.
    Assert.Equal(before + 3, conversation.Messages.Count);
  }

  [Fact]
  public async Task Reminder_DoesNotRepeat_OnNextIteration()
  {
    // Two iterations at the same 55% pressure: still exactly one reminder.
    PressureMonitor monitor = new(1_000_000, 55.0, 550);
    Conversation conversation = new();
    conversation.AddUserMessage(new string('x', 4000));
    Agent agent = new(new ScriptedProvider(
            new ModelResponse(null, [new ToolCallRequest("call_1", "echo", "{}")]),
            new ModelResponse("done", [])),
        conversation, Config, new ToolRegistry([new FakeTool("echo", "ok")]),
        new AgentOptions { ContextMonitor = monitor });

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal(1, ReminderCount(conversation));
  }

  [Fact]
  public async Task Reminder_Repeats_AfterContextDropsBelowSoftLevel()
  {
    // 55% (reminder fires) -> 65% (prune runs, landing at 30%) -> 35% (observed below
    // the soft level) -> 55%: a SECOND reminder appears, because the context was observed
    // below the level in between. This is the session that trims, works on, and fills up
    // again.
    PressureMonitor monitor = new(1_000_000, 55.0, 550);
    Agent agent = NewAgent(monitor, new StubProvider());
    Conversation conversation = agent.Conversation;
    int before = conversation.Messages.Count;

    _ = await agent.SendMessage("first", ct: TestContext.Current.CancellationToken);
    Assert.Equal(1, ReminderCount(conversation));
    int afterFirst = conversation.Messages.Count;

    monitor.Status = new ContextStatus(650, 650, 0, 1_000_000, 65.0);
    _ = await agent.SendMessage("second", ct: TestContext.Current.CancellationToken);
    // 65% is at the ceiling: the prune ran, and it removed more than the turn appended.
    Assert.True(conversation.Messages.Count < afterFirst);
    Assert.True(conversation.Messages.Count < before + 3);
    Assert.Equal(1, ReminderCount(conversation)); // at the ceiling no reminder fires
    _ = Assert.Single(conversation.Messages, m => m.Content.StartsWith(Agent.PruneNoticePrefix,
        StringComparison.Ordinal));

    monitor.Status = new ContextStatus(350, 350, 0, 1_000_000, 35.0);
    _ = await agent.SendMessage("third", ct: TestContext.Current.CancellationToken);
    Assert.Equal(1, ReminderCount(conversation)); // below the level: nothing to say

    monitor.Status = new ContextStatus(550, 550, 0, 1_000_000, 55.0);
    _ = await agent.SendMessage("fourth", ct: TestContext.Current.CancellationToken);
    Assert.Equal(2, ReminderCount(conversation)); // the second crossing
  }

  [Fact]
  public async Task Reminder_DoesNotRepeat_WhenNothingDroppedBelowSoftLevel()
  {
    // A FAILED prune leaves the context above the soft level, so the model was never
    // observed back below it: back at 55% the reminder must NOT fire again. One user message
    // is the whole protected head, so nothing is evictable and the ceiling prune fails with
    // PruneImpossible.
    PressureMonitor monitor = new(1_000_000, 55.0, 550);
    Conversation conversation = new();
    conversation.AddUserMessage(new string('x', 4000)); // believable: ~1000 estimated tokens
    Agent agent = new(new StubProvider(), conversation, Config, new ToolRegistry([]),
        new AgentOptions { ContextMonitor = monitor });

    _ = await agent.SendMessage("first", ct: TestContext.Current.CancellationToken);
    Assert.Equal(1, ReminderCount(conversation));

    monitor.Status = new ContextStatus(650, 650, 0, 1_000_000, 65.0);
    _ = await agent.SendMessage("second", ct: TestContext.Current.CancellationToken);
    Assert.Contains(conversation.Messages, m => m.Content.StartsWith("[Context prune failed:",
        StringComparison.Ordinal));
    Assert.DoesNotContain(conversation.Messages, m => m.Content.StartsWith(Agent.PruneNoticePrefix,
        StringComparison.Ordinal));

    monitor.Status = new ContextStatus(550, 550, 0, 1_000_000, 55.0);
    _ = await agent.SendMessage("third", ct: TestContext.Current.CancellationToken);
    Assert.Equal(1, ReminderCount(conversation)); // no second reminder
  }

  [Fact]
  public async Task Reminder_Repeats_AfterToolResultShrinksTheContext()
  {
    // The model trims its own context mid-turn: the shrink sentinel is the observation
    // that the context fell, so the next crossing into the soft level is a new one. The
    // monitor reports below the level on the next request, exactly as a real one would.
    PressureMonitor monitor = new(1_000_000, 55.0, 550);
    Conversation conversation = new();
    conversation.AddUserMessage(new string('x', 4000));
    Agent agent = new(new ScriptedProvider(
            new ModelResponse(null, [new ToolCallRequest("call_1", "echo", "{}")]),
            new ModelResponse("done", []),
            new ModelResponse("done", []),
            new ModelResponse(null, [new ToolCallRequest("call_2", "echo", "{}")]),
            new ModelResponse("done", [])),
        conversation, Config,
        new ToolRegistry([new FakeTool("echo", "[context: shrank 1 message(s): trimmed r1.]")]),
        new AgentOptions { ContextMonitor = monitor });

    _ = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);
    Assert.Equal(1, ReminderCount(conversation));

    monitor.Status = new ContextStatus(200, 200, 0, 1_000_000, 20.0);
    _ = await agent.SendMessage("again", ct: TestContext.Current.CancellationToken);
    Assert.Equal(1, ReminderCount(conversation));

    monitor.Status = new ContextStatus(550, 550, 0, 1_000_000, 55.0);
    _ = await agent.SendMessage("third", ct: TestContext.Current.CancellationToken);
    Assert.Equal(2, ReminderCount(conversation));
  }

  [Fact]
  public async Task Reminder_DoesNotFire_WhenInflationGuardTrips()
  {
    // Reported input tokens far beyond the conversation's own estimate: the report
    // is server-tool accounting, not context — neither reminder nor prune fires. The
    // conversation holds ~1000 estimated tokens, so a 500,000-token report is inflation.
    PressureMonitor monitor = new(1_000_000, 55.0, 500_000);
    Conversation conversation = new();
    conversation.AddUserMessage(new string('x', 4000));
    Agent agent = new(new StubProvider(), conversation, Config, new ToolRegistry([]),
        new AgentOptions { ContextMonitor = monitor });
    int before = conversation.Messages.Count;

    _ = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.Equal(before + 2, conversation.Messages.Count); // the user message and the answer
    Assert.Equal(0, ReminderCount(conversation));
  }
}
