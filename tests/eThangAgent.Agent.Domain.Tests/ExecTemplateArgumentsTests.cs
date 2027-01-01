using System.Text.Json;
using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>An exec call the model wrote as the literal markdown template enters the
///     conversation as the canonical JSON arguments object, so history replay, the transcript
///     card, the repeat guard and the tool itself all read the same JSON.</summary>
public class ExecTemplateArgumentsTests
{
  private const string TemplateText =
      "---\ntitle: run a probe\ntimeoutSeconds: 45\n---\n\n```csharp\nvar r = Shell(\"git\", \"status\", \"--short\");\nreturn r.Stdout;\n```";

  private const string ProgramText = "var r = Shell(\"git\", \"status\", \"--short\");\nreturn r.Stdout;";

  private static ModelConfig Config =>
      ModelConfig.Create("test-model", 100, 0.5f, 8192).Value!;

  [Fact]
  public async Task TemplateArguments_AreRecordedAsCanonicalJson_AndReachTheEngineVerbatim()
  {
    CapturingEngine engine = new();
    ExecTool exec = new(engine, ExecOptions.Default, NullExecActivitySink.Instance);
    FakeProvider provider = new(
        Result.Success(new ModelResponse(null,
            [new ToolCallRequest("call_1", "exec", TemplateText)])),
        Result.Success(new ModelResponse("done", [])));
    Agent agent = new(provider, new Conversation(), Config, new ToolRegistry([exec]));

    Result<string> result = await agent.SendMessage("run it", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.Error?.Message);
    Message assistant = agent.Conversation.Messages[1];
    ToolCall call = Assert.Single(assistant.ToolCalls!);
    using JsonDocument doc = JsonDocument.Parse(call.Arguments);
    Assert.Equal("run a probe", doc.RootElement.GetProperty("title").GetString());
    Assert.Equal(45, doc.RootElement.GetProperty("timeoutSeconds").GetInt32());
    Assert.Equal(ProgramText, doc.RootElement.GetProperty("program").GetString());
    Assert.NotNull(engine.Seen);
    Assert.Equal(ProgramText, engine.Seen.Text);
    Assert.Equal(TimeSpan.FromSeconds(45), engine.Seen.Budget);
  }

  [Fact]
  public async Task TemplateArguments_AreReplayedToTheNextModelRequestAsJson()
  {
    CapturingEngine engine = new();
    ExecTool exec = new(engine, ExecOptions.Default, NullExecActivitySink.Instance);
    FakeProvider provider = new(
        Result.Success(new ModelResponse(null,
            [new ToolCallRequest("call_1", "exec", TemplateText)])),
        Result.Success(new ModelResponse("done", [])));
    Agent agent = new(provider, new Conversation(), Config, new ToolRegistry([exec]));

    _ = await agent.SendMessage("run it", ct: TestContext.Current.CancellationToken);

    Assert.Equal(2, provider.RequestsSeen.Count);
    Message replayed = provider.RequestsSeen[1].Messages
        .Single(m => m.Role == Role.Assistant && m.ToolCalls is { Count: > 0 });
    ToolCall call = Assert.Single(replayed.ToolCalls!);
    using JsonDocument doc = JsonDocument.Parse(call.Arguments);
    Assert.Equal(ProgramText, doc.RootElement.GetProperty("program").GetString());
    Assert.Equal(45, doc.RootElement.GetProperty("timeoutSeconds").GetInt32());
    Assert.Equal("run a probe", doc.RootElement.GetProperty("title").GetString());
  }

  [Fact]
  public async Task JsonArguments_AreRecordedUnchanged()
  {
    CapturingEngine engine = new();
    ExecTool exec = new(engine, ExecOptions.Default, NullExecActivitySink.Instance);
    const string json = /*lang=json,strict*/ "{\"timeoutSeconds\":30,\"title\":\"t\",\"program\":\"return 1;\"}";
    FakeProvider provider = new(
        Result.Success(new ModelResponse(null,
            [new ToolCallRequest("call_1", "exec", json)])),
        Result.Success(new ModelResponse("done", [])));
    Agent agent = new(provider, new Conversation(), Config, new ToolRegistry([exec]));

    Result<string> result = await agent.SendMessage("run it", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.Error?.Message);
    Message assistant = agent.Conversation.Messages[1];
    Assert.Equal(json, Assert.Single(assistant.ToolCalls!).Arguments);
  }

  private sealed class CapturingEngine : IExecEngine
  {
    public ExecProgram? Seen { get; private set; }

    public Task<Result<IReadOnlyList<ExecParseError>>> ValidateAsync(ExecProgram program, CancellationToken ct = default)
        => Task.FromResult(Result.Success<IReadOnlyList<ExecParseError>>([]));

    public Task<ExecRunResult> ExecuteAsync(ExecProgram program, CancellationToken ct = default)
    {
      Seen = program;
      return Task.FromResult(ExecRunResult.Completed("ok"));
    }
  }
}
