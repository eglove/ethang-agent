using System.Globalization;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>THE ITERATION BOUNDARY IS A MIDDLEWARE CALL: the per-iteration policy the loop used to
///     run inline now runs as <see cref="IChatClient"/> middleware, so a turn's pressure decision,
///     its usage rows and its stream fragments are all observed once per model call and nowhere
///     else.
///     <para>EVERY CASE DRIVES A SCRIPTED INNER <see cref="IChatClient"/>, so what is asserted is
///     the pipeline's own behaviour: the messages the provider was handed, the rows that were
///     written, the fragments that were reported, and the exception that reached the caller.</para>
///     <para>THE PRUNE IS A DECISION ABOUT ONE REQUEST, never a mutation of the caller's list, which
///     is why the same conversation can be pruned on one call and sent whole on the next.</para></summary>
public class PolicyMiddlewareTests
{
  /// <summary>One scripted model call: the text it answers with, the reasoning it streams before
  ///     that text, and the token counts it reports. A null usage means the provider reported none,
  ///     which is a different fact from a zero.</summary>
  private sealed record Reply(string Text, UsageDetails? Usage = null, bool CallsTool = false,
      string? Reasoning = null);

  /// <summary>A model that answers from a script and records every request it was sent, so the
  ///     messages the provider actually received are observable.</summary>
  private sealed class ScriptedChatClient(params Reply[] replies) : IChatClient
  {
    private int _next;

    public List<IReadOnlyList<ChatMessage>> Conversations { get; } = [];

    public int Calls => Conversations.Count;

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
      Conversations.Add([.. messages]);
      Reply reply = replies[Math.Min(_next++, replies.Length - 1)];
      ChatMessage message = reply.CallsTool
          ? new ChatMessage(ChatRole.Assistant,
              [new FunctionCallContent("call_" + _next.ToString("D", CultureInfo.InvariantCulture),
                  ToolName, new Dictionary<string, object?> { [ToolTimeout.ParameterName] = 30 })])
          : new ChatMessage(ChatRole.Assistant, reply.Text);
      return Task.FromResult(new ChatResponse(message) { Usage = reply.Usage });
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
      Conversations.Add([.. messages]);
      return Stream(Replies());
    }

    private IEnumerable<Reply> Replies()
    {
      Reply reply = replies[Math.Min(_next++, replies.Length - 1)];
      yield return reply;
    }

    private static async IAsyncEnumerable<ChatResponseUpdate> Stream(IEnumerable<Reply> script)
    {
      foreach (Reply reply in script)
      {
        foreach (char fragment in reply.Reasoning ?? string.Empty)
        {
          yield return new ChatResponseUpdate(ChatRole.Assistant,
              [new TextReasoningContent(fragment.ToString())]);
        }

        foreach (char fragment in reply.Text)
        {
          yield return new ChatResponseUpdate(ChatRole.Assistant,
              [new TextContent(fragment.ToString())]);
        }

        if (reply.Usage is { } usage)
        {
          yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(usage)]);
        }

        await Task.Yield();
      }
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
      ArgumentNullException.ThrowIfNull(serviceType);
      return serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
    }

    public void Dispose()
    {
    }
  }

  /// <summary>A model that fails the way a provider fails: the exception type is what the caller
  ///     classifies, so it must survive the pipeline unchanged.</summary>
  private sealed class FailingChatClient : IChatClient
  {
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("the provider refused the call");

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("the provider refused the call");

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
  }

  /// <summary>A context monitor that reports a scripted utilization per read, so a turn's pressure
  ///     can be driven call by call. The last value repeats once the script is spent.</summary>
  private sealed class ScriptedMonitor(int window, params double?[] utilizations) : IContextMonitor
  {
    private int _next;

    public int Reads { get; private set; }

    public void OnRequestUsage(TokenUsage usage, ContextComposition composition)
    {
    }

    public ContextStatus Status
    {
      get
      {
        Reads++;
        double? utilization = utilizations[Math.Min(_next++, utilizations.Length - 1)];
        return new ContextStatus(utilization is { } percent ? (int)(percent * window / 100) : null,
            0, 0, window, utilization);
      }
    }

    public ContextBreakdown? Breakdown => null;
  }

  /// <summary>An event log that keeps what it was handed, so a recorded row is observable.</summary>
  private sealed class RecordingEventLog : IAgentEventLog
  {
    public List<AgentDomainEvent> Events { get; } = [];

    public Task<Result<string>> AppendEventAsync(AgentDomainEvent domainEvent,
        CancellationToken ct = default)
    {
      Events.Add(domainEvent);
      return Task.FromResult(Result.Success("recorded"));
    }
  }

  /// <summary>A tool that answers with fixed content, so a turn can use one.</summary>
  private sealed class RecordingTool(string name, string content) : ITool
  {
    public ToolDefinition Definition { get; } = new(name, "probe description",
        [new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber,
            ToolTimeout.ParameterDescription)]);

    public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default) =>
        Task.FromResult(new ToolResult(content, false));
  }

  private const string ToolName = "probe";

  private static readonly Guid TurnId = Guid.Parse("11111111-2222-3333-4444-555555555555");

  private static readonly string SessionId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee").ToString();

  /// <summary>A policy context with the observer surface the case under test needs and nothing
  ///     else wired, so a case asserts only what it configured.</summary>
  private static PolicyContext Context(TurnCallbacks? callbacks = null, IContextMonitor? monitor = null,
      IAgentEventLog? log = null) => new(callbacks, monitor, SessionId, Prices: null, log,
          () => DateTimeOffset.UnixEpoch, StreamActivity: null, TurnId, ModelId: "probe/model",
          PricingProvider: null, WorkspaceId: "ws");

  /// <summary>A conversation of <paramref name="groups"/> exchange groups, each a user message and
  ///     an assistant message of the given size, behind a protected system/user head. Sized so the
  ///     eviction planner has enough evictable material to reach its minimum.</summary>
  private static List<ChatMessage> Conversation(int groups, int charsPerMessage)
  {
    List<ChatMessage> messages =
    [
      new(ChatRole.System, new string('s', 40)),
      new(ChatRole.User, "the task"),
    ];
    for (int i = 0; i < groups; i++)
    {
      messages.Add(new ChatMessage(ChatRole.User, new string('u', charsPerMessage)));
      messages.Add(new ChatMessage(ChatRole.Assistant, new string('a', charsPerMessage)));
    }

    return messages;
  }

  /// <summary>The window the pressure cases run against: eight thousand tokens, whose policy is
  ///     the small-window one - an 80% ceiling and a 40% target.</summary>
  private const int Window = 8_000;

  /// <summary>The per-message size the pressure fixtures use. It is chosen so the eviction planner
  ///     can actually reach its target: the kept tail is the longest group suffix that fits, and a
  ///     size whose suffix lands exactly on the target leaves the protected head unreachable, which
  ///     makes the planner report nothing evictable - a correct answer to a request that cannot be
  ///     satisfied, and not the case these tests are about.</summary>
  private const int EvictableChars = 1_700;

  /// <summary>THE PROPERTY THE LOOP SWAP DEPENDS ON: a three-model-call turn runs the pipeline
  ///     exactly three times, so the middleware count equals the model-call count and no phase
  ///     needs a loop hook to observe an iteration.</summary>
  [Fact]
  public async Task ToolUsingTurn_RunsThePipelineOncePerModelCall()
  {
    UsageDetails first = new() { InputTokenCount = 100, OutputTokenCount = 5 };
    UsageDetails second = new() { InputTokenCount = 200, OutputTokenCount = 5 };
    UsageDetails third = new() { InputTokenCount = 999, OutputTokenCount = 7 };
    using ScriptedChatClient model = new(
        new Reply(string.Empty, first, CallsTool: true),
        new Reply(string.Empty, second, CallsTool: true),
        new Reply("the answer", third));
    RecordingEventLog log = new();
    List<int> recorded = [];
    TurnCallbacks callbacks = new(OnUsageRecorded: row => recorded.Add(row.InputTokens));
    IChatClient pipeline = PolicyPipeline.Build(model, Context(callbacks, log: log));

    AIAgent agent = ChatClientAgentFactory.Create(
        pipeline, "probe-agent", [new RecordingTool(ToolName, "tool output")]);
    AgentResponse response = await agent
        .RunAsync("go", cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Equal("the answer", response.Text);
    Assert.Equal(3, model.Calls);
    Assert.Equal(3, log.Events.Count);
    Assert.Equal([100, 200, 999], recorded);
  }

  /// <summary>Utilization 50, then 85, then 60 against an 80% ceiling: the pressure phase prunes
  ///     before the second call only, and reports exactly one prune. The third call is sent the
  ///     caller's list again, because a prune decides one request and never rewrites the
  ///     conversation.</summary>
  [Fact]
  public async Task Pressure_CrossesTheCeilingOnTheSecondCall_PrunesOnce()
  {
    using ScriptedChatClient model = new(new Reply("one"), new Reply("two"), new Reply("three"));
    List<PruneOutcome> pruned = [];
    ScriptedMonitor monitor = new(Window, 50, 85, 60);
    IChatClient pipeline = PolicyPipeline.Build(model,
        Context(new TurnCallbacks(OnPruned: pruned.Add), monitor));
    List<ChatMessage> conversation = Conversation(groups: 20, charsPerMessage: EvictableChars);

    for (int call = 0; call < 3; call++)
    {
      _ = await pipeline.GetResponseAsync(conversation, cancellationToken: TestContext.Current.CancellationToken)
          .ConfigureAwait(true);
    }

    Assert.Equal(3, model.Calls);
    PruneOutcome rewrite = Assert.Single(pruned);
    Assert.Equal(conversation.Count, model.Conversations[0].Count);
    Assert.True(model.Conversations[1].Count < conversation.Count,
        "the second call must be sent the pruned list");
    Assert.Equal(conversation.Count, model.Conversations[2].Count);
    Assert.True(rewrite.MessagesEvicted > 0);
  }

  /// <summary>THE AWKWARD CASE: the ceiling is already crossed when the turn starts, so the prune
  ///     happens BEFORE the first model call and the model never sees the unpruned list.</summary>
  [Fact]
  public async Task Pressure_CrossesTheCeilingOnTheFirstCall_PrunesBeforeTheFirstModelCall()
  {
    using ScriptedChatClient model = new(new Reply("one"));
    List<PruneOutcome> pruned = [];
    IChatClient pipeline = PolicyPipeline.Build(model,
        Context(new TurnCallbacks(OnPruned: pruned.Add), new ScriptedMonitor(Window, 85)));
    List<ChatMessage> conversation = Conversation(groups: 20, charsPerMessage: EvictableChars);

    _ = await pipeline.GetResponseAsync(conversation, cancellationToken: TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    _ = Assert.Single(pruned);
    IReadOnlyList<ChatMessage> sent = Assert.Single(model.Conversations);
    Assert.True(sent.Count < conversation.Count, "the first call must be sent the pruned list");
    Assert.Equal("the task", sent[1].Text);
  }

  /// <summary>A conversation with nothing evictable is sent whole: the phase never fails a turn,
  ///     and a rewrite that changes nothing is not a prune.</summary>
  [Fact]
  public async Task Pressure_WithNothingEvictable_SendsTheRequestUnchanged()
  {
    using ScriptedChatClient model = new(new Reply("one"));
    List<PruneOutcome> pruned = [];
    IChatClient pipeline = PolicyPipeline.Build(model,
        Context(new TurnCallbacks(OnPruned: pruned.Add), new ScriptedMonitor(Window, 85)));
    List<ChatMessage> conversation = [new(ChatRole.User, "only a task")];

    _ = await pipeline.GetResponseAsync(conversation, cancellationToken: TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Empty(pruned);
    Assert.Equal("only a task", Assert.Single(Assert.Single(model.Conversations)).Text);
  }

  /// <summary>Three calls record three rows, each carrying its own response's token counts, and
  ///     each stamped with the call's own 0-based iteration.</summary>
  [Fact]
  public async Task Usage_RecordsOneRowPerCall_WithThatCallsOwnCounts()
  {
    using ScriptedChatClient model = new(
        new Reply("one", new UsageDetails { InputTokenCount = 100, OutputTokenCount = 5 }),
        new Reply("two", new UsageDetails { InputTokenCount = 200, OutputTokenCount = 5 }),
        new Reply("three", new UsageDetails { InputTokenCount = 999, OutputTokenCount = 7 }));
    RecordingEventLog log = new();
    List<UsageRow> rows = [];
    IChatClient pipeline = PolicyPipeline.Build(model,
        Context(new TurnCallbacks(OnUsageRecorded: rows.Add), log: log));

    for (int call = 0; call < 3; call++)
    {
      _ = await pipeline.GetResponseAsync([new ChatMessage(ChatRole.User, "go")],
          cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    Assert.Equal(3, rows.Count);
    Assert.Equal([100, 200, 999], rows.Select(row => row.InputTokens));
    Assert.Equal([5, 5, 7], rows.Select(row => row.OutputTokens));
    Assert.Equal([0, 1, 2], log.Events.Cast<AgentUsageRecorded>().Select(row => row.Iteration));
    Assert.All(log.Events.Cast<AgentUsageRecorded>(), row => Assert.Equal(TurnId, row.TurnId));
    Assert.All(log.Events.Cast<AgentUsageRecorded>(), row => Assert.Equal("probe/model", row.ModelId));
  }

  /// <summary>A response that reports no usage records nothing: an absent report is a different
  ///     fact from a zero one, and a fabricated zero would enter every rollup it touched.</summary>
  [Fact]
  public async Task Usage_WithNoReportedUsage_RecordsNothing()
  {
    using ScriptedChatClient model = new(new Reply("one"));
    RecordingEventLog log = new();
    List<UsageRow> rows = [];
    IChatClient pipeline = PolicyPipeline.Build(model,
        Context(new TurnCallbacks(OnUsageRecorded: rows.Add), log: log));

    _ = await pipeline.GetResponseAsync([new ChatMessage(ChatRole.User, "go")],
        cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Empty(log.Events);
    Assert.Empty(rows);
  }

  /// <summary>THE AWKWARD CASE: the provider fails, so the exception reaches the caller with its
  ///     original type and no usage row is recorded for the failed call.</summary>
  [Fact]
  public async Task Failure_ReachesTheCallerWithItsOriginalTypeAndRecordsNoUsage()
  {
    using FailingChatClient model = new();
    RecordingEventLog log = new();
    List<UsageRow> rows = [];
    IChatClient pipeline = PolicyPipeline.Build(model,
        Context(new TurnCallbacks(OnUsageRecorded: rows.Add), log: log));

    InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
        pipeline.GetResponseAsync([new ChatMessage(ChatRole.User, "go")],
            cancellationToken: TestContext.Current.CancellationToken)).ConfigureAwait(true);

    Assert.Equal("the provider refused the call", failure.Message);
    Assert.Empty(log.Events);
    Assert.Empty(rows);
  }

  /// <summary>A streaming turn reports each content fragment as it arrives, so an observer sees the
  ///     answer being produced rather than the answer after it is finished.</summary>
  [Fact]
  public async Task Stream_ReportsEachContentFragment()
  {
    using ScriptedChatClient model = new(new Reply("ab"));
    List<string> deltas = [];
    List<string> stamps = [];
    PolicyContext context = Context(new TurnCallbacks(OnContentDelta: deltas.Add)) with
    {
      StreamActivity = stamps.Add,
    };
    IChatClient pipeline = PolicyPipeline.Build(model, context);

    List<string> updates = [];
    await foreach (ChatResponseUpdate update in pipeline
        .GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "go")],
            cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true))
    {
      updates.Add(update.Text);
    }

    Assert.Equal(["a", "b"], deltas);
    Assert.Equal(["a", "b"], updates);
    Assert.Equal([StreamActivityMiddleware.ContentKind, StreamActivityMiddleware.ContentKind], stamps);
  }

  /// <summary>A streaming turn reports its reasoning fragments through the reasoning callback,
  ///     stamps them as reasoning, and records the usage the stream reported - once, after the
  ///     stream has finished.</summary>
  [Fact]
  public async Task Stream_ReportsReasoningAndRecordsTheReportedUsage()
  {
    using ScriptedChatClient model = new(
        new Reply("a", new UsageDetails { InputTokenCount = 42, OutputTokenCount = 3 }, Reasoning: "xy"));
    RecordingEventLog log = new();
    List<string> reasoning = [];
    List<string> stamps = [];
    PolicyContext context = Context(new TurnCallbacks(OnReasoningDelta: reasoning.Add), log: log) with
    {
      StreamActivity = stamps.Add,
    };
    IChatClient pipeline = PolicyPipeline.Build(model, context);

    int updates = 0;
    await foreach (ChatResponseUpdate _ in pipeline
        .GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "go")],
            cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true))
    {
      updates++;
    }

    Assert.Equal(4, updates);
    Assert.Equal(["x", "y"], reasoning);
    Assert.Equal(
        [StreamActivityMiddleware.ReasoningKind, StreamActivityMiddleware.ReasoningKind,
            StreamActivityMiddleware.ContentKind],
        stamps);
    AgentUsageRecorded row = Assert.IsType<AgentUsageRecorded>(Assert.Single(log.Events));
    Assert.Equal(42, row.InputTokens);
    Assert.Equal(3, row.OutputTokens);
  }

  /// <summary>A context with nothing wired forwards every request and response byte-identically:
  ///     no prune, no row, no fragment, no stamp.</summary>
  [Fact]
  public async Task UnwiredContext_ForwardsEverythingUnchanged()
  {
    using ScriptedChatClient model = new(new Reply("answer",
        new UsageDetails { InputTokenCount = 10, OutputTokenCount = 2 }));
    IChatClient pipeline = PolicyPipeline.Build(model,
        new PolicyContext(null, null, null, null, null, () => DateTimeOffset.UnixEpoch));
    List<ChatMessage> conversation = Conversation(groups: 20, charsPerMessage: EvictableChars);

    ChatResponse response = await pipeline
        .GetResponseAsync(conversation, cancellationToken: TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Equal("answer", response.Text);
    Assert.Equal(conversation.Count, Assert.Single(model.Conversations).Count);
  }
}
