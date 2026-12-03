using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>THE WALK IS ADVANCED INSIDE THE MODEL SEAM: a turn's model call is served by the entry
///     the walk is on, a drop verdict advances to the next entry, a transient fault retries the same
///     model, and a refused credential stops the turn rather than walking past it.
///     <para>THE CASES DRIVE BOTH LEVELS: the ones about what a turn does run a real
///     <see cref="Agent"/> over scripted providers, and the ones about the seam itself drive
///     <see cref="ModelWalkChatClient"/> directly, so neither level's behaviour is inferred from
///     the other's.</para></summary>
public class ModelWalkChatClientTests
{
  private const string A = "alpha/model";
  private const string B = "beta/model";

  /// <summary>One scripted provider call: the code it fails with, or the answer it gives.
  ///     </summary>
  private sealed record Reply(string? FailCode, string? Answer);

  /// <summary>A provider that answers from a script and records every model it was asked for, so
  ///     which entry served a call is observable.</summary>
  private sealed class ScriptedProvider(string modelId, params Reply[] replies) : IModelProvider
  {
    private int _next;

    public string ModelId { get; } = modelId;

    public List<string> Asked { get; } = [];

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request,
        CancellationToken ct = default)
        => throw new NotSupportedException("the turn's send must use SendStreamingAsync.");

    public Task<Result<ModelResponse>> SendStreamingAsync(ModelConfig config, ModelRequest request,
        Action<string>? onContentDelta = null, Action<string>? onReasoningDelta = null,
        CancellationToken ct = default)
    {
      Asked.Add(config.ModelId);
      Reply reply = replies[Math.Min(_next++, replies.Length - 1)];
      if (reply.FailCode is { } code)
      {
        return Task.FromResult(Result.Failure<ModelResponse>(
            new DomainError(code, $"{ModelId} could not serve.")));
      }

      onContentDelta?.Invoke(reply.Answer ?? string.Empty);
      return Task.FromResult(Result.Success(new ModelResponse(reply.Answer ?? string.Empty, [])));
    }
  }

  /// <summary>A resolver over one provider per vendor id, recording every resolution so the vendor
  ///     an attempt reached is observable.</summary>
  private sealed class ScriptedResolver(Dictionary<string, IModelProvider> providers)
      : IModelProviderResolver
  {
    public List<(string Vendor, string ModelId)> Resolved { get; } = [];

    public Result<IModelProvider> Resolve(string vendorId, ModelConfig config)
    {
      Resolved.Add((vendorId, config.ModelId));
      return providers.TryGetValue(vendorId, out IModelProvider? provider)
          ? Result.Success(provider)
          : Result.Failure<IModelProvider>(new DomainError("ProviderNotConfigured",
              $"no transport for '{vendorId}'."));
    }

    public Result<IModelCatalog> Catalog(string vendorId) =>
        Result.Failure<IModelCatalog>(new DomainError("ProviderNotConfigured",
            $"no catalog for '{vendorId}'."));
  }

  private static ModelConfig DefaultConfig => ModelConfig.Create(A, 100, 0.5f, 8192).Value!;

  private static ModelSelectionEntry Entry(string id, string? vendor = null) => new(id, vendor);

  /// <summary>An agent walking <paramref name="entries"/> over <paramref name="resolver"/>, with a
  ///     completed retry wait so no case spends clock time.</summary>
  private static Agent Build(IReadOnlyList<ModelSelectionEntry> entries, ScriptedResolver resolver,
      IModelProvider fallback)
      => new(fallback, new Conversation(), DefaultConfig, new ToolRegistry([]),
          new AgentOptions
          {
            TurnRetryDelay = (_, _) => Task.CompletedTask,
            ModelWalk = new ModelWalkSource(new SessionModelPreferences { Entries = entries },
                ModelVendors.OpenRouter, resolver),
          });

  /// <summary>A rejected head is dropped and the second entry serves the turn, and the dropped
  ///     model reaches the turn's observers with its own reason.</summary>
  [Fact]
  public async Task ARejectedHead_IsDropped_AndTheNextEntryServes()
  {
    ScriptedProvider head = new(A, new Reply("ModelRejected", null));
    ScriptedProvider backup = new(B, new Reply(null, "served by the backup"));
    ScriptedResolver resolver = new(new Dictionary<string, IModelProvider>
    {
      [ModelVendors.OpenRouter] = head,
      [ModelVendors.Cloudflare] = backup,
    });
    Agent agent = Build([Entry(A), Entry(B, ModelVendors.Cloudflare)], resolver, head);
    List<(string Model, string? Vendor, string Code, string Message)> drops = [];

    Result<string> result = await agent.SendMessage("hi",
        new TurnCallbacks(OnModelDropped: (model, vendor, code, message)
            => drops.Add((model, vendor, code, message))),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal("served by the backup", result.Value);
    Assert.Equal([A], head.Asked);
    Assert.Equal([B], backup.Asked);
    (string model, string? vendor, string code, string message) = Assert.Single(drops);
    Assert.Equal(A, model);
    Assert.Equal(ModelVendors.OpenRouter, vendor);
    Assert.Equal("ModelRejected", code);
    // The provider's own words travel with the drop, never a message the harness invented.
    Assert.Equal("alpha/model could not serve.", message);
  }

  /// <summary>A dropped entry is not a failed turn: the text it streamed is withdrawn and no
  ///     turn-failure line is written, because the turn goes on to be served by the next entry.
  ///     </summary>
  [Fact]
  public async Task ADroppedEntry_WithdrawsItsText_AndWritesNoTurnFailureLine()
  {
    // The head streams a prefix and then fails, so the withdrawal decision has something to withdraw.
    ScriptedProvider head = new(A, new Reply("RateLimited", "half an answer"));
    ScriptedProvider backup = new(B, new Reply(null, "the real answer"));
    ScriptedResolver resolver = new(new Dictionary<string, IModelProvider>
    {
      [ModelVendors.OpenRouter] = new FailingAfterText(head),
      [ModelVendors.Cloudflare] = backup,
    });
    Agent agent = Build([Entry(A), Entry(B, ModelVendors.Cloudflare)], resolver, head);
    int rewinds = 0;
    List<string> streamed = [];

    // An observer is what makes the dropped entry's text visible, and therefore withdrawable.
    Result<string> result = await agent.SendMessage("hi",
        new TurnCallbacks(OnContentDelta: streamed.Add, OnStreamRewind: () => rewinds++),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal("the real answer", result.Value);
    Assert.Equal(["half an answer", "the real answer"], streamed);
    Assert.Equal(1, rewinds);
    Assert.DoesNotContain(agent.Conversation.Messages,
        message => message.Content.Contains(Agent.TurnFailedPrefix, StringComparison.Ordinal));
  }

  /// <summary>A provider that streams text and then reports a verdict, so a withdrawal has
  ///     something to withdraw.</summary>
  private sealed class FailingAfterText(IModelProvider inner) : IModelProvider
  {
    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request,
        CancellationToken ct = default)
        => throw new NotSupportedException("the turn's send must use SendStreamingAsync.");

    public Task<Result<ModelResponse>> SendStreamingAsync(ModelConfig config, ModelRequest request,
        Action<string>? onContentDelta = null, Action<string>? onReasoningDelta = null,
        CancellationToken ct = default)
    {
      onContentDelta?.Invoke("half an answer");
      return inner.SendStreamingAsync(config, request, ct: ct);
    }
  }

  /// <summary>A transient fault is retried on the SAME model, so the walk never advances and the
  ///     turn succeeds on the retry.</summary>
  [Fact]
  public async Task ATransientFault_IsRetriedOnTheSameModel_AndTheWalkDoesNotAdvance()
  {
    ScriptedProvider head = new(A, new Reply("ProviderError", null), new Reply(null, "recovered"));
    ScriptedProvider backup = new(B, new Reply(null, "never served"));
    ScriptedResolver resolver = new(new Dictionary<string, IModelProvider>
    {
      [ModelVendors.OpenRouter] = head,
      [ModelVendors.Cloudflare] = backup,
    });
    Agent agent = Build([Entry(A), Entry(B, ModelVendors.Cloudflare)], resolver, head);
    List<string> drops = [];

    Result<string> result = await agent.SendMessage("hi",
        new TurnCallbacks(OnModelDropped: (model, _, _, _) => drops.Add(model)),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal("recovered", result.Value);
    // The same entry was asked twice; the second entry was never reached.
    Assert.Equal([A, A], head.Asked);
    Assert.Empty(backup.Asked);
    Assert.Empty(drops);
    // One entry was entered for the whole turn, so the walk advanced exactly once.
    _ = Assert.Single(resolver.Resolved);
  }

  /// <summary>A refused credential stops the turn with the provider's own text, and the next entry
  ///     is never attempted: a broken account is a configuration fault, not a verdict about a model.
  ///     </summary>
  [Fact]
  public async Task ARefusedCredential_StopsTheTurn_AndTheSecondEntryIsNeverAttempted()
  {
    ScriptedProvider head = new(A, new Reply("ProviderUnauthorized", null));
    ScriptedProvider backup = new(B, new Reply(null, "never served"));
    ScriptedResolver resolver = new(new Dictionary<string, IModelProvider>
    {
      [ModelVendors.OpenRouter] = head,
      [ModelVendors.Cloudflare] = backup,
    });
    Agent agent = Build([Entry(A), Entry(B, ModelVendors.Cloudflare)], resolver, head);
    List<string> drops = [];

    Result<string> result = await agent.SendMessage("hi",
        new TurnCallbacks(OnModelDropped: (model, _, _, _) => drops.Add(model)),
        ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal("ProviderUnauthorized", result.Error.Code);
    Assert.Equal("alpha/model could not serve.", result.Error.Message);
    Assert.Empty(backup.Asked);
    Assert.Empty(drops);
  }

  /// <summary>A walk whose every entry is dropped fails ONCE, naming each model, its vendor's
  ///     display name, and its reason, in the order the turn attempted them.</summary>
  [Fact]
  public async Task ASpentWalk_NamesEveryModelWithItsVendorAndReason()
  {
    ModelWalk walk = ModelWalk.Create([Entry(A), Entry(B, ModelVendors.Cloudflare)],
        ModelVendors.OpenRouter).Value!;
    ScriptedResolver resolver = new(new Dictionary<string, IModelProvider>
    {
      [ModelVendors.OpenRouter] = new ScriptedProvider(A, new Reply("RateLimited", null)),
      [ModelVendors.Cloudflare] = new ScriptedProvider(B, new Reply("ModelRejected", null)),
    });
    List<string> lines = [];
    using ModelWalkChatClient client = new(walk, DefaultConfig, resolver,
        (attempt, _) => Task.FromResult(Result.Failure<ModelResponse>(
            new DomainError(attempt.ModelId == A ? "RateLimited" : "ModelRejected",
                $"{attempt.ModelId} refused."))),
        (model, vendor, error) => lines.Add($"{model} ({vendor}) [{error.Code}]"));

    ModelProviderException failure =
        await Assert.ThrowsAsync<ModelProviderException>(() => client.SendAsync(
            TestContext.Current.CancellationToken));

    // The last attempt's own code is carried, so a reader that classifies by code still sees what
    // the final model said.
    Assert.Equal("ModelRejected", failure.Code);
    Assert.Contains("2 model(s) were attempted", failure.Message, StringComparison.Ordinal);
    Assert.Contains(A, failure.Message, StringComparison.Ordinal);
    Assert.Contains(B, failure.Message, StringComparison.Ordinal);
    // The vendor's DISPLAY name, not its id, and in attempt order.
    Assert.Contains("OpenRouter", failure.Message, StringComparison.Ordinal);
    Assert.Contains("Cloudflare", failure.Message, StringComparison.Ordinal);
    Assert.True(failure.Message.IndexOf(A, StringComparison.Ordinal)
        < failure.Message.IndexOf(B, StringComparison.Ordinal));
    // Each drop was reported as it happened, one entry per model, with the vendor it named.
    Assert.Equal([$"{A} ({ModelVendors.OpenRouter}) [RateLimited]",
        $"{B} ({ModelVendors.Cloudflare}) [ModelRejected]"], lines);
  }

  /// <summary>An empty model list is a named failure raised before any model call, never an empty
  ///     walk that silently attempts nothing.</summary>
  [Fact]
  public async Task AnEmptyModelList_FailsBeforeAnyModelCall()
  {
    ScriptedProvider provider = new(A, new Reply(null, "never served"));
    ScriptedResolver resolver = new(new Dictionary<string, IModelProvider>
    {
      [ModelVendors.OpenRouter] = provider,
    });
    Agent agent = new(provider, new Conversation(), DefaultConfig, new ToolRegistry([]),
        new AgentOptions
        {
          TurnRetryDelay = (_, _) => Task.CompletedTask,
          ModelWalk = new ModelWalkSource(new SessionModelPreferences(), ModelVendors.OpenRouter,
              resolver),
        });

    Result<string> result = await agent.SendMessage("hi", ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal(ModelWalk.NoModelsCode, result.Error.Code);
    Assert.Empty(provider.Asked);
    Assert.Empty(resolver.Resolved);
  }

  /// <summary>A turn with no walk configured sends its own single provider and resolves nothing,
  ///     which is the shape every caller that names one model keeps.</summary>
  [Fact]
  public async Task AnUnwiredTurn_SendsItsOwnProvider_AndResolvesNothing()
  {
    ScriptedProvider provider = new(A, new Reply(null, "single model"));
    Agent agent = new(provider, new Conversation(), DefaultConfig, new ToolRegistry([]),
        new AgentOptions { TurnRetryDelay = (_, _) => Task.CompletedTask });

    Result<string> result = await agent.SendMessage("hi", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal("single model", result.Value);
    Assert.Equal([A], provider.Asked);
  }

  /// <summary>A turn's LATER ROUND is served by the entry that served its earlier one: a client
  ///     handed the current entry does not advance the walk, and it hands the entry back after every
  ///     change so the next round can be given it.</summary>
  [Fact]
  public async Task ASecondRound_IsServedByTheEntryTheFirstRoundEntered()
  {
    ModelWalk walk = ModelWalk.Create([Entry(A), Entry(B, ModelVendors.Cloudflare)],
        ModelVendors.OpenRouter).Value!;
    ScriptedProvider head = new(A, new Reply(null, "served"));
    ScriptedResolver resolver = new(new Dictionary<string, IModelProvider>
    {
      [ModelVendors.OpenRouter] = head,
      [ModelVendors.Cloudflare] = new ScriptedProvider(B, new Reply(null, "never served")),
    });
    List<ModelWalkAttempt?> entered = [];
    using ModelWalkChatClient first = new(walk, DefaultConfig, resolver,
        (attempt, ct) => attempt.Provider.SendStreamingAsync(
            ModelWalk.ConfigFor(DefaultConfig, attempt.ModelId),
            new ModelRequest([new Message(Role.User, "hi", DateTimeOffset.UtcNow)]), ct: ct),
        current: null, entered: entered.Add);

    _ = await first.SendAsync(TestContext.Current.CancellationToken);
    // The same walk, handed the entry the first round entered, serves the second round with it.
    using ModelWalkChatClient second = new(walk, DefaultConfig, resolver,
        (attempt, ct) => attempt.Provider.SendStreamingAsync(
            ModelWalk.ConfigFor(DefaultConfig, attempt.ModelId),
            new ModelRequest([new Message(Role.User, "again", DateTimeOffset.UtcNow)]), ct: ct),
        current: first.Current, entered: entered.Add);
    _ = await second.SendAsync(TestContext.Current.CancellationToken);

    Assert.Equal(A, first.Current?.ModelId);
    Assert.Equal(A, second.Current?.ModelId);
    // One entry was resolved for the whole turn, and the second entry was never reached.
    _ = Assert.Single(resolver.Resolved);
    Assert.Equal([A, A], head.Asked);
    // The walk advanced exactly once for the whole turn: the second round entered nothing.
    Assert.Equal([A], entered.Select(attempt => attempt?.ModelId));
  }

  /// <summary>The seam hands its send the entry it entered, so the provider and the model the
  ///     request names are that entry's and no other's.</summary>
  [Fact]
  public async Task TheSeam_SendsThroughTheEntryItEntered()
  {
    ModelWalk walk = ModelWalk.Create([Entry(A), Entry(B, ModelVendors.Cloudflare)],
        ModelVendors.OpenRouter).Value!;
    ScriptedProvider head = new(A, new Reply("RateLimited", null));
    ScriptedProvider backup = new(B, new Reply(null, "served"));
    ScriptedResolver resolver = new(new Dictionary<string, IModelProvider>
    {
      [ModelVendors.OpenRouter] = head,
      [ModelVendors.Cloudflare] = backup,
    });
    List<ModelWalkAttempt> attempts = [];
    using ModelWalkChatClient client = new(walk, DefaultConfig, resolver, (attempt, ct) =>
    {
      attempts.Add(attempt);
      return attempt.Provider.SendStreamingAsync(
          ModelWalk.ConfigFor(DefaultConfig, attempt.ModelId),
          new ModelRequest([new Message(Role.User, "hi", DateTimeOffset.UtcNow)]), ct: ct);
    });

    ModelResponse response = await client.SendAsync(TestContext.Current.CancellationToken);

    Assert.Equal("served", response.Content);
    Assert.Equal([A, B], attempts.Select(attempt => attempt.ModelId));
    Assert.Equal([ModelVendors.OpenRouter, ModelVendors.Cloudflare],
        attempts.Select(attempt => attempt.Vendor));
    Assert.Equal([A, B], resolver.Resolved.Select(resolved => resolved.ModelId));
  }
}
