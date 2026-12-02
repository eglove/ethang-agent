using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using Microsoft.Extensions.AI;

namespace eThangAgent.OpenRouter.ACL.Tests;

/// <summary>The model seam an agent runtime calls: the configuration travels with the call, so a
///     model change between turns takes effect on the next call, and every delta the provider
///     produces reaches the consumer as it arrives. Every test drives a fake factory, so nothing
///     here knows that HTTP exists.</summary>
public class ModelProviderChatClientTests
{
  private static ModelConfig Config(string modelId) =>
      ModelConfig.Create(modelId, maxTokens: 1024, temperature: 0.2f, contextWindow: 8192).Value!;

  private static ChatMessage User(string text) => new(ChatRole.User, text);

  private static ChatOptions Carrying(ModelConfig config) => new()
  {
    AdditionalProperties = new AdditionalPropertiesDictionary { [ModelProviderChatClient.ModelConfigKey] = config },
  };

  /// <summary>The configuration a call carries is the one the factory and the provider see, so a
  ///     model picked between turns is the model the next call asks for.</summary>
  [Fact]
  public async Task GetResponseAsync_CarriedConfig_ReachesTheFactoryAndTheProvider()
  {
    FakeModelProvider provider = new();
    FakeModelProviderFactory factory = new(provider);
    using ModelProviderChatClient client = new(factory);
    ModelConfig config = Config("alpha/model");

    _ = await client.GetResponseAsync([User("hello")], Carrying(config),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    ModelConfig created = Assert.Single(factory.Created);
    Assert.Same(config, created);
    Assert.Equal("alpha/model", provider.LastConfig!.ModelId);
  }

  /// <summary>The same client serves a second call with a different model without being rebuilt.</summary>
  [Fact]
  public async Task GetResponseAsync_SecondCallWithAnotherConfig_UsesThatConfig()
  {
    FakeModelProvider provider = new();
    FakeModelProviderFactory factory = new(provider);
    using ModelProviderChatClient client = new(factory);

    _ = await client.GetResponseAsync([User("one")], Carrying(Config("alpha/model")),
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    _ = await client.GetResponseAsync([User("two")], Carrying(Config("beta/model")),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Equal(["alpha/model", "beta/model"], factory.Created.Select(created => created.ModelId));
  }

  /// <summary>A call carrying no configuration and a client built without a default is a caller
  ///     defect: it fails naming the key rather than quietly serving some other model.</summary>
  [Fact]
  public async Task GetResponseAsync_NoConfigAndNoDefault_FailsNamingTheKey()
  {
    FakeModelProviderFactory factory = new(new FakeModelProvider());
    using ModelProviderChatClient client = new(factory);

    ModelProviderException thrown = await Assert.ThrowsAsync<ModelProviderException>(() => client
        .GetResponseAsync([User("hello")], cancellationToken: TestContext.Current.CancellationToken))
        .ConfigureAwait(true);

    Assert.Equal("InvalidParameterValue", thrown.Code);
    Assert.Contains(ModelProviderChatClient.ModelConfigKey, thrown.Message, StringComparison.Ordinal);
    Assert.Empty(factory.Created);
  }

  /// <summary>The streaming member fails the same way, from the enumerator, because that is where
  ///     a consumer of an async sequence is already watching.</summary>
  [Fact]
  public async Task GetStreamingResponseAsync_NoConfigAndNoDefault_ThrowsFromTheEnumerator()
  {
    FakeModelProviderFactory factory = new(new FakeModelProvider());
    using ModelProviderChatClient client = new(factory);

    ModelProviderException thrown = await Assert.ThrowsAsync<ModelProviderException>(async () =>
    {
      IAsyncEnumerator<ChatResponseUpdate> updates = client
          .GetStreamingResponseAsync([User("hello")], cancellationToken: TestContext.Current.CancellationToken)
          .GetAsyncEnumerator(TestContext.Current.CancellationToken);
      try
      {
        _ = await updates.MoveNextAsync().ConfigureAwait(true);
      }
      finally
      {
        await updates.DisposeAsync().ConfigureAwait(true);
      }
    }).ConfigureAwait(true);

    Assert.Equal("InvalidParameterValue", thrown.Code);
    Assert.Contains(ModelProviderChatClient.ModelConfigKey, thrown.Message, StringComparison.Ordinal);
  }

  /// <summary>A key holding something that is not a configuration is a caller defect too, and it
  ///     never falls back to the default.</summary>
  [Fact]
  public async Task GetResponseAsync_MalformedConfig_FailsRatherThanFallingBack()
  {
    FakeModelProviderFactory factory = new(new FakeModelProvider());
    using ModelProviderChatClient client = new(factory, Config("default/model"));
    ChatOptions options = new()
    {
      AdditionalProperties = new AdditionalPropertiesDictionary
      {
        [ModelProviderChatClient.ModelConfigKey] = "alpha/model",
      },
    };

    ModelProviderException thrown = await Assert.ThrowsAsync<ModelProviderException>(() => client
        .GetResponseAsync([User("hello")], options, TestContext.Current.CancellationToken))
        .ConfigureAwait(true);

    Assert.Equal("InvalidParameterValue", thrown.Code);
    Assert.Contains(ModelProviderChatClient.ModelConfigKey, thrown.Message, StringComparison.Ordinal);
    Assert.Empty(factory.Created);
  }

  /// <summary>A call carrying no configuration runs on the client's default, which is what a
  ///     session with one fixed model needs.</summary>
  [Fact]
  public async Task GetResponseAsync_NoConfig_UsesTheDefaultConfig()
  {
    FakeModelProvider provider = new();
    FakeModelProviderFactory factory = new(provider);
    ModelConfig fallback = Config("default/model");
    using ModelProviderChatClient client = new(factory, fallback);

    _ = await client.GetResponseAsync([User("hello")], cancellationToken: TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Same(fallback, Assert.Single(factory.Created));
    Assert.Equal("default/model", provider.LastConfig!.ModelId);
  }

  /// <summary>A per-turn override is never silently ignored: when both are present the call's own
  ///     configuration serves it.</summary>
  [Fact]
  public async Task GetResponseAsync_BothDefaultAndCarried_UsesTheCarriedOne()
  {
    FakeModelProvider provider = new();
    FakeModelProviderFactory factory = new(provider);
    using ModelProviderChatClient client = new(factory, Config("default/model"));

    _ = await client.GetResponseAsync([User("hello")], Carrying(Config("alpha/model")),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Equal("alpha/model", Assert.Single(factory.Created).ModelId);
    Assert.Equal("alpha/model", provider.LastConfig!.ModelId);
  }

  /// <summary>Every content delta reaches the consumer as its own update, in order, and the final
  ///     update carries the usage and the finish reason the deltas cannot.</summary>
  [Fact]
  public async Task GetStreamingResponseAsync_YieldsOneUpdatePerDeltaThenTheFinalFacts()
  {
    FakeModelProvider provider = new()
    {
      Content = "ab",
      ContentDeltas = ["a", "b"],
      Usage = new TokenUsage(9, 4),
    };
    using ModelProviderChatClient client = new(new FakeModelProviderFactory(provider));

    List<ChatResponseUpdate> updates = await CollectAsync(client, Carrying(Config("alpha/model"))).ConfigureAwait(true);

    Assert.Equal(3, updates.Count);
    Assert.Equal("a", updates[0].Text);
    Assert.Equal("b", updates[1].Text);
    Assert.Equal(string.Empty, updates[2].Text);
    Assert.Equal(ChatFinishReason.Stop, updates[2].FinishReason);
    UsageContent usage = Assert.Single(updates[2].Contents.OfType<UsageContent>());
    Assert.Equal(9, usage.Details.InputTokenCount);
    Assert.Equal(4, usage.Details.OutputTokenCount);
  }

  /// <summary>Reasoning deltas travel the same way and are never folded into the answer text.</summary>
  [Fact]
  public async Task GetStreamingResponseAsync_YieldsOneUpdatePerReasoningDelta()
  {
    FakeModelProvider provider = new()
    {
      Content = "answer",
      ReasoningDeltas = ["think", "ing"],
    };
    using ModelProviderChatClient client = new(new FakeModelProviderFactory(provider));

    List<ChatResponseUpdate> updates = await CollectAsync(client, Carrying(Config("alpha/model"))).ConfigureAwait(true);

    Assert.Equal(3, updates.Count);
    Assert.Equal("think", Assert.IsType<TextReasoningContent>(Assert.Single(updates[0].Contents)).Text);
    Assert.Equal("ing", Assert.IsType<TextReasoningContent>(Assert.Single(updates[1].Contents)).Text);
    Assert.Equal("answer", updates[2].Text);
  }

  /// <summary>Deltas that cover only part of the answer still deliver the rest, so a consumer
  ///     never sees less text than the model produced.</summary>
  [Fact]
  public async Task GetStreamingResponseAsync_PartialDeltas_DeliverTheRemainderInTheFinalUpdate()
  {
    FakeModelProvider provider = new() { Content = "abc", ContentDeltas = ["a"] };
    using ModelProviderChatClient client = new(new FakeModelProviderFactory(provider));

    List<ChatResponseUpdate> updates = await CollectAsync(client, Carrying(Config("alpha/model"))).ConfigureAwait(true);

    Assert.Equal(2, updates.Count);
    Assert.Equal("a", updates[0].Text);
    Assert.Equal("bc", updates[1].Text);
  }

  /// <summary>A provider that streams nothing delivers its whole answer in the final update, so a
  ///     consumer that only speaks streaming still sees the text.</summary>
  [Fact]
  public async Task GetStreamingResponseAsync_NoDeltas_DeliversTheWholeAnswerInTheFinalUpdate()
  {
    FakeModelProvider provider = new() { Content = "hi" };
    using ModelProviderChatClient client = new(new FakeModelProviderFactory(provider));

    List<ChatResponseUpdate> updates = await CollectAsync(client, Carrying(Config("alpha/model"))).ConfigureAwait(true);

    ChatResponseUpdate only = Assert.Single(updates);
    Assert.Equal("hi", only.Text);
  }

  /// <summary>A provider failure surfaces from the enumerator as the exception type the harness
  ///     classifies on, and nothing is emitted before it.</summary>
  [Fact]
  public async Task GetStreamingResponseAsync_ProviderFailsOnTheFirstDelta_ThrowsBeforeYieldingAnything()
  {
    FakeModelProvider provider = new() { Failure = new DomainError("ProviderUnauthorized", "bad key") };
    using ModelProviderChatClient client = new(new FakeModelProviderFactory(provider));
    List<ChatResponseUpdate> seen = [];

    ModelProviderException thrown = await Assert.ThrowsAsync<ModelProviderException>(async () =>
    {
      await foreach (ChatResponseUpdate update in client
          .GetStreamingResponseAsync([User("hello")], Carrying(Config("alpha/model")),
              TestContext.Current.CancellationToken)
          .ConfigureAwait(true))
      {
        seen.Add(update);
      }
    }).ConfigureAwait(true);

    Assert.Equal("ProviderUnauthorized", thrown.Code);
    Assert.Contains("bad key", thrown.Message, StringComparison.Ordinal);
    Assert.Empty(seen);
  }

  /// <summary>A consumer that stops early leaves nothing running behind it.</summary>
  [Fact]
  public async Task GetStreamingResponseAsync_StoppedEarly_DoesNotStrandTheCall()
  {
    FakeModelProvider provider = new() { Content = "ab", ContentDeltas = ["a", "b"] };
    using ModelProviderChatClient client = new(new FakeModelProviderFactory(provider));

    IAsyncEnumerator<ChatResponseUpdate> updates = client.GetStreamingResponseAsync(
        [User("hello")], Carrying(Config("alpha/model")), TestContext.Current.CancellationToken)
        .GetAsyncEnumerator(TestContext.Current.CancellationToken);
    try
    {
      Assert.True(await updates.MoveNextAsync().ConfigureAwait(true));
      Assert.Equal("a", updates.Current.Text);
      Assert.Equal(1, provider.StreamingCalls);
    }
    finally
    {
      await updates.DisposeAsync().ConfigureAwait(true);
    }
  }

  /// <summary>The factory is reachable through the client, so a caller that needs the provider
  ///     walk can find it without holding a second reference.</summary>
  [Fact]
  public void GetService_ReturnsTheClientAndTheFactoryAndNothingElse()
  {
    FakeModelProviderFactory factory = new(new FakeModelProvider());
    using ModelProviderChatClient client = new(factory);

    Assert.Same(client, client.GetService(typeof(IChatClient)));
    Assert.Same(factory, client.GetService(typeof(IModelProviderFactory)));
    Assert.Null(client.GetService(typeof(IModelProvider)));
    Assert.Null(client.GetService(typeof(string)));
    Assert.Null(client.GetService(typeof(IChatClient), "key"));
  }

  private static async Task<List<ChatResponseUpdate>> CollectAsync(ModelProviderChatClient client, ChatOptions options)
  {
    List<ChatResponseUpdate> updates = [];
    await foreach (ChatResponseUpdate update in client
        .GetStreamingResponseAsync([User("hello")], options, TestContext.Current.CancellationToken)
        .ConfigureAwait(true))
    {
      updates.Add(update);
    }

    return updates;
  }

  /// <summary>Records the configuration it was asked for and hands back the one scripted provider.</summary>
  private sealed class FakeModelProviderFactory(FakeModelProvider provider) : IModelProviderFactory
  {
    public List<ModelConfig> Created { get; } = [];

    public IModelProvider Create(ModelConfig config)
    {
      Created.Add(config);
      return provider;
    }
  }

  /// <summary>Streams the scripted deltas through the callbacks it is handed and answers with the
  ///     scripted response or failure, recording the configuration it was called with.</summary>
  private sealed class FakeModelProvider : IModelProvider
  {
    public string? Content { get; init; } = "hi";

    public IReadOnlyList<string> ContentDeltas { get; init; } = [];

    public IReadOnlyList<string> ReasoningDeltas { get; init; } = [];

    public DomainError? Failure { get; init; }

    public TokenUsage? Usage { get; init; }

    public FinishReason Finish { get; init; } = FinishReason.Stop;

    public ModelConfig? LastConfig { get; private set; }

    public int StreamingCalls { get; private set; }

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request,
        CancellationToken ct = default)
        => SendStreamingAsync(config, request, ct: ct);

    public Task<Result<ModelResponse>> SendStreamingAsync(ModelConfig config, ModelRequest request,
        Action<string>? onContentDelta = null,
        Action<string>? onReasoningDelta = null,
        CancellationToken ct = default)
    {
      StreamingCalls++;
      LastConfig = config;
      if (Failure is { } error)
      {
        return Task.FromResult(Result.Failure<ModelResponse>(error));
      }

      foreach (string delta in ContentDeltas)
      {
        onContentDelta?.Invoke(delta);
      }

      foreach (string delta in ReasoningDeltas)
      {
        onReasoningDelta?.Invoke(delta);
      }

      return Task.FromResult(Result.Success(new ModelResponse(Content, [], Finish, Usage)));
    }
  }
}
