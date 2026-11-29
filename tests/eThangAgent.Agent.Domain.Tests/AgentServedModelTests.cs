using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain.Tests;

// Pins for RECORDING BOTH MODEL IDS (issue #290): the requested model is what the session
// asked for, the served model is what the provider reported as having answered. For a
// fixed model they are the same string and nothing changes; for a router they diverge and
// only the served id can say what ran and what its prices are. The three cases the issue
// names are pinned here: router (ids differ, cost uses the served table), unreported (null,
// never coerced onto the request), and fixed (identical, cost unchanged).
public class AgentServedModelTests
{
  private const string RequestedModel = "openrouter/free";
  private const string ServedModel = "cohere/north-mini-code:free";

  private static ModelConfig Config =>
      ModelConfig.Create(RequestedModel, 100, 0.5f, 8192).Value!;

  /// <summary>Prices keyed by model id, so a row priced from the wrong table is visible
  ///     as the wrong numbers rather than as an opaque count.</summary>
  private sealed class ModelKeyedPriceSource : IUsagePriceSource
  {
    public List<string> Asked { get; } = [];

    public Task<UsagePrices> PricesForAsync(string modelId, int promptTokens = 0,
        string? vendorId = null, CancellationToken ct = default)
    {
      Asked.Add(modelId);
      return Task.FromResult(modelId == ServedModel
          ? new UsagePrices(0.0000002m, 0.0000001m, 0.0000008m)
          : new UsagePrices(0.000003m, 0.0000003m, 0.000015m));
    }
  }

  private sealed class ScriptedProvider(params Result<ModelResponse>[] responses) : IModelProvider
  {
    private readonly Queue<Result<ModelResponse>> _responses = new(responses);

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request,
        CancellationToken ct = default)
        => Task.FromResult(_responses.Count > 0
            ? _responses.Dequeue()
            : Result.Success(new ModelResponse("done", [])));
  }

  private sealed class RecordingEventLog : IAgentEventLog
  {
    public List<AgentDomainEvent> Events { get; } = [];

    public Task<Result<string>> AppendEventAsync(AgentDomainEvent domainEvent,
        CancellationToken ct = default)
    {
      Events.Add(domainEvent);
      return Task.FromResult(Result.Success(domainEvent.AgentId.ToString()));
    }
  }

  [Fact]
  public async Task SendMessage_RouterServesADifferentModel_RecordsBothIdsAndPricesTheServedOne()
  {
    // THE ROUTER CASE. The session asked for openrouter/free; the provider reported
    // cohere/north-mini-code:free as having answered. Both facts are recorded and the
    // stamped prices are the SERVED model's - pricing from the requested id would bill a
    // model that did not run.
    ScriptedProvider provider = new(Result.Success(new ModelResponse("done", [])
    {
      Usage = new TokenUsage(100, 20),
      ServedModelId = ServedModel,
    }));
    RecordingEventLog log = new();
    ModelKeyedPriceSource prices = new();
    Agent agent = new(provider, new Conversation(), Config, new ToolRegistry([]),
        new AgentOptions { EventLog = log, UsagePrices = prices, WorkspaceId = "ws-1" });

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(result.IsSuccess);
    AgentUsageRecorded row = Assert.Single(log.Events.OfType<AgentUsageRecorded>());
    Assert.Equal(RequestedModel, row.RequestedModelId);
    Assert.Equal(ServedModel, row.ServedModelId);
    Assert.NotEqual(row.RequestedModelId, row.ServedModelId);
    // The pricing basis follows the served id, so the row's ModelId and its prices agree.
    Assert.Equal(ServedModel, row.ModelId);
    Assert.Equal(0.0000002m, row.PromptPricePerToken);
    Assert.Equal(0.0000001m, row.PromptCacheReadPricePerToken);
    Assert.Equal(0.0000008m, row.CompletionPricePerToken);
    Assert.False(row.PricedOnRequestedModel);
    Assert.Equal([ServedModel], prices.Asked);
  }

  [Fact]
  public async Task SendMessage_ProviderReportsNoModel_LeavesServedNullAndRecordsTheFallback()
  {
    // THE UNREPORTED CASE. No model in the response means the provider did not say - so
    // ServedModelId stays null and is NEVER silently set equal to the requested id. The
    // row still prices on the requested model (there is nothing else to price on) and
    // SAYS SO, so the fallback is visible rather than assumed.
    ScriptedProvider provider = new(Result.Success(new ModelResponse("done", [])
    {
      Usage = new TokenUsage(100, 20),
    }));
    RecordingEventLog log = new();
    ModelKeyedPriceSource prices = new();
    Agent agent = new(provider, new Conversation(), Config, new ToolRegistry([]),
        new AgentOptions { EventLog = log, UsagePrices = prices, WorkspaceId = "ws-1" });

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(result.IsSuccess);
    AgentUsageRecorded row = Assert.Single(log.Events.OfType<AgentUsageRecorded>());
    Assert.Equal(RequestedModel, row.RequestedModelId);
    Assert.Null(row.ServedModelId);
    Assert.Equal(RequestedModel, row.ModelId);
    Assert.True(row.PricedOnRequestedModel);
    Assert.Equal([RequestedModel], prices.Asked);
  }

  [Fact]
  public async Task SendMessage_FixedModel_ServedEqualsRequestedAndCostIsUnchanged()
  {
    // THE FIXED-MODEL CASE. Requested and served are the same string, so the row reads
    // exactly as it did before this change: same ModelId, same prices, same cost.
    ScriptedProvider provider = new(Result.Success(new ModelResponse("done", [])
    {
      Usage = new TokenUsage(100, 20),
      ServedModelId = RequestedModel,
    }));
    RecordingEventLog log = new();
    ModelKeyedPriceSource prices = new();
    Agent agent = new(provider, new Conversation(), Config, new ToolRegistry([]),
        new AgentOptions { EventLog = log, UsagePrices = prices, WorkspaceId = "ws-1" });

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(result.IsSuccess);
    AgentUsageRecorded row = Assert.Single(log.Events.OfType<AgentUsageRecorded>());
    Assert.Equal(RequestedModel, row.RequestedModelId);
    Assert.Equal(RequestedModel, row.ServedModelId);
    Assert.Equal(RequestedModel, row.ModelId);
    Assert.False(row.PricedOnRequestedModel);
    Assert.Equal(0.000003m, row.PromptPricePerToken);
    Assert.Equal(0.0000003m, row.PromptCacheReadPricePerToken);
    Assert.Equal(0.000015m, row.CompletionPricePerToken);
    Assert.Equal([RequestedModel], prices.Asked);
  }

  [Fact]
  public async Task SendMessage_LegacyUnwiredPath_StillRecordsBothIds()
  {
    // The unwired path stays byte-identical in its PRICE members (all null) but the two
    // model ids are facts about the call, not about the wiring, so they are recorded
    // there too - otherwise an unwired session could never say what served it.
    ScriptedProvider provider = new(Result.Success(new ModelResponse("done", [])
    {
      Usage = new TokenUsage(100, 20),
      ServedModelId = ServedModel,
    }));
    RecordingEventLog log = new();
    Agent agent = new(provider, new Conversation(), Config, new ToolRegistry([]),
        new AgentOptions { EventLog = log });

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(result.IsSuccess);
    AgentUsageRecorded row = Assert.Single(log.Events.OfType<AgentUsageRecorded>());
    Assert.Equal(RequestedModel, row.RequestedModelId);
    Assert.Equal(ServedModel, row.ServedModelId);
    // The pricing basis is stamped even unwired, so the per-model rollup buckets this row
    // under the model that served it rather than under the null bucket.
    Assert.Equal(ServedModel, row.ModelId);
    Assert.Null(row.PromptPricePerToken);
    Assert.Null(row.WorkspaceId);
  }
}
