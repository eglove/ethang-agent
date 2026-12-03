using System.Globalization;
using eThangAgent.ConversationDomain;
using eThangAgent.ToolDomain;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>THE INBOX REACHES THE MODEL THROUGH THE RUNTIME: a steer typed while a turn runs is
///     drained at a safe point, recorded in the conversation once, and carried by the next model
///     call - and a turn with an empty inbox is byte-identical to one with no inbox at all.
///     <para>EVERY CASE DRIVES A SCRIPTED <see cref="IChatClient"/> through a real
///     <see cref="ChatClientAgentFactory"/> pipeline over the harness's own
///     <see cref="ConversationHistoryProvider"/>, so what is asserted is the request the model
///     actually received rather than an intermediate list.</para></summary>
public class InboxInjectionTests
{
  private const string ToolName = "steer";

  /// <summary>The tool a scripted turn calls. It runs an action, which is how a test stages 'the
  ///     user typed while the tool was running'.</summary>
  private sealed class ActionTool(Action run) : ITool
  {
    public ToolDefinition Definition { get; } = new(ToolName, "posts a steer",
        [new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber,
            ToolTimeout.ParameterDescription)]);

    public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
    {
      run();
      return Task.FromResult(new ToolResult("tool-ok", false));
    }
  }

  /// <summary>A model that answers from a script and records the messages of every request it
  ///     was handed, so the conversation the model saw is observable call by call.</summary>
  private sealed class ScriptedChatClient(params Func<int, ChatMessage>[] replies) : IChatClient
  {
    private int _next;

    public List<IReadOnlyList<ChatMessage>> Requests { get; } = [];

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
      Requests.Add([.. messages]);
      return Task.FromResult(new ChatResponse(Reply()));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
      Requests.Add([.. messages]);
      return Stream(Reply());
    }

    private ChatMessage Reply()
    {
      Func<int, ChatMessage> reply = replies[Math.Min(_next++, replies.Length - 1)];
      return reply(_next);
    }

    private static async IAsyncEnumerable<ChatResponseUpdate> Stream(ChatMessage message)
    {
      await Task.Yield();
      yield return new ChatResponseUpdate(message.Role, [.. message.Contents]);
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

  /// <summary>One request as <c>role:text</c> per message, in order - the shape two requests are
  ///     compared by when a test asks whether a turn was disturbed.</summary>
  private static string Describe(IReadOnlyList<ChatMessage> request) =>
      string.Join(" | ", request.Select(message => message.Role.Value + ":" + message.Text));

  /// <summary>True when the request carries <paramref name="text"/> as a user message.</summary>
  private static bool CarriesUser(IReadOnlyList<ChatMessage> request, string text) =>
      request.Any(message => message.Role == ChatRole.User && message.Text == text);

  /// <summary>The index of the first message carrying <paramref name="text"/>, or -1.</summary>
  private static int IndexOfText(IReadOnlyList<ChatMessage> request, string text) =>
      request.ToList().FindIndex(message => message.Text == text);

  /// <summary>A turn whose model calls the tool once and then answers.</summary>
  private static Func<int, ChatMessage>[] CallsThenAnswers() =>
  [
    _ => new ChatMessage(ChatRole.Assistant,
        [new FunctionCallContent("call_1", ToolName,
            new Dictionary<string, object?> { [ToolTimeout.ParameterName] = 30 })]),
    index => new ChatMessage(ChatRole.Assistant,
        "answer" + index.ToString(CultureInfo.InvariantCulture)),
  ];

  /// <summary>A turn whose model answers immediately.</summary>
  private static Func<int, ChatMessage>[] AnswersImmediately() =>
  [
    index => new ChatMessage(ChatRole.Assistant,
        "answer" + index.ToString(CultureInfo.InvariantCulture)),
  ];

  /// <summary>A conversation holding one user message, which is the state a turn starts from.
  ///     </summary>
  private static Conversation Started()
  {
    Conversation conversation = new();
    conversation.AddUserMessage("start", userMessageId: "u-start");
    return conversation;
  }

  /// <summary>The history seam the turn runs on: the harness's own provider, with the turn's pump
  ///     run BEFORE each history is offered - which is where the harness drains, because its request
  ///     is built from the conversation the drain just wrote to.
  ///     </summary>
  private sealed class PumpingHistoryProvider(Conversation conversation) : ChatHistoryProvider
  {
    /// <summary>The safe point, or null for a turn with no inbox.</summary>
    public Func<Task>? BeforeProvide { get; set; }

    protected override async ValueTask<IEnumerable<ChatMessage>> ProvideChatHistoryAsync(
        InvokingContext context, CancellationToken cancellationToken = default)
    {
      ArgumentNullException.ThrowIfNull(context);
      if (BeforeProvide is { } pump)
      {
        await pump().ConfigureAwait(false);
      }

      return [.. conversation.Messages.Select(message =>
          new ChatMessage(ToChatRole(message.Role), message.Content))];
    }

    protected override ValueTask<IEnumerable<ChatMessage>> InvokingCoreAsync(
        InvokingContext context, CancellationToken cancellationToken = default) =>
        ProvideChatHistoryAsync(context, cancellationToken);

    private static ChatRole ToChatRole(Role role) => role switch
    {
      Role.System => ChatRole.System,
      Role.User => ChatRole.User,
      Role.Assistant => ChatRole.Assistant,
      Role.Tool => ChatRole.Tool,
      _ => ChatRole.Tool,
    };
  }

  /// <summary>Builds the agent one turn runs on, over the conversation's own history provider.
  ///     </summary>
  private static AIAgent AgentFor(IChatClient client, Conversation conversation,
      IReadOnlyList<ITool> tools, bool enableInjection,
      Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>>? invoker = null,
      ChatHistoryProvider? history = null) =>
      ChatClientAgentFactory.Create(client, "probe", tools, providers: null, invoker,
          history ?? new ConversationHistoryProvider(conversation, store: null, agentId: null),
          enableMessageInjection: enableInjection);

  /// <summary>The invoker the harness installs: it runs the tool and records the result in the
  ///     conversation, which is what every later request is built from. Without it the runtime's
  ///     own invocation runs and the result never reaches the conversation, so a request would
  ///     carry a call with no answer.
  ///     </summary>
  private static Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>>
      RecordingInvoker(Conversation conversation, IReadOnlyList<ITool> tools) =>
      async (context, ct) =>
      {
        ITool tool = tools.Single(candidate => candidate.Definition.Name == context.Function.Name);
        ToolResult result = await tool.ExecuteAsync(
            new RawToolInput(tool.Definition.Name, "{}"), ct).ConfigureAwait(false);
        conversation.AddToolResult(context.CallContent.CallId, result.Content);
        return result.Content;
      };

  /// <summary>The pump a turn drains with: the runtime's own message-injecting client, the
  ///     session the turn owns, and the conversation the pump records into.</summary>
  private static InboxMessageInjector InjectorFor(AIAgent agent, Conversation conversation,
      AgentSession? session) =>
      new(agent.GetService<MessageInjectingChatClient>(), () => session, conversation);

  /// <summary>Runs one turn to completion on the runtime.
  ///     </summary>
  private static async Task RunTurnAsync(AIAgent agent, AgentSession session) =>
      _ = await agent.RunStreamingAsync([], session,
          cancellationToken: TestContext.Current.CancellationToken).ToListAsync().ConfigureAwait(false);

  /// <summary>A message enqueued before the turn starts reaches the model on its FIRST call,
  ///     because the pump drained it into the conversation the request is built from.
  ///     </summary>
  [Fact]
  public async Task MessageEnqueuedBeforeTheTurn_ReachesTheFirstModelCall()
  {
    Conversation conversation = Started();
    using ScriptedChatClient client = new(AnswersImmediately());
    AIAgent agent = AgentFor(client, conversation, [], enableInjection: true);
    BoundedAgentMailbox inbox = new();
    inbox.Post("typed before the turn");

    int drained = await InjectorFor(agent, conversation, session: null)
        .PumpAsync(inbox, TestContext.Current.CancellationToken);

    AgentSession session = await agent.CreateSessionAsync(TestContext.Current.CancellationToken);
    await RunTurnAsync(agent, session);

    Assert.Equal(1, drained);
    Assert.True(CarriesUser(client.Requests[0], "typed before the turn"),
        "the first model call must carry the steer; it carried: " + Describe(client.Requests[0]));
  }

  /// <summary>A message enqueued from inside a tool call reaches the NEXT model call, and lands
  ///     after the tool result that answered the call - never between the call and its result.
  ///     </summary>
  [Fact]
  public async Task MessageEnqueuedDuringAToolCall_ReachesTheNextModelCall_AfterTheResult()
  {
    Conversation conversation = Started();
    using ScriptedChatClient client = new(CallsThenAnswers());
    BoundedAgentMailbox inbox = new();
    ActionTool tool = new(() => inbox.Post("typed while the tool ran"));
    PumpingHistoryProvider history = new(conversation);
    AIAgent agent = AgentFor(client, conversation, [tool], enableInjection: true,
        RecordingInvoker(conversation, [tool]), history);
    AgentSession session = await agent.CreateSessionAsync(TestContext.Current.CancellationToken);
    InboxMessageInjector injector = InjectorFor(agent, conversation, session);
    // The boundary the harness drains at: before each request is built, which is after the tool
    // batch completed and before the model reads anything.
    history.BeforeProvide = () => injector.PumpAsync(inbox, TestContext.Current.CancellationToken);

    await RunTurnAsync(agent, session);

    // THE STEER IS ANSWERED IN THE SAME TURN: the tool batch leaves the loop one more call to
    // make, and the drained message is in that call's request, so no extra call is bought.
    Assert.Equal(2, client.Requests.Count);
    IReadOnlyList<ChatMessage> second = client.Requests[1];
    Assert.True(CarriesUser(second, "typed while the tool ran"),
        "the second model call must carry the steer; it carried: " + Describe(second));
    int steerIndex = IndexOfText(second, "typed while the tool ran");
    int resultIndex = IndexOfText(second, "tool-ok");
    Assert.True(resultIndex >= 0, "the tool result must be in the request: " + Describe(second));
    Assert.True(steerIndex > resultIndex,
        "the steer must follow the tool result, never split a call from it: " + Describe(second));
  }

  /// <summary>A steer delivered twice under one identity is one message: the conversation holds
  ///     one copy and the model reads one.
  ///     </summary>
  [Fact]
  public async Task MessageDeliveredTwiceWithTheSameIdentity_IsRecordedOnce()
  {
    Conversation conversation = Started();
    using ScriptedChatClient client = new(AnswersImmediately());
    AIAgent agent = AgentFor(client, conversation, [], enableInjection: true);
    BoundedAgentMailbox inbox = new();
    InboxMessageInjector injector = InjectorFor(agent, conversation, session: null);
    Guid identity = Guid.NewGuid();
    PendingMessage steer = new("sent twice", DateTimeOffset.UnixEpoch, "human", identity);

    _ = inbox.Deliver(steer);
    _ = await injector.PumpAsync(inbox, TestContext.Current.CancellationToken);
    _ = inbox.Deliver(steer);
    _ = await injector.PumpAsync(inbox, TestContext.Current.CancellationToken);

    AgentSession session = await agent.CreateSessionAsync(TestContext.Current.CancellationToken);
    await RunTurnAsync(agent, session);

    _ = Assert.Single(conversation.Messages, message => message.Content == "sent twice");
    _ = Assert.Single(client.Requests[0], message => message.Text == "sent twice");
  }

  /// <summary>An empty inbox changes nothing: the request a turn with an inbox wired sends is
  ///     identical to the request a turn with no inbox sends, so the feature is inert when it is
  ///     unused.
  ///     </summary>
  [Fact]
  public async Task EmptyInbox_LeavesTheRequestUnchanged()
  {
    using ScriptedChatClient withInbox = new(CallsThenAnswers());
    using ScriptedChatClient without = new(CallsThenAnswers());
    Conversation injecting = Started();
    Conversation plain = Started();

    AIAgent injectingAgent = AgentFor(withInbox, injecting, [new ActionTool(() => { })],
        enableInjection: true);
    AIAgent plainAgent = AgentFor(without, plain, [new ActionTool(() => { })],
        enableInjection: false);
    AgentSession injectingSession =
        await injectingAgent.CreateSessionAsync(TestContext.Current.CancellationToken);
    AgentSession plainSession =
        await plainAgent.CreateSessionAsync(TestContext.Current.CancellationToken);

    BoundedAgentMailbox inbox = new();
    int drained = await InjectorFor(injectingAgent, injecting, injectingSession)
        .PumpAsync(inbox, TestContext.Current.CancellationToken);
    await RunTurnAsync(injectingAgent, injectingSession);
    await RunTurnAsync(plainAgent, plainSession);

    Assert.Equal(0, drained);
    Assert.Equal(without.Requests.Count, withInbox.Requests.Count);
    for (int i = 0; i < without.Requests.Count; i++)
    {
      Assert.Equal(Describe(without.Requests[i]), Describe(withInbox.Requests[i]));
    }
  }

  /// <summary>A steer that arrives after the turn has produced its answer is not injected into
  ///     that turn: it waits for the next one, because a turn that has answered has no next model
  ///     call to carry it.
  ///     </summary>
  [Fact]
  public async Task MessageArrivingAsTheTurnFinishes_WaitsForTheNextTurn()
  {
    Conversation conversation = Started();
    using ScriptedChatClient client = new(AnswersImmediately());
    AIAgent agent = AgentFor(client, conversation, [], enableInjection: true);
    BoundedAgentMailbox inbox = new();
    AgentSession session = await agent.CreateSessionAsync(TestContext.Current.CancellationToken);
    InboxMessageInjector injector = InjectorFor(agent, conversation, session);

    await RunTurnAsync(agent, session);
    int callsThisTurn = client.Requests.Count;

    // The turn is over. The steer arrives now and is pumped at the next turn's entry.
    inbox.Post("typed as the turn finished");
    _ = await injector.PumpAsync(inbox, TestContext.Current.CancellationToken);

    Assert.Equal(1, callsThisTurn);
    Assert.DoesNotContain(client.Requests,
        request => CarriesUser(request, "typed as the turn finished"));

    // The next turn carries it on its first call.
    await RunTurnAsync(agent, session);
    Assert.True(CarriesUser(client.Requests[^1], "typed as the turn finished"),
        "the next turn must carry the steer; it carried: " + Describe(client.Requests[^1]));
  }

  /// <summary>The factory wires the runtime's message-injecting client when the turn has an
  ///     inbox, and leaves it out when it has none. Without the flag an enqueued message is
  ///     silently dropped, which is the defect this step exists to prevent.
  ///     </summary>
  [Fact]
  public void Factory_WiresTheInjector_OnlyWhenInjectionIsEnabled()
  {
    using ScriptedChatClient client = new(AnswersImmediately());
    Conversation conversation = Started();

    AIAgent injecting = AgentFor(client, conversation, [], enableInjection: true);
    AIAgent plain = AgentFor(client, conversation, [], enableInjection: false);

    Assert.NotNull(injecting.GetService<MessageInjectingChatClient>());
    Assert.Null(plain.GetService<MessageInjectingChatClient>());
  }
}
