using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>Pins the turn-level measurement: one row per turn splits the turn's wall time
///     between provider calls and tool calls, so a reader can tell whether planning or
///     observation dominates without deriving it from per-call rows.</summary>
public class AgentTurnMeasurementTests
{
  private static ModelConfig DefaultConfig =>
      ModelConfig.Create("test-model", 100, 0.5f, 8192).Value!;

  private sealed class ScriptedProvider(params Result<ModelResponse>[] responses) : IModelProvider
  {
    private readonly Queue<Result<ModelResponse>> _responses = new(responses);

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request,
        CancellationToken ct = default)
        => Task.FromResult(_responses.Count > 0
            ? _responses.Dequeue()
            : Result.Success(new ModelResponse("done", [])));
  }

  private sealed class NamedTool(string name, string content) : ITool
  {
    public ToolDefinition Definition { get; } = new(name, "desc", []);

    public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
        => Task.FromResult(new ToolResult(content, false));
  }

  private sealed class RecordingEventLog : IAgentEventLog
  {
    public List<AgentDomainEvent> Events { get; } = [];

    public Task<Result<string>> AppendEventAsync(AgentDomainEvent domainEvent, CancellationToken ct = default)
    {
      Events.Add(domainEvent);
      return Task.FromResult(Result.Success(domainEvent.AgentId.ToString()));
    }
  }

  private static ModelResponse CallsTool(string id, string name) =>
      new(null, [new ToolCallRequest(id, name, "{}")]);

  [Fact]
  public async Task TurnWithNoToolCalls_RecordsOneModelCallAndZeroToolCalls()
  {
    ScriptedProvider provider = new(Result.Success(new ModelResponse("done", []) { DurationMs = 1500 }));
    RecordingEventLog log = new();
    Agent agent = new(provider, new Conversation(), DefaultConfig, new ToolRegistry([]),
        new AgentOptions { EventLog = log });

    Result<string> result = await agent.SendMessage("hi", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    AgentTurnMeasured measured = Assert.Single(log.Events.OfType<AgentTurnMeasured>());
    Assert.Equal(1, measured.ModelCalls);
    Assert.Equal(0, measured.ToolCalls);
    Assert.Equal(1500, measured.ModelMs);
    Assert.Equal(0, measured.ToolMs);
  }

  [Fact]
  public async Task TurnThatCallsATool_CountsBothModelCallsAndTheToolCall()
  {
    ScriptedProvider provider = new(
        Result.Success(CallsTool("c1", "read")),
        Result.Success(new ModelResponse("done", []) { DurationMs = 700 }));
    RecordingEventLog log = new();
    Agent agent = new(provider, new Conversation(), DefaultConfig,
        new ToolRegistry([new NamedTool("read", "file content")]),
        new AgentOptions { EventLog = log });

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    AgentTurnMeasured measured = Assert.Single(log.Events.OfType<AgentTurnMeasured>());
    Assert.Equal(2, measured.ModelCalls);
    Assert.Equal(1, measured.ToolCalls);
    Assert.Equal(700, measured.ModelMs);
    Assert.True(measured.ToolMs >= 0);
  }

  [Fact]
  public async Task TurnWithNoEventLog_DoesNotFail()
  {
    ScriptedProvider provider = new(Result.Success(new ModelResponse("done", []) { DurationMs = 10 }));
    Agent agent = new(provider, new Conversation(), DefaultConfig, new ToolRegistry([]));

    Result<string> result = await agent.SendMessage("hi", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
  }
}
