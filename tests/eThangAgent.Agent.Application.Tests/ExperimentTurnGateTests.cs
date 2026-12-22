using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using Ag = eThangAgent.AgentDomain.Agent;

namespace eThangAgent.Agent.Application.Tests;

/// <summary>Gate C: the turn-end experiment nudge. One nudge per turn when this session left a
///     prediction without a verdict, never on a closed ledger, never on a failed turn, and
///     byte-identical legacy behavior when the gate is absent. Advisory by contract: the note
///     is weighed when the model claims completion, never obeyed as a turn precondition.</summary>
// Named decision (CA1812): the analyzer cannot see the test-harness instantiations.
#pragma warning disable CA1812
public class ExperimentTurnGateTests
#pragma warning restore CA1812
{
  private const string Key = "sci.alpha/ledger";

  private const string OpenLedger =
      "hypothesis 1: H\nprediction 1 (hypothesis 1): P \u2014 falsified by: dotnet test";

  private sealed class FakeLedgerStore(string? value) : IExperimentLedgerStore
  {
    public Task<Result<string>> ReadAsync(string key, CancellationToken ct = default) =>
        Task.FromResult(string.Equals(key, Key, StringComparison.Ordinal) && value is not null
            ? Result.Success(value)
            : Result.Failure<string>(new DomainError("KeyNotFound", $"'{key}' does not exist.")));

    public Task<Result<int>> AppendAsync(string key, string text, int? expectedVersion,
        CancellationToken ct = default) => Task.FromResult(Result.Success(1));
  }

  private sealed class ScriptedModelProvider : IModelProvider
  {
    private readonly Queue<Result<ModelResponse>> _queue = new();

    public void Queue(Result<ModelResponse> response) => _queue.Enqueue(response);

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request,
        CancellationToken ct = default)
        => Task.FromResult(_queue.Dequeue());
  }

  private sealed class FillerTool : ITool
  {
    public ToolDefinition Definition { get; } = new("filler", "", [], ["timeoutSeconds"]);

    public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default) =>
        Task.FromResult(new ToolResult("ok", false));
  }

  private sealed class Harness
  {
    public Conversation Conversation { get; } = new();
    public ScriptedModelProvider Model { get; } = new();

    public SendMessageCommandHandler Handler(string? ledger)
    {
      SessionExperimentSlugs slugs = new();
      slugs.Touch("alpha");
      ExperimentGate gate = new(new FakeLedgerStore(ledger), slugs);
      Ag agent = new(Model, Conversation,
          ModelConfig.Create("m", 100, 0.5f, 8192).Value!,
          new ToolRegistry([new FillerTool()]));
      return new SendMessageCommandHandler(agent, Conversation, experimentGate: gate);
    }
  }

  [Fact]
  public async Task OpenPrediction_AppendsNudgeOnce()
  {
    Harness h = new();
    SendMessageCommandHandler handler = h.Handler(OpenLedger);
    h.Model.Queue(Result.Success(new ModelResponse("done", [])));

    Result<string> result = await handler.Handle(new SendMessageCommand("go"), ct: TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(result.IsSuccess);
    List<Message> systems = [.. h.Conversation.Messages.Where(m => m.Role == Role.System)];
    _ = Assert.Single(systems);
    Assert.StartsWith("[experiment gate]", systems[0].Content, StringComparison.Ordinal);
    Assert.Contains("1 open prediction(s) in sci.alpha/ledger", systems[0].Content, StringComparison.Ordinal);
    Assert.Contains("Note for your completion claim", systems[0].Content, StringComparison.Ordinal);
    Assert.Contains("not a stop instruction", systems[0].Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ClosedLedger_NoNudge()
  {
    Harness h = new();
    SendMessageCommandHandler handler = h.Handler(
        OpenLedger + "\nverdict 1 (prediction 1): confirmed \u2014 ev");
    h.Model.Queue(Result.Success(new ModelResponse("done", [])));

    Result<string> result = await handler.Handle(new SendMessageCommand("go"), ct: TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(result.IsSuccess);
    Assert.DoesNotContain(h.Conversation.Messages, m => m.Role == Role.System);
  }

  [Fact]
  public async Task NoLedger_NoNudge()
  {
    Harness h = new();
    SendMessageCommandHandler handler = h.Handler(null);
    h.Model.Queue(Result.Success(new ModelResponse("done", [])));

    Result<string> result = await handler.Handle(new SendMessageCommand("go"), ct: TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(result.IsSuccess);
    Assert.DoesNotContain(h.Conversation.Messages, m => m.Role == Role.System);
  }

  [Fact]
  public async Task FailedTurn_NoNudge()
  {
    Harness h = new();
    SendMessageCommandHandler handler = h.Handler(OpenLedger);
    h.Model.Queue(Result.Failure<ModelResponse>(new DomainError("ProviderDown", "no provider")));

    Result<string> result = await handler.Handle(new SendMessageCommand("go"), ct: TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.False(result.IsSuccess);
    Assert.DoesNotContain(h.Conversation.Messages,
        m => m.Role == Role.System && m.Content.StartsWith("[experiment gate]", StringComparison.Ordinal));
  }
}
