using System.Globalization;
using eThangAgent.ToolDomain;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>EVERY TOOL CALL IN A TURN PASSES THROUGH ONE HANDLER: it resolves the name, honours the
///     agent's grants, runs the tool under its own budget, feeds the repeat guard, reports to the
///     turn's observers, and comes back with the text the model reads.
///     <para>EVERY CASE DRIVES A SCRIPTED <see cref="IChatClient"/> THROUGH A REAL
///     <see cref="ChatClientAgentFactory"/> PIPELINE, so what is asserted is the runtime's own
///     behaviour with the handler installed as its invoker — including whether the turn was
///     ended, which is read off the context the handler was given.</para></summary>
public class ToolInvocationPolicyTests
{
  private const string ToolName = "probe";
  private const string ExecAction = "read";

  /// <summary>A model that answers from a script and records every request it was sent, so the
  ///     tool results the model saw are observable.</summary>
  private sealed class ScriptedChatClient(params ChatMessage[] replies) : IChatClient
  {
    private int _next;

    public List<IReadOnlyList<ChatMessage>> Conversations { get; } = [];

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
      Conversations.Add([.. messages]);
      ChatMessage reply = replies[Math.Min(_next++, replies.Length - 1)];
      return Task.FromResult(new ChatResponse(reply));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("the agent runtime calls the non-streaming path here.");

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
      ArgumentNullException.ThrowIfNull(serviceType);
      return serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
    }

    public void Dispose()
    {
    }
  }

  /// <summary>A tool that counts its executions and answers from a script, so a refusal can be
  ///     proved to have never run it.</summary>
  private sealed class ProbeTool(string name, Func<RawToolInput, ToolResult>? respond = null) : ITool
  {
    private readonly Func<RawToolInput, ToolResult> _respond =
        respond ?? (_ => new ToolResult("tool output", false));

    public int Executed { get; private set; }

    public ToolDefinition Definition { get; } = new(name, "probe description",
        [new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber,
            ToolTimeout.ParameterDescription)]);

    public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
    {
      Executed++;
      return Task.FromResult(_respond(input));
    }
  }

  /// <summary>A tool whose execution throws, so the handler's failure contract is what is
  ///     exercised rather than the runtime's own rethrow.</summary>
  private sealed class ThrowingTool(string name) : ITool
  {
    public ToolDefinition Definition { get; } = new(name, "probe description",
        [new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber,
            ToolTimeout.ParameterDescription)]);

    public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default) =>
        throw new InvalidOperationException("boom");
  }

  /// <summary>The one top-level tool a turn is given, with the budget every tool declares.
  ///     </summary>
  private static Dictionary<string, object?> Budget(int seconds = 30) =>
      new() { [ToolTimeout.ParameterName] = seconds };

  private static ChatMessage CallsTool(string id, string name, Dictionary<string, object?>? arguments = null)
  {
    return new ChatMessage(ChatRole.Assistant,
        [new FunctionCallContent(id, name, arguments ?? Budget())]);
  }

  private static ChatMessage CallsBoth(string firstId, string secondId, string name)
  {
    return new ChatMessage(ChatRole.Assistant,
    [
      new FunctionCallContent(firstId, name, Budget(30)),
      new FunctionCallContent(secondId, name, Budget(31)),
    ]);
  }

  private static ChatMessage Answers(string text) => new(ChatRole.Assistant, text);

  /// <summary>Builds the turn's runtime exactly as a turn builds it, and records what the handler
  ///     returned and the terminate flag it left, for each context it was given.</summary>
  private static (AIAgent Agent, List<bool> Terminates, List<string> Returned) Build(
      IChatClient client,
      IReadOnlyList<ITool> advertised,
      IToolRegistry registry,
      ToolGrantPolicy? grants = null,
      TurnCallbacks? callbacks = null)
  {
    PolicyFunctionInvoker invoker = new(
        new ToolRepeatGuard(), registry, grants, callbacks, new RecordingRecorder());
    AIAgent agent = ChatClientAgentFactory.Create(
        client, "probe-agent", advertised, providers: null, invoker: invoker.Handler);
    FunctionInvokingChatClient pipeline =
        Assert.IsType<FunctionInvokingChatClient>(agent.GetService<FunctionInvokingChatClient>());
    Assert.Same(invoker.Handler, pipeline.FunctionInvoker);

    // The handler the factory installed is wrapped rather than replaced: the real policy runs,
    // and the context it was given is read afterwards for the flag it set.
    Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>> installed = invoker.Handler;
    List<bool> terminates = [];
    List<string> returned = [];
    pipeline.FunctionInvoker = async (context, ct) =>
    {
      object? value = await installed(context, ct).ConfigureAwait(false);
      terminates.Add(context.Terminate);
      returned.Add(value as string ?? string.Empty);
      return value;
    };
    return (agent, terminates, returned);
  }

  /// <summary>Every tool result the model was sent, in the order it was sent.</summary>
  private static List<string> ToolResults(IReadOnlyList<ChatMessage> conversation) =>
  [
    .. conversation
        .SelectMany(message => message.Contents)
        .OfType<FunctionResultContent>()
        .Select(result => result.Result as string ?? string.Empty),
  ];

  private static Task<AgentResponse> RunAsync(AIAgent agent, CancellationToken ct) =>
      agent.RunAsync("go", cancellationToken: ct);

  // ── the repeat guard ends the turn ───────────────────────────────────────

  /// <summary>The call after the guard's critical error ends the turn: it returns the stop line
  ///     and sets Terminate, and no call before it did.</summary>
  [Fact]
  public async Task RepeatPastTheCriticalError_ReturnsTheStopLine_AndEndsTheTurn()
  {
    // The guard's critical fires on the 13th breaker-counted failure, and the call AFTER it ends
    // the turn: the 14th call is the one that returns the stop line.
    int calls = ToolRepeatGuard.BreakerCriticalAt + 1;
    ChatMessage[] script =
    [
      .. Enumerable.Range(1, calls)
          .Select(index => CallsTool("c" + index.ToString(CultureInfo.InvariantCulture), ToolName)),
      Answers("never reached"),
    ];
    using ScriptedChatClient client = new(script);
    ProbeTool tool = new(ToolName, _ => new ToolResult("Error [ExecParseError]: bad program.", true));
    (AIAgent agent, List<bool> terminates, List<string> returned) =
        Build(client, [tool], new ToolRegistry([tool]));

    _ = await RunAsync(agent, TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Equal(calls, returned.Count);
    Assert.StartsWith("Error [RepeatGuardStop]:", returned[^1], StringComparison.Ordinal);
    Assert.All(returned.Take(calls - 1),
        result => Assert.StartsWith("Error [ExecParseError]:", result, StringComparison.Ordinal));
    Assert.True(terminates[^1]);
    Assert.DoesNotContain(true, terminates.Take(calls - 1));
  }

  // ── the grant policy refuses without running anything ────────────────────

  /// <summary>A tool outside the granted set is refused by name, never invoked, and the turn
  ///     continues to its answer.</summary>
  [Fact]
  public async Task UngrantedTool_IsRefused_AndNeverRuns_AndTheTurnContinues()
  {
    using ScriptedChatClient client = new(CallsTool("c1", ToolName), Answers("the answer"));
    ProbeTool tool = new(ToolName);
    ToolGrantPolicy grants = new(new Dictionary<string, string>
    {
      [ToolGrantPolicy.AllowKey] = ToolGrantPolicy.DoorTool,
    });
    (AIAgent agent, List<bool> terminates, _) =
        Build(client, [tool], new ToolRegistry([tool]), grants);

    AgentResponse response = await RunAsync(agent, TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Equal("the answer", response.Text);
    Assert.Equal(0, tool.Executed);
    Assert.Equal(GrantViolation.For(ToolName), Assert.Single(ToolResults(client.Conversations[1])));
    Assert.DoesNotContain(true, terminates);
  }

  // ── an unknown name is a result, never a failure ─────────────────────────

  /// <summary>A name the registry does not hold is refused as UnknownTool and the turn continues:
  ///     an unknown tool must not fail the turn.</summary>
  [Fact]
  public async Task UnknownTool_IsRefused_AndTheTurnContinues()
  {
    using ScriptedChatClient client = new(CallsTool("c1", "ghost"), Answers("the answer"));
    ProbeTool tool = new(ToolName);
    ProbeTool advertisedOnly = new("ghost");
    (AIAgent agent, List<bool> terminates, _) =
        Build(client, [tool, advertisedOnly], new ToolRegistry([tool]));

    AgentResponse response = await RunAsync(agent, TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Equal("the answer", response.Text);
    Assert.Equal(0, advertisedOnly.Executed);
    Assert.StartsWith("Error [UnknownTool]:", Assert.Single(ToolResults(client.Conversations[1])),
        StringComparison.Ordinal);
    Assert.DoesNotContain(true, terminates);
  }

  /// <summary>An exec action reached for as a top-level tool is named as such, because the action
  ///     is real and only its route is wrong.</summary>
  [Fact]
  public async Task ExecActionAsTopLevelTool_NamesTheRouteInsideExec()
  {
    using ScriptedChatClient client = new(CallsTool("c1", ExecAction), Answers("the answer"));
    ProbeTool tool = new(ToolName);
    ProbeTool advertisedOnly = new(ExecAction);
    (AIAgent agent, _, _) = Build(client, [tool, advertisedOnly], new ToolRegistry([tool]));

    _ = await RunAsync(agent, TestContext.Current.CancellationToken).ConfigureAwait(true);

    string refusal = Assert.Single(ToolResults(client.Conversations[1]));
    Assert.StartsWith("Error [UnknownTool]:", refusal, StringComparison.Ordinal);
    Assert.Contains("Tools.read(...)", refusal, StringComparison.Ordinal);
  }

  // ── an interrupted batch stays well-formed ───────────────────────────────

  /// <summary>A turn cancelled while a call is in flight answers that call and every later call in
  ///     the batch with the synthetic interrupted result, so the conversation keeps one result per
  ///     call and no later call runs.</summary>
  [Fact]
  public async Task CancelledMidCall_ReturnsTheInterruptedResult_ForThatCallAndEveryLaterOne()
  {
    using CancellationTokenSource cts = new();
    using ScriptedChatClient client = new(CallsBoth("b1", "b2", ToolName), Answers("never reached"));
    ProbeTool tool = new(ToolName, _ =>
    {
      cts.Cancel();
      throw new OperationCanceledException(cts.Token);
    });
    (AIAgent agent, List<bool> terminates, _) = Build(client, [tool], new ToolRegistry([tool]));

    _ = await RunAsync(agent, cts.Token).ConfigureAwait(true);

    List<string> results = ToolResults(client.Conversations[^1]);
    Assert.Equal(2, results.Count);
    Assert.All(results, result => Assert.Equal(Agent.InterruptedToolResult, result));
    Assert.Equal(1, tool.Executed);
    Assert.DoesNotContain(true, terminates);
  }

  // ── a throwing tool is a result, not a failed turn ───────────────────────

  /// <summary>A tool whose execution throws returns its failure as text and the turn continues:
  ///     no exception escapes the handler.</summary>
  [Fact]
  public async Task ThrowingTool_ReturnsToolFailure_AndTheTurnContinues()
  {
    using ScriptedChatClient client = new(CallsTool("c1", ToolName), Answers("the answer"));
    ThrowingTool tool = new(ToolName);
    (AIAgent agent, List<bool> terminates, _) = Build(client, [tool], new ToolRegistry([tool]));

    AgentResponse response = await RunAsync(agent, TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Equal("the answer", response.Text);
    Assert.Equal("Error [ToolFailure]: InvalidOperationException: boom",
        Assert.Single(ToolResults(client.Conversations[1])));
    Assert.DoesNotContain(true, terminates);
  }

  // ── a successful call reports and carries its content ────────────────────

  /// <summary>A call that runs reports the call and its result to the turn's observers, in the
  ///     order and shape the loop used: the call before it runs, the result after.
  ///     </summary>
  [Fact]
  public async Task SuccessfulCall_ReportsTheCallThenTheResult_WithTheLoopsArgumentOrder()
  {
    using ScriptedChatClient client = new(CallsTool("c1", ToolName), Answers("the answer"));
    ProbeTool tool = new(ToolName, _ => new ToolResult("tool output", false, "Probe"));
    List<string> observed = [];
    TurnCallbacks callbacks = new(
        OnToolCall: (name, arguments, position, count) => observed.Add(
            "call " + name + " " + position.ToString(CultureInfo.InvariantCulture) + "/"
                + count.ToString(CultureInfo.InvariantCulture) + " " + arguments),
        OnToolResult: (name, summary, content, isError, rich) => observed.Add(
            "result " + name + " " + summary + " " + content + " "
                + (isError ? "error" : "ok") + " " + (rich?.Title ?? "-")));
    (AIAgent agent, List<bool> terminates, _) =
        Build(client, [tool], new ToolRegistry([tool]), callbacks: callbacks);

    _ = await RunAsync(agent, TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Equal(
    [
      "call probe 1/1 {\"timeoutSeconds\":30}",
      "result probe ok tool output ok Probe",
    ],
        observed);
    Assert.Equal("tool output", Assert.Single(ToolResults(client.Conversations[1])));
    Assert.DoesNotContain(true, terminates);
  }

  /// <summary>A result carrying images reaches the model as the content followed by one data part
  ///     per image, so a picture survives the loop.
  ///     </summary>
  [Fact]
  public async Task ImageResult_ReachesTheModel_AsContentFollowedByOneDataPartPerImage()
  {
    const string OnePixelPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";
    using ScriptedChatClient client = new(CallsTool("c1", ToolName), Answers("the answer"));
    ProbeTool tool = new(ToolName, _ => new ToolResult("shot taken", false,
        Images: [new ToolResultImage("image/png", OnePixelPng)]));
    (AIAgent agent, _, _) = Build(client, [tool], new ToolRegistry([tool]));

    _ = await RunAsync(agent, TestContext.Current.CancellationToken).ConfigureAwait(true);

    FunctionResultContent result = Assert.Single(
        client.Conversations[1].SelectMany(message => message.Contents).OfType<FunctionResultContent>());
    List<AIContent> contents = Assert.IsType<List<AIContent>>(result.Result);
    Assert.Equal("shot taken", Assert.IsType<TextContent>(contents[0]).Text);
    Assert.Equal("image/png", Assert.IsType<DataContent>(contents[1]).MediaType);
  }

  // ── the budget belongs to the tool, not to the invoker ───────────────────

  /// <summary>THE TOOL OWNS ITS BUDGET. A call whose arguments carry no budget reaches the tool,
  ///     which parses its own envelope and refuses the call itself: the invoker parses nothing, so
  ///     the contract is applied exactly once and at the layer that owns it.</summary>
  [Fact]
  public async Task MissingBudget_ReachesTheTool_WhichRefusesItItself()
  {
    using ScriptedChatClient client = new(
        CallsTool("c1", ToolName, []), Answers("the answer"));
    ProbeTool tool = new(ToolName);
    (AIAgent agent, List<bool> terminates, _) = Build(client, [tool], new ToolRegistry([tool]));

    AgentResponse response = await RunAsync(agent, TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Equal("the answer", response.Text);
    Assert.Equal(1, tool.Executed);
    Assert.Equal("tool output", Assert.Single(ToolResults(client.Conversations[1])));
    Assert.DoesNotContain(true, terminates);
  }
}
