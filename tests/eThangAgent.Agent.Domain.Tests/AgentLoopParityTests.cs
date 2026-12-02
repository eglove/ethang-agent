using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>THE TURN'S OBSERVABLE CONTRACT, asserted through the harness's own conversation rather
///     than through the loop that used to build it. Every case here is one the pre-migration loop
///     satisfied; what changed is who runs the tool loop, not what a turn leaves behind.
///     <para>THE CONVERSATION IS THE ASSERTION SURFACE: a turn's result, its messages in order, and
///     the failure code it returned are everything a caller can see, so they are everything these
///     tests read.</para></summary>
public class AgentLoopParityTests
{
  private static readonly ModelConfig Config = ModelConfig.Create("test-model", 100, 0.5f, 8192).Value!;

  /// <summary>One iteration per queued response; an exhausted script answers plainly so a short
  ///     run still terminates.</summary>
  private sealed class ScriptedProvider(params Result<ModelResponse>[] responses) : IModelProvider
  {
    private readonly Queue<Result<ModelResponse>> _responses = new(responses);

    public int Calls { get; private set; }

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request,
        CancellationToken ct = default)
    {
      Calls++;
      return Task.FromResult(_responses.Count > 0
          ? _responses.Dequeue()
          : Result.Success(new ModelResponse("done", [])));
    }

    public Task<Result<ModelResponse>> SendStreamingAsync(ModelConfig config, ModelRequest request,
        Action<string>? onContentDelta = null, Action<string>? onReasoningDelta = null,
        CancellationToken ct = default) => SendAsync(config, request, ct);
  }

  private sealed class NamedTool(string name, string content) : ITool
  {
    public ToolDefinition Definition { get; } = new(name, "desc", []);

    public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
        => Task.FromResult(new ToolResult(content, false));
  }

  private static ModelResponse CallsTool(string id, string name) =>
      new(null, [new ToolCallRequest(id, name, "{}")]);

  /// <summary>A turn where the model answers directly: one user message and one assistant message,
  ///     and the answer is the turn's value.</summary>
  [Fact]
  public async Task DirectAnswer_Succeeds_AndAppendsOneUserAndOneAssistantMessage()
  {
    Agent agent = new(new ScriptedProvider(Result.Success(new ModelResponse("the answer", []))),
        new Conversation(), Config, new ToolRegistry([]));

    Result<string> result = await agent.SendMessage("hi", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal("the answer", result.Value);
    IReadOnlyList<Message> messages = agent.Conversation.Messages;
    Assert.Equal(2, messages.Count);
    Assert.Equal(Role.User, messages[0].Role);
    Assert.Equal("hi", messages[0].Content);
    Assert.Equal(Role.Assistant, messages[1].Role);
    Assert.Equal("the answer", messages[1].Content);
  }

  /// <summary>A turn that calls one tool then answers: user, assistant-with-the-call, the tool's
  ///     result, then the answer — in that order, which is the protocol every later request needs.
  ///     </summary>
  [Fact]
  public async Task ToolThenAnswer_AppendsUserAssistantToolAssistant_InThatOrder()
  {
    Agent agent = new(new ScriptedProvider(
            Result.Success(CallsTool("c1", "read")),
            Result.Success(new ModelResponse("done", []))),
        new Conversation(), Config, new ToolRegistry([new NamedTool("read", "file content")]));

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal("done", result.Value);
    IReadOnlyList<Message> messages = agent.Conversation.Messages;
    Assert.Equal(4, messages.Count);
    Assert.Equal(Role.User, messages[0].Role);
    Assert.Equal(Role.Assistant, messages[1].Role);
    Assert.Equal("c1", Assert.Single(messages[1].ToolCalls!).Id);
    Assert.Equal(Role.Tool, messages[2].Role);
    Assert.Equal("c1", messages[2].ToolCallId);
    Assert.Equal("file content", messages[2].Content);
    Assert.Equal(Role.Assistant, messages[3].Role);
  }

  /// <summary>An empty answer is not a finished turn: the budget is spent and the turn fails with
  ///     the code the loop always returned.</summary>
  [Fact]
  public async Task EmptyAnswer_Fails_WithTheEmptyAnswerCode()
  {
    Agent agent = new(new ScriptedProvider(
            Result.Success(new ModelResponse("", [])),
            Result.Success(new ModelResponse("", [])),
            Result.Success(new ModelResponse("", []))),
        new Conversation(), Config, new ToolRegistry([]),
        new AgentOptions { MaxAutoContinuations = 1 });

    Result<string> result = await agent.SendMessage("hi", ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal(Agent.MaxEmptyAnswersCode, result.Error.Code);
  }

  /// <summary>A provider that overflows once and then serves the turn: the recovery prunes and
  ///     re-sends, and the turn succeeds — once, not repeatedly.</summary>
  [Fact]
  public async Task ContextOverflowThenSuccess_RecoversOnce_AndSucceeds()
  {
    // The recovery is a FORCED prune, so the conversation must hold something evictable: against
    // the 1,000-token window the pruner keeps the last groups and removes the rest.
    Conversation conversation = new();
    conversation.Seed([new Message(Role.User, "task", DateTimeOffset.UtcNow)]);
    for (int i = 0; i < 10; i++)
    {
      conversation.Seed(
      [
          new Message(Role.User, new string((char)('a' + i), 400), DateTimeOffset.UtcNow),
          new Message(Role.Assistant, new string((char)('a' + i), 100), DateTimeOffset.UtcNow),
      ]);
    }

    ScriptedProvider provider = new(
        Result.Failure<ModelResponse>(new DomainError(Agent.ContextWindowExceededCode,
            "the request exceeded the model's context window.")),
        Result.Success(new ModelResponse("recovered", [])));
    Agent agent = new(provider, conversation, Config, new ToolRegistry([]),
        new AgentOptions { WindowSource = new FixedWindow(1000) });

    Result<string> result = await agent.SendMessage("hi", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.IsSuccess ? "" : result.Error.Code);
    Assert.Equal("recovered", result.Value);
    Assert.Equal(2, provider.Calls); // one forced prune, one re-send, and no second attempt
    _ = Assert.Single(conversation.Messages,
        message => message.Content.StartsWith(Agent.PruneNoticePrefix, StringComparison.Ordinal));
  }

  /// <summary>A turn cancelled before its first model call fails with the cancellation code and
  ///     leaves the conversation well-formed: no assistant message, and the user's own text in
  ///     place.</summary>
  [Fact]
  public async Task CancelledTurn_FailsWithTheCancellationCode_AndLeavesNoPartialAnswer()
  {
    using CancellationTokenSource cts = new();
    await cts.CancelAsync();
    Agent agent = new(new ScriptedProvider(Result.Success(new ModelResponse("never reached", []))),
        new Conversation(), Config, new ToolRegistry([]));

    Result<string> result = await agent.SendMessage("hi", ct: cts.Token);

    Assert.False(result.IsSuccess);
    Assert.Equal(Agent.TurnCancelledCode, result.Error.Code);
    Assert.DoesNotContain(agent.Conversation.Messages, message => message.Role is Role.Assistant);
  }

  /// <summary>A walk whose first entry is rejected serves the turn on the second, and the dropped
  ///     model is reported with its own reason.</summary>
  [Fact]
  public async Task ModelWalk_FirstEntryRejected_SecondServes_AndTheDropIsReported()
  {
    ScriptedProvider head = new(Result.Failure<ModelResponse>(new DomainError("ModelRejected",
        "the model refused the request.")));
    ScriptedProvider backup = new(Result.Success(new ModelResponse("served by the backup", [])));
    Agent agent = new(head, new Conversation(), Config, new ToolRegistry([]),
        new AgentOptions
        {
          ModelWalk = new ModelWalkSource(
              new SessionModelPreferences
              {
                Entries =
                [
                  new ModelSelectionEntry("vendor/head", "vendor"),
                  new ModelSelectionEntry("vendor/backup", "vendor"),
                ],
              },
              "vendor",
              new FakeResolver(new Dictionary<string, IModelProvider>
              {
                ["vendor/head"] = head,
                ["vendor/backup"] = backup,
              })),
        });
    List<(string Model, string? Vendor, string Code)> dropped = [];

    Result<string> result = await agent.SendMessage("go",
        new TurnCallbacks(OnModelDropped: (model, vendor, code, _) => dropped.Add((model, vendor, code))),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal("served by the backup", result.Value);
    (string model, string? vendor, string code) = Assert.Single(dropped);
    Assert.Equal("vendor/head", model);
    Assert.Equal("vendor", vendor);
    Assert.Equal("ModelRejected", code);
  }

  /// <summary>Resolves a provider by the vendor an entry names, recording every ask.</summary>
  private sealed class FakeResolver(IReadOnlyDictionary<string, IModelProvider> providers)
      : IModelProviderResolver
  {
    public Result<IModelProvider> Resolve(string vendorId, ModelConfig config)
        => providers.TryGetValue(config.ModelId, out IModelProvider? provider)
            ? Result.Success(provider)
            : Result.Failure<IModelProvider>(new DomainError("NoModelVendor", "no provider for " + vendorId));

    public Result<IModelCatalog> Catalog(string vendorId)
        => Result.Failure<IModelCatalog>(new DomainError("NoCatalog", "no catalog for " + vendorId));
  }

  /// <summary>Answers one fixed context window, so an overflow recovery has a window to plan a
  ///     prune against.</summary>
  private sealed class FixedWindow(int window) : IContextWindowSource
  {
    public Task<int?> WindowForAsync(string modelId, string? vendorId = null,
        CancellationToken ct = default) => Task.FromResult<int?>(window);
  }
}
