using System.Globalization;
using eThangAgent.ToolDomain;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>ONE TURN RUNS ON THE AGENT RUNTIME: the agent advertises exactly the tools it is
///     given, calls one tool and then answers in two model calls, keeps going past the
///     runtime's default iteration cap, and carries a tool's error text back to the model as a
///     result rather than failing the turn.
///     <para>EVERY CASE DRIVES A SCRIPTED <see cref="IChatClient"/>, so what is asserted is the
///     pipeline's own behaviour: the caps are read off the built
///     <see cref="FunctionInvokingChatClient"/>, and the advertised names are read off the
///     request the agent actually sent.</para></summary>
public class ChatClientAgentLoopTests
{
  private const string ToolName = "probe";

  /// <summary>One scripted model call: the tool call it requests with the arguments it names,
  ///     or the answer it gives.</summary>
  private sealed record Reply(IReadOnlyDictionary<string, object?>? CallArguments, string? Answer);

  /// <summary>A model that answers from a script and records every request it was sent, so
  ///     the advertised tools and the conversation the model saw are both observable.
  ///     </summary>
  private sealed class ScriptedChatClient(params Reply[] replies) : IChatClient
  {
    private int _next;

    public List<ChatOptions?> Requests { get; } = [];

    public List<IReadOnlyList<ChatMessage>> Conversations { get; } = [];

    public int Calls => Requests.Count;

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
      Requests.Add(options);
      Conversations.Add([.. messages]);
      Reply reply = replies[Math.Min(_next++, replies.Length - 1)];
      ChatMessage message = reply.CallArguments is { } arguments
          ? new ChatMessage(ChatRole.Assistant,
              [new FunctionCallContent("call_" + _next.ToString("D", CultureInfo.InvariantCulture),
                  ToolName, new Dictionary<string, object?>(arguments))])
          : new ChatMessage(ChatRole.Assistant, reply.Answer ?? string.Empty);
      return Task.FromResult(new ChatResponse(message));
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

  /// <summary>A tool that records what it was asked and answers with a fixed result.</summary>
  private sealed class RecordingTool(string name, string content) : ITool
  {
    public List<string> Received { get; } = [];

    public ToolDefinition Definition { get; } = new(name, "probe description",
        [new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber,
            ToolTimeout.ParameterDescription)]);

    public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
    {
      Received.Add(input.JsonArguments);
      return Task.FromResult(new ToolResult(content, false));
    }
  }

  /// <summary>A tool that throws, so the adapter's failure handling is what a throwing tool
  ///     exercises rather than the runtime's own rethrow.</summary>
  private sealed class ThrowingTool(string name) : ITool
  {
    public ToolDefinition Definition { get; } = new(name, "probe description",
        [new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber,
            ToolTimeout.ParameterDescription)]);

    public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default) =>
        throw new InvalidOperationException("boom");
  }

  /// <summary>A context provider that counts how many invocations it was asked to enrich, so
  ///     attachment to the agent is observable.</summary>
  private sealed class ProbeContextProvider : AIContextProvider
  {
    public int Invoked { get; private set; }

    protected override ValueTask<AIContext> ProvideAIContextAsync(
        InvokingContext context, CancellationToken cancellationToken = default)
    {
      ArgumentNullException.ThrowIfNull(context);
      Invoked++;
      return new ValueTask<AIContext>(new AIContext());
    }
  }

  private static Reply CallsTool() =>
      new(new Dictionary<string, object?> { [ToolTimeout.ParameterName] = 30 }, null);

  private static Reply Answers(string text) => new(null, text);

  private static Task<AgentResponse> RunAsync(AIAgent agent, string message) =>
      agent.RunAsync(message, cancellationToken: TestContext.Current.CancellationToken);

  /// <summary>The text the model received as a tool's result. The runtime carries a result as
  ///     a <see cref="FunctionResultContent"/> whose <c>Result</c> is the value the tool
  ///     returned, so the message's own text is empty and the result is read from the
  ///     content.</summary>
  private static string? ToolResultText(IReadOnlyList<ChatMessage> conversation) =>
      conversation
          .SelectMany(message => message.Contents)
          .OfType<FunctionResultContent>()
          .Select(result => result.Result as string)
          .LastOrDefault();

  /// <summary>Both caps are lifted on the client the agent actually runs, so a turn is not
  ///     cut short by the runtime's defaults of 40 iterations and 3 consecutive errors.
  ///     </summary>
  [Fact]
  public void Create_LiftsBothCapsOnTheBuiltPipeline()
  {
    using ScriptedChatClient client = new(Answers("done"));

    AIAgent agent = ChatClientAgentFactory.Create(
        client, "probe-agent", [new RecordingTool("alpha", "one")]);

    FunctionInvokingChatClient pipeline =
        Assert.IsType<FunctionInvokingChatClient>(agent.GetService<FunctionInvokingChatClient>());
    Assert.Equal(int.MaxValue, ChatClientAgentFactory.UnlimitedIterations);
    Assert.Equal(ChatClientAgentFactory.UnlimitedIterations, pipeline.MaximumIterationsPerRequest);
    Assert.Equal(ChatClientAgentFactory.UnlimitedIterations, pipeline.MaximumConsecutiveErrorsPerRequest);
  }

  /// <summary>The names the model was sent are the names given, in order and byte for byte, so
  ///     a runtime default tool cannot reappear in a request.</summary>
  [Fact]
  public async Task RunAsync_AdvertisedToolNames_EqualTheNamesGiven()
  {
    using ScriptedChatClient client = new(Answers("done"));
    AIAgent agent = ChatClientAgentFactory.Create(
        client, "probe-agent", [new RecordingTool("alpha", "one"), new RecordingTool("beta", "two")]);

    AgentResponse response = await RunAsync(agent, "go").ConfigureAwait(true);

    Assert.Equal("done", response.Text);
    ChatOptions sent = Assert.Single(client.Requests)!;
    Assert.Equal(["alpha", "beta"], sent.Tools!.Select(tool => tool.Name));
  }

  /// <summary>One tool call then an answer: two model calls, and the answer is the turn's
  ///     text.</summary>
  [Fact]
  public async Task RunAsync_ToolThenAnswer_CompletesInTwoModelCalls()
  {
    using ScriptedChatClient client = new(CallsTool(), Answers("the answer"));
    RecordingTool tool = new(ToolName, "tool output");
    AIAgent agent = ChatClientAgentFactory.Create(client, "probe-agent", [tool]);

    AgentResponse response = await RunAsync(agent, "go").ConfigureAwait(true);

    Assert.Equal(2, client.Calls);
    Assert.Equal("the answer", response.Text);
    string received = Assert.Single(tool.Received);
    Assert.Contains("\"timeoutSeconds\":30", received, StringComparison.Ordinal);
    Assert.Equal("tool output", ToolResultText(client.Conversations[1]));
  }

  /// <summary>A turn that keeps calling tools is not stopped at the runtime's default cap of
  ///     40: sixty calls then an answer completes, and the answer is returned.</summary>
  [Fact]
  public async Task RunAsync_SixtyToolCalls_IsNotStoppedByTheDefaultCap()
  {
    Reply[] script = [.. Enumerable.Repeat(CallsTool(), 60), Answers("after sixty")];
    using ScriptedChatClient client = new(script);
    RecordingTool tool = new(ToolName, "tool output");
    AIAgent agent = ChatClientAgentFactory.Create(client, "probe-agent", [tool]);

    AgentResponse response = await RunAsync(agent, "go").ConfigureAwait(true);

    Assert.Equal(61, client.Calls);
    Assert.Equal("after sixty", response.Text);
    Assert.Equal(60, tool.Received.Count);
  }

  /// <summary>A tool that returns an error string does not fail the turn: the model sees the
  ///     error and the turn continues to a normal answer.</summary>
  [Fact]
  public async Task RunAsync_ToolErrorString_ReachesTheModelAndTheTurnContinues()
  {
    const string Error = "Error [UnknownParameter]: Unknown parameter(s): bogus. Allowed: timeoutSeconds.";
    using ScriptedChatClient client = new(CallsTool(), Answers("recovered"));
    AIAgent agent = ChatClientAgentFactory.Create(client, "probe-agent", [new RecordingTool(ToolName, Error)]);

    AgentResponse response = await RunAsync(agent, "go").ConfigureAwait(true);

    Assert.Equal("recovered", response.Text);
    Assert.Equal(2, client.Calls);
    Assert.Equal(Error, ToolResultText(client.Conversations[1]));
  }

  /// <summary>The awkward case: a tool that throws does not end the turn. The tool adapter
  ///     catches it and returns the failure as text, so the model reads what went wrong and the
  ///     turn continues to an answer. This is the reason every tool reaches the runtime through
  ///     the adapter: the runtime itself rethrows a throwing function's exception and fails the
  ///     whole turn.</summary>
  [Fact]
  public async Task RunAsync_ThrowingTool_ReachesTheModelAsErrorTextAndTheTurnContinues()
  {
    using ScriptedChatClient client = new(CallsTool(), Answers("after the failure"));
    AIAgent agent = ChatClientAgentFactory.Create(client, "probe-agent", [new ThrowingTool(ToolName)]);

    AgentResponse response = await RunAsync(agent, "go").ConfigureAwait(true);

    Assert.Equal("after the failure", response.Text);
    Assert.Equal(2, client.Calls);
    Assert.Equal("Error [ToolFailure]: InvalidOperationException: boom",
        ToolResultText(client.Conversations[1]));
  }

  /// <summary>A provider handed to the factory is attached to the agent, so a later step can
  ///     supply skills or history through the runtime's own context seam.</summary>
  [Fact]
  public async Task Create_WithProviders_AttachesThemToTheAgent()
  {
    using ScriptedChatClient client = new(Answers("done"));
    ProbeContextProvider provider = new();

    AIAgent agent = ChatClientAgentFactory.Create(
        client, "probe-agent", [new RecordingTool(ToolName, "tool output")], [provider]);

    AgentResponse response = await RunAsync(agent, "go").ConfigureAwait(true);

    Assert.Equal("done", response.Text);
    Assert.Equal(1, provider.Invoked);
  }

  /// <summary>The awkward case: no tools at all still answers directly in one model call, and
  ///     the request carries no tool surface.</summary>
  [Fact]
  public async Task RunAsync_ZeroTools_AnswersDirectlyWithNoToolSurface()
  {
    using ScriptedChatClient client = new(Answers("direct"));
    AIAgent agent = ChatClientAgentFactory.Create(client, "probe-agent", []);

    AgentResponse response = await RunAsync(agent, "go").ConfigureAwait(true);

    Assert.Equal("direct", response.Text);
    Assert.Equal(1, client.Calls);
    ChatOptions sent = Assert.Single(client.Requests)!;
    Assert.True(sent.Tools is null || sent.Tools.Count == 0);
  }
}
