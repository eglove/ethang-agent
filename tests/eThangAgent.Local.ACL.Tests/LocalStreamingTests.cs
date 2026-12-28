using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

#pragma warning disable CA2007 // test code does not need ConfigureAwait
#pragma warning disable CA2000 // HttpClient owns the handler; test lifetime bounds it
// JSON002 fires only in the format/IDE host, which cannot see that these literals are wire
// fixtures under test - the pragma pair is the repo's named decision for hand-written shapes.
#pragma warning disable JSON002 // Probable JSON string detected

namespace eThangAgent.Local.ACL.Tests;

/// <summary>Streaming against a local server: the same OpenAI-compatible chunk shape, with the
///     <c>[DONE]</c> terminator. Deltas are observational - the assembled response is the same
///     value the non-streaming call produces.</summary>
public class LocalStreamingTests
{
  /// <summary>Three content chunks, one reasoning chunk, a finish, and the terminator.</summary>
  private const string Frames = """
    data: {"choices":[{"index":0,"delta":{"reasoning_content":"thinking"},"finish_reason":null}]}

    data: {"choices":[{"index":0,"delta":{"content":"Hi"},"finish_reason":null}]}

    data: {"choices":[{"index":0,"delta":{"content":" there"},"finish_reason":null}]}

    data: {"choices":[{"index":0,"delta":{"content":"!"},"finish_reason":null}]}

    data: {"choices":[{"index":0,"delta":{},"finish_reason":"stop"}],"usage":{"prompt_tokens":5,"completion_tokens":3}}

    data: [DONE]

    """;

  private static LocalModelProvider Provider(FakeHttpMessageHandler handler)
      => new(new HttpClient(handler), new LocalServerConfiguration("http://127.0.0.1:1234"));

  private static ModelConfig Config()
      => ModelConfig.Create("qwen4-35b-a3b", 512, 0.2f, 8192).ValueOrNull!;

  private static ModelRequest Ask()
      => new([new Message(Role.User, "hi", DateTimeOffset.UnixEpoch)]);

  [Fact]
  public async Task AStreamingCall_AsksForAStream()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Sse(Frames);

    _ = await Provider(handler).SendStreamingAsync(Config(), Ask(),
        ct: TestContext.Current.CancellationToken);

    Assert.True(handler.BodyJson().GetProperty("stream").GetBoolean());
  }

  [Fact]
  public async Task AStreamingCall_AsksTheServerToIncludeUsageInTheStream()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Sse(Frames);

    _ = await Provider(handler).SendStreamingAsync(Config(), Ask(),
        ct: TestContext.Current.CancellationToken);

    Assert.True(handler.BodyJson()
        .GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
  }

  [Fact]
  public async Task AStreamingCall_EmitsEachContentDeltaInOrder()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Sse(Frames);
    List<string> deltas = [];

    _ = await Provider(handler).SendStreamingAsync(Config(), Ask(),
        deltas.Add, ct: TestContext.Current.CancellationToken);

    Assert.Equal(["Hi", " there", "!"], deltas);
  }

  [Fact]
  public async Task AStreamingCall_EmitsReasoningDeltasOnTheirOwnChannel()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Sse(Frames);
    List<string> reasoning = [];

    _ = await Provider(handler).SendStreamingAsync(Config(), Ask(),
        onReasoningDelta: reasoning.Add, ct: TestContext.Current.CancellationToken);

    Assert.Equal(["thinking"], reasoning);
  }

  [Fact]
  public async Task AStreamingCall_AssemblesTheSameResponseTheNonStreamingOneWould()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Sse(Frames);

    Result<ModelResponse> sent = await Provider(handler).SendStreamingAsync(Config(), Ask(),
        ct: TestContext.Current.CancellationToken);

    Assert.True(sent.IsSuccess, sent.Error?.Message);
    ModelResponse response = sent.ValueOrNull!;
    Assert.Equal("Hi there!", response.Content);
    Assert.Equal("thinking", response.Reasoning);
    Assert.Equal(FinishReason.Stop, response.FinishReason);
    Assert.Equal(5, response.Usage!.Value.InputTokens);
    Assert.Equal(3, response.Usage.Value.OutputTokens);
  }

  [Fact]
  public async Task AUsageChunkWithNoChoices_IsAssembledWithItsCachedTokens()
  {
    const string frames = """
      data: {"choices":[{"index":0,"delta":{"content":"Hi"},"finish_reason":null}]}

      data: {"choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}

      data: {"choices":[],"usage":{"prompt_tokens":18,"completion_tokens":2,"prompt_tokens_details":{"cached_tokens":13}}}

      data: [DONE]

      """;
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Sse(frames);

    Result<ModelResponse> sent = await Provider(handler).SendStreamingAsync(Config(), Ask(),
        ct: TestContext.Current.CancellationToken);

    Assert.True(sent.IsSuccess, sent.Error?.Message);
    TokenUsage usage = sent.ValueOrNull!.Usage!.Value;
    Assert.Equal(18, usage.InputTokens);
    Assert.Equal(2, usage.OutputTokens);
    Assert.Equal(13, usage.CachedInputTokens);
  }

  [Fact]
  public async Task AStreamingCall_KeepsTheReasoningAsTheMessagesEchoablePayload()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Sse(Frames);

    Result<ModelResponse> sent = await Provider(handler).SendStreamingAsync(Config(), Ask(),
        ct: TestContext.Current.CancellationToken);

    Assert.Equal(/*lang=json,strict*/ "\"thinking\"", sent.ValueOrNull!.ReasoningItemJson);
  }

  [Fact]
  public async Task AStreamedToolCall_IsAssembledFromItsFragments()
  {
    const string frames = """
      data: {"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":"call_1","type":"function","function":{"name":"ping","arguments":""}}]},"finish_reason":null}]}

      data: {"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":"{\"val"}}]},"finish_reason":null}]}

      data: {"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":"ue\":7}"}}]},"finish_reason":null}]}

      data: {"choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}

      data: [DONE]

      """;
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Sse(frames);

    Result<ModelResponse> sent = await Provider(handler).SendStreamingAsync(Config(), Ask(),
        ct: TestContext.Current.CancellationToken);

    ToolCallRequest call = Assert.Single(sent.ValueOrNull!.ToolCalls);
    Assert.Equal("call_1", call.Id);
    Assert.Equal("ping", call.Name);
    Assert.Equal("{\"value\":7}", call.Arguments);
    Assert.Equal(FinishReason.ToolCalls, sent.ValueOrNull.FinishReason);
  }

  [Fact]
  public async Task AStreamThatEndsWithoutItsTerminator_IsANamedFailure()
  {
    const string truncated = """
      data: {"choices":[{"index":0,"delta":{"content":"Hi"},"finish_reason":null}]}

      """;
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Sse(truncated);

    Result<ModelResponse> sent = await Provider(handler).SendStreamingAsync(Config(), Ask(),
        ct: TestContext.Current.CancellationToken);

    Assert.False(sent.IsSuccess);
    Assert.Equal("ProviderError", sent.Error.Code);
  }

  [Fact]
  public async Task AServerThatIgnoresTheStreamFlag_IsReadAsAPlainBody()
  {
    const string body = """
      { "model": "qwen4-35b-a3b", "choices": [ { "index": 0,
        "message": { "role": "assistant", "content": "Hello there." },
        "finish_reason": "stop" } ] }
      """;
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(body);

    Result<ModelResponse> sent = await Provider(handler).SendStreamingAsync(Config(), Ask(),
        ct: TestContext.Current.CancellationToken);

    Assert.Equal("Hello there.", sent.ValueOrNull!.Content);
  }

  [Fact]
  public async Task AStreamingCall_ReportsWhenItsFirstDeltaArrived()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Sse(Frames);

    Result<ModelResponse> sent = await Provider(handler).SendStreamingAsync(Config(), Ask(),
        ct: TestContext.Current.CancellationToken);

    Assert.NotNull(sent.ValueOrNull);
    Assert.True(sent.ValueOrNull.FirstTokenMs >= 0);
  }
}
