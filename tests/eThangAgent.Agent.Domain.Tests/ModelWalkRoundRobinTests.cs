using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>Round Robin walks the session's ordered list across turns: each turn starts where
///     the previous turn finished, wraps from the last model back to the first, and stops only
///     when every model in the rotation has failed. Priority always starts at the first entry and
///     leaves the rotation position untouched.</summary>
public class ModelWalkRoundRobinTests
{
  private const string A = "alpha/model";
  private const string B = "beta/model";
  private const string C = "gamma/model";

  private sealed record Reply(string? FailCode, string? Answer);

  private sealed class ScriptedProvider(params Reply[] replies) : IModelProvider
  {
    private int _next;

    public List<string> Asked { get; } = [];

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request,
        CancellationToken ct = default)
        => throw new NotSupportedException("the agent loop must use SendStreamingAsync.");

    public Task<Result<ModelResponse>> SendStreamingAsync(ModelConfig config, ModelRequest request,
        Action<string>? onContentDelta = null, Action<string>? onReasoningDelta = null,
        CancellationToken ct = default)
    {
      Asked.Add(config.ModelId);
      Reply reply = replies[Math.Min(_next++, replies.Length - 1)];
      if (reply.FailCode is { } code)
      {
        return Task.FromResult(Result.Failure<ModelResponse>(
            new DomainError(code, $"{config.ModelId} could not serve.")));
      }

      onContentDelta?.Invoke(reply.Answer ?? string.Empty);
      return Task.FromResult(Result.Success(new ModelResponse(reply.Answer ?? string.Empty, [])));
    }
  }

  private sealed class ScriptedResolver(Dictionary<string, IModelProvider> providers)
      : IModelProviderResolver
  {
    public Result<IModelProvider> Resolve(string vendorId, ModelConfig config)
        => providers.TryGetValue(vendorId, out IModelProvider? provider)
            ? Result.Success(provider)
            : Result.Failure<IModelProvider>(new DomainError("ProviderNotConfigured",
                $"no transport for '{vendorId}'."));

    public Result<IModelCatalog> Catalog(string vendorId) =>
        Result.Failure<IModelCatalog>(new DomainError("ProviderNotConfigured",
            $"no catalog for '{vendorId}'."));
  }

  private static ModelConfig DefaultConfig => ModelConfig.Create(A, 100, 0.5f, 8192).Value!;

  private static Agent AgentOver(SessionModelPreferences preferences, IModelProvider fallback,
      ScriptedResolver resolver)
      => new(fallback, new Conversation(), DefaultConfig, new ToolRegistry([]),
          new AgentOptions
          {
            TurnRetryDelay = (_, _) => Task.CompletedTask,
            ModelWalk = new ModelWalkSource(preferences, ModelVendors.OpenRouter, resolver),
          });

  private static SessionModelPreferences RoundRobinList(int startIndex = 0) => new()
  {
    Entries =
    [
      new ModelSelectionEntry(A, ModelVendors.OpenRouter),
      new ModelSelectionEntry(B, ModelVendors.Cloudflare),
      new ModelSelectionEntry(C, ModelVendors.Local),
    ],
    ModelListMode = ModelListMode.RoundRobin,
    RoundRobinNextIndex = startIndex,
  };

  private static ScriptedResolver Resolver(ScriptedProvider openRouter, ScriptedProvider cloudflare,
      ScriptedProvider local)
      => new(new Dictionary<string, IModelProvider>
      {
        [ModelVendors.OpenRouter] = openRouter,
        [ModelVendors.Cloudflare] = cloudflare,
        [ModelVendors.Local] = local,
      });

  [Fact]
  public async Task EachTurnStartsOnTheNextModel_AndWrapsAfterTheLast()
  {
    ScriptedProvider a = new(new Reply(null, "by A"));
    ScriptedProvider b = new(new Reply(null, "by B"));
    ScriptedProvider c = new(new Reply(null, "by C"));
    SessionModelPreferences preferences = RoundRobinList();
    Agent agent = AgentOver(preferences, a, Resolver(a, b, c));

    Result<string> first = await agent.SendMessage("one", ct: TestContext.Current.CancellationToken);
    int afterFirst = preferences.RoundRobinNextIndex;
    Result<string> second = await agent.SendMessage("two", ct: TestContext.Current.CancellationToken);
    Result<string> third = await agent.SendMessage("three", ct: TestContext.Current.CancellationToken);
    Result<string> fourth = await agent.SendMessage("four", ct: TestContext.Current.CancellationToken);

    Assert.True(first.IsSuccess);
    Assert.Equal("by A", first.Value);
    Assert.Equal(1, afterFirst);
    Assert.Equal("by B", second.Value);
    Assert.Equal("by C", third.Value);
    Assert.Equal("by A", fourth.Value);
    Assert.Equal([A, A], a.Asked);
    Assert.Equal([B], b.Asked);
    Assert.Equal([C], c.Asked);
    Assert.Equal(1, preferences.RoundRobinNextIndex);
  }

  [Fact]
  public async Task WhenTheLastModelFails_TheWalkRestartsAtTheTop()
  {
    ScriptedProvider a = new(new Reply(null, "served by A"));
    ScriptedProvider b = new(new Reply(null, "never served"));
    ScriptedProvider c = new(new Reply("RateLimited", null));
    SessionModelPreferences preferences = RoundRobinList(startIndex: 2);
    Agent agent = AgentOver(preferences, a, Resolver(a, b, c));
    List<string> drops = [];

    Result<string> result = await agent.SendMessage("hi",
        new TurnCallbacks(OnModelDropped: (model, _, _, _) => drops.Add(model)),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal("served by A", result.Value);
    Assert.Equal([C], c.Asked);
    Assert.Empty(b.Asked);
    Assert.Equal([A], a.Asked);
    Assert.Equal([C], drops);
    Assert.Equal(1, preferences.RoundRobinNextIndex); // the next turn starts on B
  }

  [Fact]
  public async Task TheTurnStopsOnlyWhenEveryModelInTheRotationHasFailed()
  {
    ScriptedProvider a = new(new Reply("RateLimited", null));
    ScriptedProvider b = new(new Reply("RateLimited", null));
    ScriptedProvider c = new(new Reply("RateLimited", null));
    SessionModelPreferences preferences = RoundRobinList(startIndex: 1);
    Agent agent = AgentOver(preferences, a, Resolver(a, b, c));

    Result<string> result = await agent.SendMessage("hi", ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal("RateLimited", result.Error.Code);
    Assert.Contains("3 model(s) were attempted", result.Error.Message, StringComparison.Ordinal);
    Assert.Equal([B], b.Asked); // the rotation order was B, C, A
    Assert.Equal([C], c.Asked);
    Assert.Equal([A], a.Asked);
    Assert.Equal(1, preferences.RoundRobinNextIndex); // back where the rotation started
  }

  [Fact]
  public async Task AfterAFallbackServes_TheNextTurnStartsAfterTheModelThatServed()
  {
    ScriptedProvider a = new(new Reply("RateLimited", null));
    ScriptedProvider b = new(new Reply(null, "served by B"));
    ScriptedProvider c = new(new Reply(null, "never served"));
    SessionModelPreferences preferences = RoundRobinList();
    Agent agent = AgentOver(preferences, a, Resolver(a, b, c));

    Result<string> result = await agent.SendMessage("hi", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal("served by B", result.Value);
    Assert.Equal(2, preferences.RoundRobinNextIndex);
  }

  [Fact]
  public async Task Priority_AlwaysStartsAtTheFirstModel_AndLeavesTheRotationUntouched()
  {
    ScriptedProvider a = new(new Reply(null, "by A"));
    ScriptedProvider b = new(new Reply(null, "never served"));
    ScriptedProvider c = new(new Reply(null, "never served"));
    SessionModelPreferences preferences = new()
    {
      Entries =
      [
        new ModelSelectionEntry(A, ModelVendors.OpenRouter),
        new ModelSelectionEntry(B, ModelVendors.Cloudflare),
        new ModelSelectionEntry(C, ModelVendors.Local),
      ],
      ModelListMode = ModelListMode.Priority,
      RoundRobinNextIndex = 2,
    };
    Agent agent = AgentOver(preferences, a, Resolver(a, b, c));

    Result<string> first = await agent.SendMessage("one", ct: TestContext.Current.CancellationToken);
    Result<string> second = await agent.SendMessage("two", ct: TestContext.Current.CancellationToken);

    Assert.True(first.IsSuccess);
    Assert.True(second.IsSuccess);
    Assert.Equal([A, A], a.Asked);
    Assert.Empty(b.Asked);
    Assert.Equal(2, preferences.RoundRobinNextIndex); // Priority never moves the rotation
  }
}
