using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>Loop wiring of the reasoning loop guard: a streaming attempt whose reasoning
///     repeats is cancelled mid-stream, the looping text is withdrawn, a nudge is stated,
///     and the request is re-sent; past the nudge budget the turn ends with
///     ReasoningLoopStop. A provider that delivers its reasoning as one body is checked
///     after the response.</summary>
public class AgentReasoningLoopTests
{
  private static readonly string[] CycleItems =
  [
    "Wait, I should check if ReportUsage is called for every error. Yes, it's called for every error because SendOnceAsync calls ReportUsage for errors too. So the statusline will update after every error. This is correct.\nI'll do it.\n",
    "Wait, I should check if ReportUsage is called for every success. Yes, it's called for every success because SendOnceAsync calls ReportUsage for successes too. So the statusline will update after every success. This is correct.\nI'll do it.\n",
    "Wait, I should check if ReportUsage is called for every content delta. No, it's not called for content deltas because SendOnceAsync returns early. This is correct.\nI'll do it.\n",
    "Wait, I should check if ReportUsage is called for every reasoning delta. No, it's not called for reasoning deltas because SendOnceAsync returns early. This is correct.\nI'll do it.\n",
  ];

  private static readonly string LoopText =
      string.Concat(Enumerable.Repeat(string.Concat(CycleItems), 4));

  private static ModelConfig DefaultConfig =>
      ModelConfig.Create("test-model", 100, 0.5f, 8192).Value!;

  private sealed record Attempt(
      Func<Action<string>?, Action<string>?, CancellationToken, Result<ModelResponse>> Run);

  /// <summary>Replays one scripted attempt per provider call and records every request
  ///     the agent sent, so a test can assert what the re-sent request carried.</summary>
  private sealed class ScriptedStreamProvider(params Attempt[] attempts) : IModelProvider
  {
    private readonly Queue<Attempt> _attempts = new(attempts);

    public int Calls { get; private set; }

    public List<ModelRequest> Requests { get; } = [];

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request,
        CancellationToken ct = default)
        => throw new NotSupportedException("the agent loop must use SendStreamingAsync.");

    public Task<Result<ModelResponse>> SendStreamingAsync(ModelConfig config, ModelRequest request,
        Action<string>? onContentDelta = null, Action<string>? onReasoningDelta = null,
        CancellationToken ct = default)
    {
      Calls++;
      Requests.Add(request);
      return Task.FromResult(_attempts.Dequeue().Run(onContentDelta, onReasoningDelta, ct));
    }
  }

  private sealed class EchoTool : ITool
  {
    public ToolDefinition Definition { get; } = new("exec", "desc", []);

    public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
        => Task.FromResult(new ToolResult("ok", false));
  }

  /// <summary>Streams the looping reasoning in chunks; an attempt that honors cancellation
  ///     returns the provider's timeout failure once the guard cancelled its token.</summary>
  private static Attempt Looping(bool honorCancellation) => new((_, onReasoningDelta, ct) =>
  {
    for (int i = 0; i < LoopText.Length; i += 100)
    {
      onReasoningDelta?.Invoke(LoopText[i..Math.Min(i + 100, LoopText.Length)]);
      if (honorCancellation && ct.IsCancellationRequested)
      {
        return Result.Failure<ModelResponse>(new DomainError("ProviderTimeout", "Request timed out."));
      }
    }

    return Result.Success(new ModelResponse("looped but finished", []));
  });

  private static Attempt Answering(string answer) => new((_, _, _) =>
      Result.Success(new ModelResponse(answer, [])));

  private static Attempt ToolCallWithLoopingReasoning(string callId) => new((_, _, _) =>
      Result.Success(new ModelResponse(null, [new ToolCallRequest(callId, "exec", "{}")])
      {
        Reasoning = LoopText,
      }));

  [Fact]
  public async Task LoopingStream_CancelsWithdrawsNudgesAndResends()
  {
    List<string> system = [];
    int rewinds = 0;
    ScriptedStreamProvider provider = new(Looping(honorCancellation: true), Answering("done"));
    Agent agent = new(provider, new Conversation(), DefaultConfig, new ToolRegistry([]));

    Result<string> result = await agent.SendMessage("go", new TurnCallbacks(
        OnReasoningDelta: _ => { },
        OnSystemMessage: system.Add,
        OnStreamRewind: () => rewinds++),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.Error?.Message);
    Assert.Equal("done", result.Value);
    Assert.Equal(2, provider.Calls);
    Assert.Equal(1, rewinds);
    Assert.Contains(system, line => line.StartsWith(Agent.ReasoningLoopNudge, StringComparison.Ordinal));
    Assert.Contains(agent.Conversation.Messages,
        m => m.Role is Role.System && m.Content.StartsWith(Agent.ReasoningLoopNudge, StringComparison.Ordinal));
    Assert.Contains(provider.Requests[1].Messages,
        m => m.Role is Role.System && m.Content.StartsWith(Agent.ReasoningLoopNudge, StringComparison.Ordinal));
  }

  [Fact]
  public async Task AlwaysLooping_EndsTurnWithReasoningLoopStop()
  {
    ScriptedStreamProvider provider = new(
        Looping(honorCancellation: true),
        Looping(honorCancellation: true),
        Looping(honorCancellation: true),
        Answering("never reached"));
    Agent agent = new(provider, new Conversation(), DefaultConfig, new ToolRegistry([]));

    Result<string> result = await agent.SendMessage("go",
        new TurnCallbacks(OnReasoningDelta: _ => { }),
        ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal(Agent.ReasoningLoopStopCode, result.Error.Code);
    Assert.Equal(Agent.MaxReasoningLoopNudges + 1, provider.Calls);
    Message last = agent.Conversation.Messages[^1];
    Assert.Equal(Role.System, last.Role);
    Assert.Equal(Agent.ReasoningLoopStopLine, last.Content);
  }

  [Fact]
  public async Task ProviderIgnoringCancellation_StillBreaksLoop()
  {
    ScriptedStreamProvider provider = new(
        Looping(honorCancellation: false),
        Answering("done"));
    Agent agent = new(provider, new Conversation(), DefaultConfig, new ToolRegistry([]));

    Result<string> result = await agent.SendMessage("go",
        new TurnCallbacks(OnReasoningDelta: _ => { }),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.Error?.Message);
    Assert.Equal("done", result.Value);
    Assert.Equal(2, provider.Calls);
    Assert.Contains(agent.Conversation.Messages,
        m => m.Role is Role.System && m.Content.StartsWith(Agent.ReasoningLoopNudge, StringComparison.Ordinal));
  }

  [Fact]
  public async Task PostResponseLoopingReasoning_WithToolCalls_InjectsNudge()
  {
    ScriptedStreamProvider provider = new(
        ToolCallWithLoopingReasoning("c1"),
        Answering("done"));
    Agent agent = new(provider, new Conversation(), DefaultConfig,
        new ToolRegistry([new EchoTool()]));

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.Error?.Message);
    Assert.Equal("done", result.Value);
    Assert.Equal(2, provider.Calls);
    Assert.Contains(provider.Requests[1].Messages,
        m => m.Role is Role.System && m.Content.StartsWith(Agent.ReasoningLoopNudge, StringComparison.Ordinal));
  }

  [Fact]
  public async Task PostResponseLoopingReasoning_ExhaustedBudget_EndsTurn()
  {
    ScriptedStreamProvider provider = new(
        ToolCallWithLoopingReasoning("c1"),
        ToolCallWithLoopingReasoning("c2"),
        ToolCallWithLoopingReasoning("c3"),
        Answering("never reached"));
    Agent agent = new(provider, new Conversation(), DefaultConfig,
        new ToolRegistry([new EchoTool()]));

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal(Agent.ReasoningLoopStopCode, result.Error.Code);
    Assert.Equal(Agent.MaxReasoningLoopNudges + 1, provider.Calls);
    Message last = agent.Conversation.Messages[^1];
    Assert.Equal(Agent.ReasoningLoopStopLine, last.Content);
  }

  [Fact]
  public async Task PostResponseLoopingReasoning_WithoutToolCalls_CompletesAnswer()
  {
    ScriptedStreamProvider provider = new(new Attempt((_, _, _) =>
        Result.Success(new ModelResponse("done", []) { Reasoning = LoopText })));
    Agent agent = new(provider, new Conversation(), DefaultConfig, new ToolRegistry([]));

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.Error?.Message);
    Assert.Equal("done", result.Value);
    Assert.DoesNotContain(agent.Conversation.Messages, m => m.Role is Role.System
        && m.Content.StartsWith(Agent.ReasoningLoopNudge, StringComparison.Ordinal));
  }

  [Fact]
  public async Task LoopingStream_CancelsTheAttemptMidStream()
  {
    bool cancelledMidway = false;
    Attempt attempt = new((_, onReasoningDelta, ct) =>
    {
      for (int i = 0; i < LoopText.Length; i += 50)
      {
        onReasoningDelta?.Invoke(LoopText[i..Math.Min(i + 50, LoopText.Length)]);
        if (ct.IsCancellationRequested)
        {
          cancelledMidway = true;
          break;
        }
      }

      return Result.Success(new ModelResponse("looped but finished", []));
    });
    ScriptedStreamProvider provider = new(attempt, Answering("done"));
    Agent agent = new(provider, new Conversation(), DefaultConfig, new ToolRegistry([]));

    Result<string> result = await agent.SendMessage("go",
        new TurnCallbacks(OnReasoningDelta: _ => { }),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.Error?.Message);
    Assert.Equal("done", result.Value);
    Assert.True(cancelledMidway, "the attempt's token was cancelled while the reasoning streamed");
  }

  private static Attempt ToolCallWithCleanReasoning(string callId) => new((_, _, _) =>
      Result.Success(new ModelResponse(null, [new ToolCallRequest(callId, "exec", "{}")])
      {
        Reasoning = "The sweep runs on its own timer, so the next step is the test for the new tables.",
      }));

  [Fact]
  public async Task Nudge_NamesTheLineThatRecurred()
  {
    List<string> system = [];
    ScriptedStreamProvider provider = new(Looping(honorCancellation: true), Answering("done"));
    Agent agent = new(provider, new Conversation(), DefaultConfig, new ToolRegistry([]));

    Result<string> result = await agent.SendMessage("go", new TurnCallbacks(
        OnReasoningDelta: _ => { },
        OnSystemMessage: system.Add),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.Error?.Message);
    Assert.Contains(system, line => line.StartsWith(Agent.ReasoningLoopNudge, StringComparison.Ordinal)
        && line.Contains("ReportUsage", StringComparison.Ordinal));
  }

  [Fact]
  public async Task NudgeBudget_IsSpentAgainAfterAReplyWhoseReasoningDidNotRecur()
  {
    ScriptedStreamProvider provider = new(
        ToolCallWithLoopingReasoning("c1"),
        ToolCallWithCleanReasoning("c2"),
        ToolCallWithLoopingReasoning("c3"),
        ToolCallWithLoopingReasoning("c4"),
        ToolCallWithLoopingReasoning("c5"),
        Answering("never reached"));
    Agent agent = new(provider, new Conversation(), DefaultConfig,
        new ToolRegistry([new EchoTool()]));

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal(Agent.ReasoningLoopStopCode, result.Error.Code);
    Assert.Equal(Agent.MaxReasoningLoopNudges + 3, provider.Calls);
  }
}
