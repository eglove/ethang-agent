using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.AI;

namespace eThangAgent.Model.Domain.Tests;

/// <summary>The adapter that makes the harness's <see cref="IModelProvider"/> the model seam a
///     Microsoft.Extensions.AI consumer sees. Every test drives a fake provider, so nothing here
///     knows that HTTP exists.</summary>
public class ChatClientAdapterTests
{
  private static ModelConfig Config() =>
      ModelConfig.Create("vendor/model", maxTokens: 1024, temperature: 0.2f, contextWindow: 8192).Value!;

  private static ChatMessage User(string text) => new(ChatRole.User, text);

  /// <summary>The one response path: a non-streaming call is the streaming call with no
  ///     delta observers attached.</summary>
  [Fact]
  public async Task GetResponseAsync_UsesTheStreamingPath()
  {
    using FakeModelProvider provider = new() { Response = new ModelResponse("hi", []) };
    using ChatClientAdapter adapter = new(provider, Config());

    ChatResponse response = await adapter
        .GetResponseAsync([User("hello")], cancellationToken: TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Equal(1, provider.StreamingCalls);
    Assert.Equal(0, provider.PlainCalls);
    Assert.Equal("hi", response.Text);
  }

  [Fact]
  public async Task GetResponseAsync_TextContent_BecomesAssistantTextContent()
  {
    using FakeModelProvider provider = new() { Response = new ModelResponse("hi", [], FinishReason.Stop) };
    using ChatClientAdapter adapter = new(provider, Config());

    ChatResponse response = await adapter
        .GetResponseAsync([User("hello")], cancellationToken: TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Equal("hi", response.Text);
    ChatMessage message = Assert.Single(response.Messages);
    Assert.Equal(ChatRole.Assistant, message.Role);
    Assert.Equal("hi", Assert.IsType<TextContent>(Assert.Single(message.Contents)).Text);
    Assert.Equal(ChatFinishReason.Stop, response.FinishReason);
  }

  [Fact]
  public async Task GetResponseAsync_NullContentWithToolCall_CarriesNoTextContent()
  {
    using FakeModelProvider provider = new()
    {
      Response = new ModelResponse(null, [new ToolCallRequest("c1", "read", /*lang=json,strict*/ "{\"path\":\"a\"}")], FinishReason.ToolCalls),
    };
    using ChatClientAdapter adapter = new(provider, Config());

    ChatResponse response = await adapter
        .GetResponseAsync([User("hello")], cancellationToken: TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    ChatMessage message = Assert.Single(response.Messages);
    Assert.DoesNotContain(message.Contents, content => content is TextContent);
    FunctionCallContent call = Assert.IsType<FunctionCallContent>(Assert.Single(message.Contents));
    Assert.Equal("c1", call.CallId);
    Assert.Equal("read", call.Name);
    Assert.Equal("a", call.Arguments!["path"]);
    Assert.Equal(ChatFinishReason.ToolCalls, response.FinishReason);
  }

  [Fact]
  public async Task GetResponseAsync_Reasoning_BecomesTextReasoningContent()
  {
    using FakeModelProvider provider = new()
    {
      Response = new ModelResponse("hi", []) { Reasoning = "because" },
    };
    using ChatClientAdapter adapter = new(provider, Config());

    ChatResponse response = await adapter
        .GetResponseAsync([User("hello")], cancellationToken: TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    ChatMessage message = Assert.Single(response.Messages);
    Assert.Equal("because", Assert.IsType<TextReasoningContent>(message.Contents[1]).Text);
  }

  [Fact]
  public async Task GetResponseAsync_NoReasoning_CarriesNoTextReasoningContent()
  {
    using FakeModelProvider provider = new() { Response = new ModelResponse("hi", []) };
    using ChatClientAdapter adapter = new(provider, Config());

    ChatResponse response = await adapter
        .GetResponseAsync([User("hello")], cancellationToken: TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.DoesNotContain(Assert.Single(response.Messages).Contents, content => content is TextReasoningContent);
  }

  [Fact]
  public async Task GetResponseAsync_Usage_IsCarriedAcross()
  {
    using FakeModelProvider provider = new()
    {
      Response = new ModelResponse("hi", [], Usage: new TokenUsage(11, 7, CachedInputTokens: 3, ReasoningTokens: 2)),
    };
    using ChatClientAdapter adapter = new(provider, Config());

    ChatResponse response = await adapter
        .GetResponseAsync([User("hello")], cancellationToken: TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.NotNull(response.Usage);
    Assert.Equal(11, response.Usage.InputTokenCount);
    Assert.Equal(7, response.Usage.OutputTokenCount);
    Assert.Equal(3, response.Usage.CachedInputTokenCount);
    Assert.Equal(2, response.Usage.ReasoningTokenCount);
  }

  [Fact]
  public async Task GetResponseAsync_NoUsage_ReportsNoUsage()
  {
    using FakeModelProvider provider = new() { Response = new ModelResponse("hi", []) };
    using ChatClientAdapter adapter = new(provider, Config());

    ChatResponse response = await adapter
        .GetResponseAsync([User("hello")], cancellationToken: TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Null(response.Usage);
  }

  /// <summary>The mapping is total: every value of the domain enum has a destination, and
  ///     the awkward one - Unknown - lands on Stop rather than throwing or leaking an
  ///     unmapped enum value.</summary>
  public static TheoryData<FinishReason, string> FinishReasonCases => new()
  {
    { FinishReason.Stop, "stop" },
    { FinishReason.Length, "length" },
    { FinishReason.ToolCalls, "tool_calls" },
    { FinishReason.ContentFilter, "content_filter" },
    { FinishReason.Unknown, "stop" },
  };

  [Theory]
  [MemberData(nameof(FinishReasonCases))]
  public async Task GetResponseAsync_FinishReason_MapsTotally(FinishReason reason, string expected)
  {
    using FakeModelProvider provider = new() { Response = new ModelResponse("hi", [], reason) };
    using ChatClientAdapter adapter = new(provider, Config());

    ChatResponse response = await adapter
        .GetResponseAsync([User("hello")], cancellationToken: TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Equal(expected, response.FinishReason?.Value);
  }

  [Fact]
  public async Task GetResponseAsync_FailedResult_ThrowsModelProviderExceptionCarryingTheCode()
  {
    using FakeModelProvider provider = new()
    {
      Failure = new DomainError("ProviderUnauthorized", "bad key"),
    };
    using ChatClientAdapter adapter = new(provider, Config());

    ModelProviderException thrown = await Assert
        .ThrowsAsync<ModelProviderException>(() => adapter
            .GetResponseAsync([User("hello")], cancellationToken: TestContext.Current.CancellationToken))
        .ConfigureAwait(true);

    Assert.Equal("ProviderUnauthorized", thrown.Code);
    Assert.Contains("bad key", thrown.Message, StringComparison.Ordinal);
  }

  [Fact]
  public async Task GetResponseAsync_ForwardsInstructionsAsTheSystemPrompt()
  {
    using FakeModelProvider provider = new() { Response = new ModelResponse("hi", []) };
    using ChatClientAdapter adapter = new(provider, Config());

    _ = await adapter.GetResponseAsync([User("hello")],
        new ChatOptions { Instructions = "be brief" }, TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Equal("be brief", provider.LastRequest!.SystemPrompt);
  }

  [Fact]
  public async Task GetResponseAsync_ForwardsToolsAsToolDefinitionsFromTheirJsonSchema()
  {
    using FakeModelProvider provider = new() { Response = new ModelResponse("hi", []) };
    using ChatClientAdapter adapter = new(provider, Config());
    AIFunction read = AIFunctionFactory.Create(
        (int timeoutSeconds, string path) => path,
        name: "read",
        description: "Read a file.");

    _ = await adapter.GetResponseAsync([User("hello")],
        new ChatOptions { Tools = [read] }, TestContext.Current.CancellationToken).ConfigureAwait(true);

    ToolDefinition definition = Assert.Single(provider.LastRequest!.Tools!);
    Assert.Equal("read", definition.Name);
    Assert.Equal("Read a file.", definition.Description);
    Assert.Equal(["timeoutSeconds", "path"], definition.Parameters.Select(p => p.Name));
    Assert.Equal(ToolParameterType.WholeNumber, definition.Parameters[0].Type);
    Assert.Equal(ToolParameterType.Text, definition.Parameters[1].Type);
    Assert.Equal(["timeoutSeconds", "path"], definition.RequiredParameters);
  }

  [Fact]
  public async Task GetResponseAsync_ForwardsMessagesAsDomainMessages()
  {
    using FakeModelProvider provider = new() { Response = new ModelResponse("hi", []) };
    using ChatClientAdapter adapter = new(provider, Config());

    _ = await adapter.GetResponseAsync([User("hello")], cancellationToken: TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Message message = Assert.Single(provider.LastRequest!.Messages);
    Assert.Equal(Role.User, message.Role);
    Assert.Equal("hello", message.Content);
  }

  /// <summary>The streaming member answers the same call: a provider that streams nothing
  ///     yields its whole answer as one update carrying the text, the finish reason and the
  ///     usage, so a consumer that only speaks streaming sees the same facts.</summary>
  [Fact]
  public async Task GetStreamingResponseAsync_YieldsOneUpdateCarryingTheWholeAnswer()
  {
    using FakeModelProvider provider = new()
    {
      Response = new ModelResponse("hi", [], FinishReason.Stop, new TokenUsage(4, 2)),
    };
    using ChatClientAdapter adapter = new(provider, Config());

    List<ChatResponseUpdate> updates = [];
    await foreach (ChatResponseUpdate update in adapter
        .GetStreamingResponseAsync([User("hello")], cancellationToken: TestContext.Current.CancellationToken)
        .ConfigureAwait(true))
    {
      updates.Add(update);
    }

    ChatResponseUpdate only = Assert.Single(updates);
    Assert.Equal("hi", only.Text);
    Assert.Equal(ChatFinishReason.Stop, only.FinishReason);
    UsageContent usage = Assert.Single(only.Contents.OfType<UsageContent>());
    Assert.Equal(4, usage.Details.InputTokenCount);
    Assert.Equal(2, usage.Details.OutputTokenCount);
  }

  [Fact]
  public void GetService_ReturnsTheAdapterForIChatClientAndNullForEverythingElse()
  {
    using FakeModelProvider provider = new() { Response = new ModelResponse("hi", []) };
    using ChatClientAdapter adapter = new(provider, Config());

    Assert.Same(adapter, adapter.GetService(typeof(IChatClient)));
    Assert.Null(adapter.GetService(typeof(IModelProvider)));
    Assert.Null(adapter.GetService(typeof(string)));
  }

  [Fact]
  public void Dispose_DisposesADisposableProvider()
  {
    using FakeModelProvider provider = new() { Response = new ModelResponse("hi", []) };
    ChatClientAdapter adapter = new(provider, Config());

    adapter.Dispose();

    Assert.True(provider.Disposed);
  }

  /// <summary>A provider that records the request it was handed and answers with the scripted
  ///     response or failure. Both send paths are counted so a test can prove which one the
  ///     adapter used.</summary>
  private sealed class FakeModelProvider : IModelProvider, IDisposable
  {
    public ModelResponse Response { get; init; } = new("hi", []);

    public DomainError? Failure { get; init; }

    public int StreamingCalls { get; private set; }

    public int PlainCalls { get; private set; }

    public bool Disposed { get; private set; }

    public ModelRequest? LastRequest { get; private set; }

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request, CancellationToken ct = default)
    {
      PlainCalls++;
      LastRequest = request;
      return Task.FromResult(Answer());
    }

    public Task<Result<ModelResponse>> SendStreamingAsync(ModelConfig config, ModelRequest request,
        Action<string>? onContentDelta = null, Action<string>? onReasoningDelta = null, CancellationToken ct = default)
    {
      StreamingCalls++;
      LastRequest = request;
      return Task.FromResult(Answer());
    }

    public void Dispose() => Disposed = true;

    private Result<ModelResponse> Answer() =>
        Failure is { } error ? Result.Failure<ModelResponse>(error) : Result.Success(Response);
  }
}
