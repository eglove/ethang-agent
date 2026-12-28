using System.Net;
using System.Text.Json;
using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

#pragma warning disable CA2007 // test code does not need ConfigureAwait
#pragma warning disable CA2000 // HttpClient owns the handler; test lifetime bounds it
// JSON002 fires only in the format/IDE host, which cannot see that these literals are wire
// fixtures under test - the pragma pair is the repo's named decision for hand-written shapes.
#pragma warning disable JSON002 // Probable JSON string detected

namespace eThangAgent.Local.ACL.Tests;

/// <summary>The provider that calls a local server. The server speaks the OpenAI-compatible
///     chat completions wire, so the shapes here are that wire's, not a local dialect.
///     <para>EVERY TEST ASSERTS ON THE REQUEST THE SERVER WOULD RECEIVE, because the wire is
///     the whole contract: a body this provider builds wrongly is a turn that fails against a
///     real server and cannot be caught by reading the response parser.</para></summary>
public class LocalModelProviderTests
{
  private const string CompletionBody = """
    {
      "id": "chatcmpl-1", "object": "chat.completion", "model": "qwen4-35b-a3b",
      "choices": [ { "index": 0, "message": { "role": "assistant", "content": "Hello there." },
        "finish_reason": "stop" } ],
      "usage": { "prompt_tokens": 11, "completion_tokens": 4, "total_tokens": 15 }
    }
    """;

  private static LocalModelProvider Provider(FakeHttpMessageHandler handler)
      => new(new HttpClient(handler), new LocalServerConfiguration("http://127.0.0.1:1234"));

  private static ModelConfig Config(string modelId = "qwen4-35b-a3b", bool acceptsImageInput = false,
      ReasoningEffort? effort = null)
      => ModelConfig.Create(modelId, 512, 0.2f, 8192, effort: effort,
          acceptsImageInput: acceptsImageInput)
          .ValueOrNull!;

  private static ModelRequest Ask(string text)
      => new([new Message(Role.User, text, DateTimeOffset.UnixEpoch)]);

  [Fact]
  public async Task ACall_PostsTheChatCompletionsPathOnTheConfiguredHost()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(CompletionBody);

    _ = await Provider(handler).SendAsync(Config(), Ask("hi"),
        TestContext.Current.CancellationToken);

    HttpRequestMessage request = Assert.Single(handler.Requests);
    Assert.Equal(HttpMethod.Post, request.Method);
    Assert.Equal("http://127.0.0.1:1234/v1/chat/completions", request.RequestUri!.AbsoluteUri);
  }

  [Fact]
  public async Task ACall_NamesTheModelAndCarriesTheSamplingKnobsTheConfigStates()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(CompletionBody);

    _ = await Provider(handler).SendAsync(Config(), Ask("hi"),
        TestContext.Current.CancellationToken);

    JsonElement body = handler.BodyJson();
    Assert.Equal("qwen4-35b-a3b", body.GetProperty("model").GetString());
    Assert.Equal(512, body.GetProperty("max_tokens").GetInt32());
    Assert.Equal(0.2f, body.GetProperty("temperature").GetSingle());
    Assert.False(body.TryGetProperty("stream", out _));
    Assert.False(body.TryGetProperty("stream_options", out _));
  }

  [Fact]
  public async Task ASystemPrompt_RidesAsASystemMessage()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(CompletionBody);
    ModelRequest request = Ask("hi") with { SystemPrompt = "be brief" };

    _ = await Provider(handler).SendAsync(Config(), request,
        TestContext.Current.CancellationToken);

    JsonElement messages = handler.BodyJson().GetProperty("messages");
    Assert.Equal("system", messages[0].GetProperty("role").GetString());
    Assert.Equal("be brief", messages[0].GetProperty("content").GetString());
    Assert.Equal("user", messages[1].GetProperty("role").GetString());
  }

  [Fact]
  public async Task Tools_TravelInTheNestedFunctionShape_TheWireRequires()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(CompletionBody);
    ModelRequest request = Ask("hi") with
    {
      Tools = [new ToolDefinition("read", "Read a file.",
          [new ToolParameter("path", ToolParameterType.Text, "The path.")])],
    };

    _ = await Provider(handler).SendAsync(Config(), request,
        TestContext.Current.CancellationToken);

    JsonElement tool = handler.BodyJson().GetProperty("tools")[0];
    Assert.Equal("function", tool.GetProperty("type").GetString());
    JsonElement function = tool.GetProperty("function");
    Assert.Equal("read", function.GetProperty("name").GetString());
    Assert.Equal("string", function.GetProperty("parameters").GetProperty("properties")
        .GetProperty("path").GetProperty("type").GetString());
    Assert.Equal("path", function.GetProperty("parameters").GetProperty("required")[0].GetString());
  }

  [Fact]
  public async Task APlainAnswer_IsReadIntoContentUsageAndFinishReason()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(CompletionBody);

    Result<ModelResponse> sent = await Provider(handler).SendAsync(Config(), Ask("hi"),
        TestContext.Current.CancellationToken);

    ModelResponse response = sent.ValueOrNull!;
    Assert.Equal("Hello there.", response.Content);
    Assert.Equal(FinishReason.Stop, response.FinishReason);
    Assert.Equal(11, response.Usage!.Value.InputTokens);
    Assert.Equal(4, response.Usage.Value.OutputTokens);
    Assert.Equal("qwen4-35b-a3b", response.ServedModelId);
  }

  [Fact]
  public async Task AToolCall_IsReadWithItsIdNameAndArguments()
  {
    const string toolBody = """
      { "model": "qwen4-35b-a3b", "choices": [ { "index": 0,
        "message": { "role": "assistant", "content": "",
          "tool_calls": [ { "id": "call_1", "type": "function",
            "function": { "name": "ping", "arguments": "{\"value\":7}" } } ] },
        "finish_reason": "tool_calls" } ] }
      """;
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(toolBody);

    Result<ModelResponse> sent = await Provider(handler).SendAsync(Config(), Ask("hi"),
        TestContext.Current.CancellationToken);

    ToolCallRequest call = Assert.Single(sent.ValueOrNull!.ToolCalls);
    Assert.Equal("call_1", call.Id);
    Assert.Equal("ping", call.Name);
    Assert.Equal("{\"value\":7}", call.Arguments);
    Assert.Equal(FinishReason.ToolCalls, sent.ValueOrNull.FinishReason);
  }

  [Fact]
  public async Task AReasoningModel_ReportsItsReasoningWithoutPuttingItInTheContent()
  {
    const string reasoningBody = """
      { "model": "qwen4-35b-a3b", "choices": [ { "index": 0,
        "message": { "role": "assistant", "content": "Hi there.",
          "reasoning_content": "The user greeted me." }, "finish_reason": "stop" } ] }
      """;
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(reasoningBody);

    Result<ModelResponse> sent = await Provider(handler).SendAsync(Config(), Ask("hi"),
        TestContext.Current.CancellationToken);

    Assert.Equal("Hi there.", sent.ValueOrNull!.Content);
    Assert.Equal("The user greeted me.", sent.ValueOrNull.Reasoning);
  }

  [Fact]
  public async Task AnAssistantToolCall_IsSentBackWithItsFunctionNested()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(CompletionBody);
    ModelRequest request = new(
    [
        new Message(Role.User, "hi", DateTimeOffset.UnixEpoch),
        new Message(Role.Assistant, "", DateTimeOffset.UnixEpoch,
            [new ToolCall("call_1", "ping", "{\"value\":7}")]),
        new Message(Role.Tool, "pong", DateTimeOffset.UnixEpoch, ToolCallId: "call_1"),
    ]);

    _ = await Provider(handler).SendAsync(Config(), request,
        TestContext.Current.CancellationToken);

    JsonElement messages = handler.BodyJson().GetProperty("messages");
    JsonElement call = messages[1].GetProperty("tool_calls")[0];
    Assert.Equal("call_1", call.GetProperty("id").GetString());
    Assert.Equal("ping", call.GetProperty("function").GetProperty("name").GetString());
    Assert.Equal("call_1", messages[2].GetProperty("tool_call_id").GetString());
  }

  [Fact]
  public async Task AToolResultWithNoCallId_IsRefusedBeforeAnyRequestIsSent()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(CompletionBody);
    ModelRequest request = new([new Message(Role.Tool, "pong", DateTimeOffset.UnixEpoch)]);

    Result<ModelResponse> sent = await Provider(handler).SendAsync(Config(), request,
        TestContext.Current.CancellationToken);

    Assert.False(sent.IsSuccess);
    Assert.Equal("InvalidRequest", sent.Error.Code);
    Assert.Equal(0, handler.CallCount);
  }

  [Theory]
  [InlineData(HttpStatusCode.Unauthorized, "ProviderUnauthorized")]
  [InlineData(HttpStatusCode.TooManyRequests, "RateLimited")]
  [InlineData(HttpStatusCode.NotFound, "ModelRejected")]
  [InlineData(HttpStatusCode.InternalServerError, "ProviderError")]
  public async Task AFailedStatus_IsANamedFailureCarryingTheServersOwnText(
      HttpStatusCode status, string expectedCode)
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(
        "{ \"error\": { \"message\": \"no model loaded\" } }", status);

    Result<ModelResponse> sent = await Provider(handler).SendAsync(Config(), Ask("hi"),
        TestContext.Current.CancellationToken);

    Assert.False(sent.IsSuccess);
    Assert.Equal(expectedCode, sent.Error.Code);
    Assert.Contains("no model loaded", sent.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public async Task AContextOverflow_IsItsOwnCode_SoTheWalkCanActOnIt()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(
        "{ \"error\": { \"message\": \"the request exceeds the available context size\" } }",
        HttpStatusCode.BadRequest);

    Result<ModelResponse> sent = await Provider(handler).SendAsync(Config(), Ask("hi"),
        TestContext.Current.CancellationToken);

    Assert.False(sent.IsSuccess);
    Assert.Equal("ContextWindowExceeded", sent.Error.Code);
  }

  [Fact]
  public async Task AnImageOnAModelThatTakesNone_IsRefusedBeforeAnyRequestIsSent()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(CompletionBody);
    ModelRequest request = new(
    [
        new Message(Role.User, "what is this", DateTimeOffset.UnixEpoch, Parts:
            [new MessagePart.TextPart("what is this"),
             new MessagePart.ImagePart("image/png", "iVBORw0KGgo=")]),
    ]);

    Result<ModelResponse> sent = await Provider(handler).SendAsync(Config(), request,
        TestContext.Current.CancellationToken);

    Assert.False(sent.IsSuccess);
    Assert.Equal("ImageInputUnsupported", sent.Error.Code);
    Assert.Equal(0, handler.CallCount);
  }

  [Fact]
  public async Task AnImageOnAModelThatTakesOne_TravelsAsADataUrlPart()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(CompletionBody);
    ModelRequest request = new(
    [
        new Message(Role.User, "what is this", DateTimeOffset.UnixEpoch, Parts:
            [new MessagePart.TextPart("what is this"),
             new MessagePart.ImagePart("image/png", "iVBORw0KGgo=")]),
    ]);

    _ = await Provider(handler).SendAsync(Config(acceptsImageInput: true), request,
        TestContext.Current.CancellationToken);

    JsonElement content = handler.BodyJson().GetProperty("messages")[0].GetProperty("content");
    JsonElement image = content.EnumerateArray()
        .Single(part => part.GetProperty("type").GetString() == "image_url");
    Assert.StartsWith("data:image/png;base64,",
        image.GetProperty("image_url").GetProperty("url").GetString()!, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ACall_ReportsHowLongItTook()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(CompletionBody);

    Result<ModelResponse> sent = await Provider(handler).SendAsync(Config(), Ask("hi"),
        TestContext.Current.CancellationToken);

    Assert.NotNull(sent.ValueOrNull);
    Assert.True(sent.ValueOrNull.DurationMs >= 0);
  }

  /// <summary>A reasoning payload the local wire keeps: the reasoning text as JSON text,
  ///     which is what the chat-completions wire's string member carries.</summary>
  private const string ReasoningPayload = /*lang=json,strict*/ "\"The user greeted me.\"";

  [Fact]
  public async Task AReasoningModel_KeepsItsReasoningAsTheMessagesEchoablePayload()
  {
    const string reasoningBody = """
      { "model": "qwen4-35b-a3b", "choices": [ { "index": 0,
        "message": { "role": "assistant", "content": "Hi there.",
          "reasoning_content": "The user greeted me." }, "finish_reason": "stop" } ] }
      """;
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(reasoningBody);

    Result<ModelResponse> sent = await Provider(handler).SendAsync(Config(), Ask("hi"),
        TestContext.Current.CancellationToken);

    Assert.Equal(ReasoningPayload, sent.ValueOrNull!.ReasoningItemJson);
  }

  [Fact]
  public async Task AResponseWithNoReasoning_KeepsNoEchoablePayload()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(CompletionBody);

    Result<ModelResponse> sent = await Provider(handler).SendAsync(Config(), Ask("hi"),
        TestContext.Current.CancellationToken);

    Assert.Null(sent.ValueOrNull!.ReasoningItemJson);
  }

  [Fact]
  public async Task AnAssistantMessageCarryingReasoning_SendsItBackAsReasoningContent()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(CompletionBody);
    ModelRequest request = new(
    [
        new Message(Role.User, "hi", DateTimeOffset.UnixEpoch),
        new Message(Role.Assistant, "Hi there.", DateTimeOffset.UnixEpoch,
            ReasoningJson: ReasoningPayload),
        new Message(Role.User, "and again", DateTimeOffset.UnixEpoch),
    ]);

    _ = await Provider(handler).SendAsync(Config(), request,
        TestContext.Current.CancellationToken);

    JsonElement messages = handler.BodyJson().GetProperty("messages");
    Assert.Equal("The user greeted me.",
        messages[1].GetProperty("reasoning_content").GetString());
  }

  [Fact]
  public async Task AnAssistantMessageWithNoReasoning_CarriesNoReasoningContentMember()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(CompletionBody);
    ModelRequest request = new(
    [
        new Message(Role.User, "hi", DateTimeOffset.UnixEpoch),
        new Message(Role.Assistant, "Hi there.", DateTimeOffset.UnixEpoch),
    ]);

    _ = await Provider(handler).SendAsync(Config(), request,
        TestContext.Current.CancellationToken);

    JsonElement messages = handler.BodyJson().GetProperty("messages");
    Assert.False(messages[1].TryGetProperty("reasoning_content", out _));
  }

  [Fact]
  public async Task AMessageThatIsNotAnAssistantMessage_NeverCarriesReasoningContent()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(CompletionBody);
    ModelRequest request = new(
    [
        new Message(Role.User, "hi", DateTimeOffset.UnixEpoch, ReasoningJson: ReasoningPayload),
    ]);

    _ = await Provider(handler).SendAsync(Config(), request,
        TestContext.Current.CancellationToken);

    JsonElement messages = handler.BodyJson().GetProperty("messages");
    Assert.False(messages[0].TryGetProperty("reasoning_content", out _));
  }

  [Fact]
  public async Task APayloadFromAnotherWire_IsNotSentAsReasoningContent()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(CompletionBody);
    ModelRequest request = new(
    [
        new Message(Role.User, "hi", DateTimeOffset.UnixEpoch),
        new Message(Role.Assistant, "Hi there.", DateTimeOffset.UnixEpoch,
            ReasoningJson: /*lang=json,strict*/ "{\"id\":\"rs_1\",\"type\":\"reasoning\",\"encrypted_content\":\"abc\"}"),
    ]);

    _ = await Provider(handler).SendAsync(Config(), request,
        TestContext.Current.CancellationToken);

    JsonElement messages = handler.BodyJson().GetProperty("messages");
    Assert.False(messages[1].TryGetProperty("reasoning_content", out _));
  }

  [Fact]
  public async Task AReasoningAnswer_RoundTripsIntoTheNextRequestsAssistantMessage()
  {
    const string reasoningBody = """
      { "model": "qwen4-35b-a3b", "choices": [ { "index": 0,
        "message": { "role": "assistant", "content": "Hi there.",
          "reasoning_content": "The user greeted me." }, "finish_reason": "stop" } ] }
      """;
    FakeHttpMessageHandler first = FakeHttpMessageHandler.Json(reasoningBody);
    Result<ModelResponse> answer = await Provider(first).SendAsync(Config(), Ask("hi"),
        TestContext.Current.CancellationToken);

    FakeHttpMessageHandler second = FakeHttpMessageHandler.Json(CompletionBody);
    ModelRequest followUp = new(
    [
        new Message(Role.User, "hi", DateTimeOffset.UnixEpoch),
        new Message(Role.Assistant, answer.ValueOrNull!.Content ?? "", DateTimeOffset.UnixEpoch,
            ReasoningJson: answer.ValueOrNull.ReasoningItemJson),
        new Message(Role.User, "and again", DateTimeOffset.UnixEpoch),
    ]);
    _ = await Provider(second).SendAsync(Config(), followUp,
        TestContext.Current.CancellationToken);

    JsonElement messages = second.BodyJson().GetProperty("messages");
    Assert.Equal("The user greeted me.",
        messages[1].GetProperty("reasoning_content").GetString());
  }

  [Fact]
  public async Task AConfigThatAsksForNoReasoning_SendsTheReasoningOffSignal()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(CompletionBody);

    _ = await Provider(handler).SendAsync(Config(effort: ReasoningEffort.None), Ask("hi"),
        TestContext.Current.CancellationToken);

    Assert.Equal("none", handler.BodyJson().GetProperty("reasoning_effort").GetString());
  }

  [Fact]
  public async Task AConfigThatStatesNoEffort_SendsNoReasoningEffort()
  {
    FakeHttpMessageHandler handler = FakeHttpMessageHandler.Json(CompletionBody);

    _ = await Provider(handler).SendAsync(Config(), Ask("hi"),
        TestContext.Current.CancellationToken);

    Assert.False(handler.BodyJson().TryGetProperty("reasoning_effort", out _));
  }

  [Fact]
  public async Task AServerThatIsNotRunning_IsANamedFailure()
  {
    LocalModelProvider provider = Provider(new FakeHttpMessageHandler(_ =>
        throw new HttpRequestException("connection refused")));

    Result<ModelResponse> sent = await provider.SendAsync(Config(), Ask("hi"),
        TestContext.Current.CancellationToken);

    Assert.False(sent.IsSuccess);
    Assert.Equal("ProviderError", sent.Error.Code);
  }
}
