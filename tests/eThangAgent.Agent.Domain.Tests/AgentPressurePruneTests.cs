using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>The loop's pressure response: at the derived ceiling it prunes the conversation
///     deterministically and says so in one System line; between the soft level and the
///     ceiling it reminds the model once per pressure cycle; a provider overflow prunes once
///     and re-sends once. No step of any of it calls a model - the only provider calls a turn
///     makes are its own iterations.</summary>
public class AgentPressurePruneTests
{
  private static readonly ModelConfig Config = ModelConfig.Create("test-model", 100, 0.5f, 1_000_000).Value!;

  private const int LargeWindow = 1_000_000;
  private const int SmallWindow = 200_000;

  /// <summary>Reports one fixed pressure reading. Utilization null means nothing has been
  ///     reported yet, which fires neither the reminder nor the prune.</summary>
  private sealed class PressureMonitor(int? window, double? utilization, int? reportedTokens)
      : IContextMonitor
  {
    public ContextStatus Status { get; set; } =
        new(reportedTokens, reportedTokens ?? 0, 0, window, utilization);

    public ContextBreakdown? Breakdown => null;

    public void OnRequestUsage(TokenUsage usage, ContextComposition composition)
    {
    }
  }

  /// <summary>Resolves no window at all: the catalog does not know the model.</summary>
  private sealed class UnresolvedWindowSource : IContextWindowSource
  {
    public int Asked { get; private set; }

    public Task<int?> WindowForAsync(string modelId, string? vendorId = null,
        CancellationToken ct = default)
    {
      Asked++;
      return Task.FromResult<int?>(null);
    }
  }

  /// <summary>Answers the window the test names and records how often it was asked.</summary>
  private sealed class FixedWindowSource(int window) : IContextWindowSource
  {
    public int Asked { get; private set; }

    public Task<int?> WindowForAsync(string modelId, string? vendorId = null,
        CancellationToken ct = default)
    {
      Asked++;
      return Task.FromResult<int?>(window);
    }
  }

  /// <summary>Answers with a scripted response per call and records every request's message
  ///     count and the number of calls, so a test can see what the NEXT request carried and
  ///     how many provider calls the turn made at all.</summary>
  private sealed class ScriptedProvider(params Result<ModelResponse>[] responses) : IModelProvider
  {
    private readonly Queue<Result<ModelResponse>> _responses = new(responses);

    public System.Collections.ObjectModel.Collection<int> RequestMessageCounts { get; } = [];

    public int Calls { get; private set; }

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request,
        CancellationToken ct = default)
    {
      Calls++;
      RequestMessageCounts.Add(request.Messages.Count);
      return Task.FromResult(_responses.Count > 0
          ? _responses.Dequeue()
          : Result.Success(new ModelResponse("done", [])));
    }

    public Task<Result<ModelResponse>> SendStreamingAsync(ModelConfig config, ModelRequest request,
        Action<string>? onContentDelta = null, Action<string>? onReasoningDelta = null,
        CancellationToken ct = default)
        => SendAsync(config, request, ct);
  }

  /// <summary>Always answers with a tool call, so the turn keeps iterating.</summary>
  private sealed class LoopingProvider(string toolName) : IModelProvider
  {
    public int Calls { get; private set; }

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request,
        CancellationToken ct = default)
    {
      Calls++;
      return Task.FromResult(Result.Success(new ModelResponse(null,
          [new ToolCallRequest("c" + Calls, toolName, "{}")])));
    }

    public Task<Result<ModelResponse>> SendStreamingAsync(ModelConfig config, ModelRequest request,
        Action<string>? onContentDelta = null, Action<string>? onReasoningDelta = null,
        CancellationToken ct = default)
        => SendAsync(config, request, ct);
  }

  /// <summary>Six exchange groups of 300,000 characters behind a small protected head: against
  ///     the 1,000,000-token window (4,000,000-character budget, 30% target) the pruner keeps
  ///     the last groups and evicts the rest. The head is small so the utilization report stays
  ///     believable to the inflation guard.</summary>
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

  /// <summary>Reports nothing until the first provider call completes, then the pressure the
  ///     test names: the ceiling is crossed by the result the turn itself just produced, which
  ///     is the only case where the recency guard is the thing that stops the prune.</summary>
  private sealed class LatePressureMonitor(int window, double utilization, int reportedTokens)
      : IContextMonitor
  {
    public ContextStatus Status { get; private set; } = new(null, 0, 0, window, null);

    public ContextBreakdown? Breakdown => null;

    public void OnRequestUsage(TokenUsage usage, ContextComposition composition)
        => Status = new ContextStatus(reportedTokens, reportedTokens, 0, window, utilization);
  }

  private static IReadOnlyList<Message> PruneLines(Conversation conversation)
      => [.. conversation.Messages.Where(m => m.Role is Role.System
          && m.Content.StartsWith(Agent.PruneNoticePrefix, StringComparison.Ordinal))];

  private static IReadOnlyList<Message> ReminderLines(Conversation conversation)
      => [.. conversation.Messages.Where(m => m.Role is Role.System
          && m.Content.StartsWith(Agent.SoftReminderPrefix, StringComparison.Ordinal)
          && m.Content.Contains("full", StringComparison.Ordinal))];

  [Fact]
  public async Task Ceiling_InstructsAHandoffOnce_AndTheAnswerThatFollowsPrunes()
  {
    // 61% sits above the Large policy's 60% ceiling. The ceiling instructs a handoff; the
    // answer that follows without a launch is what prunes, and the turn continues past it.
    PressureMonitor monitor = new(LargeWindow, 61.0, 610_000);
    ScriptedProvider provider = new(
        Result.Success(new ModelResponse("done", [])),
        Result.Success(new ModelResponse("done again", [])));
    Conversation conversation = Evictable();
    int before = conversation.Messages.Count;
    List<string> systemMessages = [];
    Agent agent = new(provider, conversation, Config, new ToolRegistry([]),
        new AgentOptions { ContextMonitor = monitor });

    Result<string> result = await agent.SendMessage("go",
        new TurnCallbacks(OnSystemMessage: systemMessages.Add),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    _ = Assert.Single(systemMessages, m => m == HandoffInstruction.Text);
    Message line = Assert.Single(PruneLines(conversation));
    Assert.Contains("the middle of the conversation was pruned", line.Content, StringComparison.Ordinal);
    Assert.Contains(line.Content, systemMessages);
    Assert.True(conversation.Messages.Count < before, "the conversation really shrank");
    // The second iteration is the one that carried the pruned list.
    Assert.True(provider.RequestMessageCounts[1] < before);
  }

  [Fact]
  public async Task Ceiling_FallbackPruneImpossible_StatesTheFailure_AndTheTurnContinues()
  {
    // The turn's own tools produce three 150,000-character results in one batch: each is
    // inside the per-result budget (a quarter of the 200,000-token window), and together they
    // put the kept list over the 40% target with every candidate in the exchange the model has
    // just been handed.
    LatePressureMonitor monitor = new(SmallWindow, 85.0, 170_000);
    ScriptedProvider provider = new(
        Result.Success(new ModelResponse(null,
            [
                new ToolCallRequest("c1", "readA", "{}"),
                new ToolCallRequest("c2", "readB", "{}"),
                new ToolCallRequest("c3", "readC", "{}"),
            ],
            Usage: new TokenUsage(170_000, 10))),
        Result.Success(new ModelResponse("done", [])),
        Result.Success(new ModelResponse("done again", [])));
    Conversation conversation = new();
    conversation.Seed([new Message(Role.User, "task", DateTimeOffset.UtcNow)]);
    IReadOnlyList<Message> before = [.. conversation.Messages];
    List<string> systemMessages = [];
    Agent agent = new(provider, conversation, Config,
        // Three DISTINCT huge results: identical ones are now trimmed as duplicates on arrival,
        // and this test needs three results still in the tail for the prune to be impossible.
        new ToolRegistry([new FakeTool("readA", new string('a', 150_000)),
            new FakeTool("readB", new string('b', 150_000)),
            new FakeTool("readC", new string('c', 150_000))]),
        new AgentOptions { ContextMonitor = monitor });

    Result<string> result = await agent.SendMessage("go",
        new TurnCallbacks(OnSystemMessage: systemMessages.Add),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    _ = Assert.Single(systemMessages, m => m == HandoffInstruction.Text);
    string failure = Assert.Single(systemMessages,
        m => m.StartsWith("[Context prune failed:", StringComparison.Ordinal));
    Assert.Contains(ContextPruner.PruneImpossibleCode, failure, StringComparison.Ordinal);
    Assert.Contains("most recent exchange", failure, StringComparison.Ordinal);
    Assert.Empty(PruneLines(conversation));
    // The conversation is unchanged apart from what the turn itself appended.
    Assert.Equal(before, [.. conversation.Messages.Take(before.Count)]);
    // The turn went on to its next iteration rather than ending on the failed prune.
    Assert.Equal(3, provider.Calls);
  }

  [Fact]
  public async Task SoftLevel_RemindsOnce_AndPrunesNothing()
  {
    // 55% sits between the Large policy's 50% soft level and its 60% ceiling.
    PressureMonitor monitor = new(LargeWindow, 55.0, 550_000);
    ScriptedProvider provider = new(Result.Success(new ModelResponse("done", [])));
    Conversation conversation = Evictable();
    int before = conversation.Messages.Count;
    Agent agent = new(provider, conversation, Config, new ToolRegistry([]),
        new AgentOptions { ContextMonitor = monitor });

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Message reminder = Assert.Single(ReminderLines(conversation));
    Assert.Contains("55% full", reminder.Content, StringComparison.Ordinal);
    Assert.Contains("hands this work to a new agent", reminder.Content, StringComparison.Ordinal);
    Assert.Empty(PruneLines(conversation));
    Assert.Equal(before + 3, conversation.Messages.Count); // the reminder, the user message, the answer
  }

  [Fact]
  public async Task SmallWindow_RemindsBetweenItsSoftLevelAndItsCeiling_AndPrunesNothing()
  {
    // A 200,000-token window resolves the Small policy: soft 70, ceiling 80. 75% is inside
    // that band, so the reminder fires and no prune runs.
    PressureMonitor monitor = new(SmallWindow, 75.0, 150_000);
    ScriptedProvider provider = new(Result.Success(new ModelResponse("done", [])));
    Conversation conversation = SmallEvictable();
    int before = conversation.Messages.Count;
    Agent agent = new(provider, conversation, Config, new ToolRegistry([]),
        new AgentOptions { ContextMonitor = monitor });

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Message reminder = Assert.Single(ReminderLines(conversation));
    Assert.Contains("75% full", reminder.Content, StringComparison.Ordinal);
    Assert.Contains("at 80% the harness hands this work to a new agent", reminder.Content,
        StringComparison.Ordinal);
    Assert.Empty(PruneLines(conversation));
    Assert.Equal(before + 3, conversation.Messages.Count);
  }

  [Fact]
  public async Task SmallWindow_Ceiling_Prunes()
  {
    // The Small policy's ceiling is Agent.DefaultPressureCeiling (80).
    PressureMonitor monitor = new(SmallWindow, 85.0, 170_000);
    ScriptedProvider provider = new(Result.Success(new ModelResponse("done", [])));
    Conversation conversation = SmallEvictable();
    Agent agent = new(provider, conversation, Config, new ToolRegistry([]),
        new AgentOptions { ContextMonitor = monitor });

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    _ = Assert.Single(PruneLines(conversation));
    Assert.Empty(ReminderLines(conversation)); // at the ceiling no reminder fires
  }

  [Fact]
  public async Task Overflow_PrunesOnceAndResendsOnce_AndASecondOverflowFailsTheTurn()
  {
    // Nothing has been reported yet, so the ceiling backstop stays out of the way and the
    // overflow path is what prunes. The window comes from the accounting the monitor holds.
    PressureMonitor monitor = new(SmallWindow, null, null);
    DomainError overflow = new(Agent.ContextWindowExceededCode,
        "This model's maximum context length is 200000 tokens.");
    ScriptedProvider provider = new(
        Result.Failure<ModelResponse>(overflow),
        Result.Failure<ModelResponse>(overflow));
    Conversation conversation = SmallEvictable();
    int before = conversation.Messages.Count;
    Agent agent = new(provider, conversation, Config, new ToolRegistry([]),
        new AgentOptions { ContextMonitor = monitor });

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal(Agent.ContextWindowExceededCode, result.Error.Code);
    Assert.Equal(2, provider.Calls); // one prune, one re-send, and no third attempt
    Assert.True(provider.RequestMessageCounts[1] < provider.RequestMessageCounts[0]);
    Assert.True(conversation.Messages.Count < before);
    _ = Assert.Single(PruneLines(conversation));
    Message failure = conversation.Messages[^1];
    Assert.Equal(Role.System, failure.Role);
    Assert.StartsWith(Agent.TurnFailedPrefix, failure.Content, StringComparison.Ordinal);
    Assert.Contains("Error [ContextWindowExceeded]:", failure.Content, StringComparison.Ordinal);
  }

  /// <summary>Ten exchange groups of 100,000 characters behind the protected head: against the
  ///     200,000-token window (800,000-character budget, 40% target) the pruner keeps the last
  ///     groups and evicts the rest.</summary>
  private static Conversation SmallEvictable()
  {
    Conversation conversation = new();
    conversation.Seed([new Message(Role.User, "task", DateTimeOffset.UtcNow)]);
    for (int i = 0; i < 10; i++)
    {
      conversation.Seed(
      [
          new Message(Role.User, new string((char)('a' + i), 100_000), DateTimeOffset.UtcNow),
          new Message(Role.Assistant, new string((char)('a' + i), 100), DateTimeOffset.UtcNow),
      ]);
    }

    return conversation;
  }

  [Fact]
  public async Task UnresolvedWindow_PrunesNothing_StatesNothing_AndTheTurnProceeds()
  {
    PressureMonitor monitor = new(LargeWindow, 95.0, 950_000);
    UnresolvedWindowSource windows = new();
    ScriptedProvider provider = new(Result.Success(new ModelResponse("done", [])));
    Conversation conversation = Evictable();
    int before = conversation.Messages.Count;
    List<string> systemMessages = [];
    Agent agent = new(provider, conversation, Config, new ToolRegistry([]),
        new AgentOptions { ContextMonitor = monitor, WindowSource = windows });

    Result<string> result = await agent.SendMessage("go",
        new TurnCallbacks(OnSystemMessage: systemMessages.Add),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Empty(systemMessages);
    Assert.Empty(PruneLines(conversation));
    Assert.Equal(before + 2, conversation.Messages.Count); // the user message and the answer
    Assert.Equal(1, windows.Asked); // one lookup per model per turn, not per iteration
  }

  /// <summary>Twenty exchange groups of 100,000 characters: a size where the 1,000,000-token
  ///     target keeps twelve groups and the 200,000-token target keeps three, so the two windows
  ///     are told apart by what the prune leaves behind.</summary>
  private static Conversation TwentyGroups()
  {
    Conversation conversation = new();
    conversation.Seed([new Message(Role.User, "task", DateTimeOffset.UtcNow)]);
    for (int i = 0; i < 20; i++)
    {
      conversation.Seed(
      [
          new Message(Role.User, new string((char)('a' + (i % 26)), 100_000), DateTimeOffset.UtcNow),
          new Message(Role.Assistant, "ok", DateTimeOffset.UtcNow),
      ]);
    }

    return conversation;
  }

  /// <summary>The kept-message count a prune line states.</summary>
  private static int KeptFrom(Message line)
      => int.Parse(line.Content.Split("kept")[0].TrimEnd().Split(' ')[^1],
          System.Globalization.CultureInfo.InvariantCulture);

  [Fact]
  public async Task Ceiling_PrunesAgainstTheServingModelsWindow_NotTheConfiguredOne()
  {
    // The accounting's window is 1,000,000; the catalog says the serving model has 200,000.
    // The prune must be planned against the smaller one, so it evicts far more.
    ScriptedProvider configured = new(Result.Success(new ModelResponse("done", [])));
    Conversation wide = TwentyGroups();
    Agent againstConfigured = new(configured, wide, Config, new ToolRegistry([]),
        new AgentOptions { ContextMonitor = new PressureMonitor(LargeWindow, 85.0, 850_000) });

    _ = await againstConfigured.SendMessage("go", ct: TestContext.Current.CancellationToken);
    int keptByConfigured = KeptFrom(Assert.Single(PruneLines(wide)));

    FixedWindowSource windows = new(SmallWindow);
    ScriptedProvider serving = new(Result.Success(new ModelResponse("done", [])));
    Conversation narrow = TwentyGroups();
    Agent againstServing = new(serving, narrow, Config, new ToolRegistry([]),
        new AgentOptions
        {
          ContextMonitor = new PressureMonitor(LargeWindow, 85.0, 850_000),
          WindowSource = windows,
        });

    Result<string> result = await againstServing.SendMessage("go",
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal(1, windows.Asked);
    int keptByServing = KeptFrom(Assert.Single(PruneLines(narrow)));
    Assert.True(keptByServing < keptByConfigured,
        $"a 200,000-token target must keep fewer messages than a 1,000,000 one: "
        + $"{keptByServing} vs {keptByConfigured}");
  }

  /// <summary>Counts every provider construction and refuses any beyond the one the turn's
  ///     own attempt needs. A context-management step that reached a model would be the second
  ///     construction, and it throws instead of serving.</summary>
  private sealed class OneProviderFactory(IModelProvider provider) : IModelProviderResolver
  {
    public int Resolved { get; private set; }

    public Result<IModelProvider> Resolve(string vendorId, ModelConfig config)
    {
      Resolved++;
      return Resolved == 1
          ? Result.Success(provider)
          : throw new InvalidOperationException(
              "a provider was constructed for context management; the loop's only provider calls "
              + "are its own iterations.");
    }

    public Result<IModelCatalog> Catalog(string vendorId)
        => throw new InvalidOperationException("a catalog was read for context management.");
  }

  [Fact]
  public async Task NoProviderCallIsMadeForContextManagement_OnlyTheTurnsOwnIterations()
  {
    // A model walk is wired, so a context-management step that wanted a model would have a
    // resolver to ask. The factory serves exactly the turn's own attempt and throws on any
    // second construction, so a summarizer anywhere in the handoff or prune path fails this.
    PressureMonitor monitor = new(LargeWindow, 61.0, 610_000);
    Conversation conversation = Evictable();
    int before = conversation.Messages.Count;
    LoopingProvider iterations = new("echo");
    OneProviderFactory factory = new(iterations);
    SessionModelPreferences preferences = new() { ModelIds = ["test-model"] };

    Agent agent = new(iterations, conversation, Config,
        new ToolRegistry([new FakeTool("echo", "ok")]),
        new AgentOptions
        {
          ContextMonitor = monitor,
          ModelWalk = new ModelWalkSource(preferences, "test-vendor", factory),
        });

    _ = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.Equal(1, factory.Resolved);
    Assert.Equal(iterations.Calls, agent.LastTurnToolCalls);
    // The handoff was instructed, so the ceiling path really ran.
    _ = Assert.Single(conversation.Messages,
        m => m.Content == HandoffInstruction.Text);
    Assert.True(before > 0);
  }

  /// <summary>NOTHING IN THE OPTIONS CAN SUMMARIZE. The pruner is static and takes no injection,
  ///     and no summarizer type exists anywhere in the tree — which is what makes "no model call"
  ///     structural rather than a promise.</summary>
  [Fact]
  public void AgentOptions_CarriesNoSummarizer_AndNoSummarizerTypeExists()
  {
    Assert.DoesNotContain(typeof(AgentOptions).GetProperties(),
        property => property.PropertyType.Name.Contains("Summarizer", StringComparison.Ordinal));
    string[] absent = ["IContextCompactor", "DefaultContextCompactor", "SummarizerModelResolver"];
    string[] found = [.. AppDomain.CurrentDomain.GetAssemblies()
        .Where(assembly => !assembly.IsDynamic)
        .SelectMany(Types)
        .Select(type => type.Name)
        .Where(name => absent.Contains(name, StringComparer.Ordinal))];
    Assert.Empty(found);
  }

  /// <summary>An assembly's types, or none when it cannot be read: a reflection-only or
  ///     partially loaded assembly is not evidence of a summarizer.</summary>
  private static Type[] Types(System.Reflection.Assembly assembly)
  {
    try
    {
      return assembly.GetTypes();
    }
    catch (System.Reflection.ReflectionTypeLoadException)
    {
      return [];
    }
  }
}
