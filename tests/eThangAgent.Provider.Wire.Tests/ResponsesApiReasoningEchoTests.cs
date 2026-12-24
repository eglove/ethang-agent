using System.Net;
using System.Text;
using System.Text.Json;
using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Provider.Wire.Tests;

// Pins for the reasoning ECHO channel: a reasoning item a provider returned is carried on
// the assistant message and rides the next request's input array, in the order the provider
// returned it, ahead of the function_call items that answer it.
public class ResponsesApiReasoningEchoTests
{
  [Fact]
  public void BuildInput_AssistantMessageCarryingReasoning_EmitsTheReasoningItemFirst()
  {
    DateTimeOffset sentAt = new(2026, 1, 15, 8, 30, 5, TimeSpan.Zero);
    Message assistant = new(Role.Assistant, "391", sentAt,
        [new ToolCall("call_1", "get_weather", /*lang=json,strict*/ "{\"city\":\"Boston\"}")],
        ReasoningJson: /*lang=json,strict*/ "{\"id\":\"rs_1\",\"type\":\"reasoning\",\"encrypted_content\":\"abc\"}");
    ModelRequest request = new([
        new Message(Role.User, "weather?", sentAt),
        assistant,
        new Message(Role.Tool, "62F", sentAt, ToolCallId: "call_1")]);

    string json = Serialize(ResponsesApiRequestCore.BuildInput(request));

    // The reasoning item precedes the function_call it belongs to.
    int reasoningAt = json.IndexOf("\"type\":\"reasoning\"", StringComparison.Ordinal);
    int callAt = json.IndexOf("\"type\":\"function_call\"", StringComparison.Ordinal);
    Assert.True(reasoningAt >= 0, "the reasoning item must be emitted: " + json);
    Assert.True(callAt > reasoningAt, "the reasoning item must precede the function_call: " + json);
    Assert.Contains("encrypted_content", json, StringComparison.Ordinal);
  }

  [Fact]
  public void BuildInput_AssistantMessageWithoutReasoning_EmitsNoReasoningItem()
  {
    DateTimeOffset sentAt = new(2026, 1, 15, 8, 30, 5, TimeSpan.Zero);
    ModelRequest request = new([new Message(Role.Assistant, "plain", sentAt)]);

    string json = Serialize(ResponsesApiRequestCore.BuildInput(request));

    Assert.DoesNotContain("reasoning", json, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public void BuildInput_AssistantMessageCarryingAPayloadFromAnotherWire_EmitsNoReasoningItem()
  {
    DateTimeOffset sentAt = new(2026, 1, 15, 8, 30, 5, TimeSpan.Zero);
    Message assistant = new(Role.Assistant, "plain", sentAt,
        ReasoningJson: /*lang=json,strict*/ "\"The user greeted me.\"");
    ModelRequest request = new([
        new Message(Role.User, "hi", sentAt),
        assistant]);

    string json = Serialize(ResponsesApiRequestCore.BuildInput(request));

    Assert.DoesNotContain("reasoning", json, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public void ParseResponse_ReasoningItem_CapturesTheItemVerbatim()
  {
    using JsonDocument doc = JsonDocument.Parse(ParseBody);

    Result<ModelResponse> result = ResponsesApiRequestCore.ParseResponse(doc.RootElement);

    Assert.True(result.IsSuccess);
    Assert.NotNull(result.Value.ReasoningItemJson);
    using JsonDocument item = JsonDocument.Parse(result.Value.ReasoningItemJson);
    Assert.Equal("reasoning", item.RootElement.GetProperty("type").GetString());
    Assert.Equal("zzz", item.RootElement.GetProperty("encrypted_content").GetString());
  }

  [Fact]
  public void ParseResponse_NoReasoningItem_ReasoningItemJsonIsNull()
  {
    using JsonDocument doc = JsonDocument.Parse(NoReasoningBody);

    Result<ModelResponse> result = ResponsesApiRequestCore.ParseResponse(doc.RootElement);

    Assert.True(result.IsSuccess);
    Assert.Null(result.Value.ReasoningItemJson);
  }

  [Fact]
  public async Task ReadSseStreamAsync_TerminalReasoningItem_CapturesTheItemVerbatim()
  {
    using HttpResponseMessage response = Stream(TerminalWithReasoning);

    Result<ModelResponse> result = await ResponsesApiStreamCore.ReadSseStreamAsync(
        response, null, null, TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.NotNull(result.Value.ReasoningItemJson);
    using JsonDocument item = JsonDocument.Parse(result.Value.ReasoningItemJson);
    Assert.Equal("streamed", item.RootElement.GetProperty("encrypted_content").GetString());
  }

  [Fact]
  public async Task ReadSseStreamAsync_NoReasoningItem_ReasoningItemJsonIsNull()
  {
    using HttpResponseMessage response = Stream(TerminalWithoutReasoning);

    Result<ModelResponse> result = await ResponsesApiStreamCore.ReadSseStreamAsync(
        response, null, null, TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Null(result.Value.ReasoningItemJson);
  }

  private const string ParseBody =
      "{\"status\":\"completed\",\"output\":[{\"id\":\"rs_9\",\"type\":\"reasoning\",\"summary\":[],\"encrypted_content\":\"zzz\"},{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"hi\"}]}]}";

  private const string NoReasoningBody =
      "{\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"hi\"}]}]}";

  private const string TerminalWithReasoning =
      "data: {\"type\":\"response.completed\",\"response\":{\"status\":\"completed\",\"output\":[{\"id\":\"rs_5\",\"type\":\"reasoning\",\"summary\":[],\"encrypted_content\":\"streamed\"},{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"391\"}]}]}}\n\ndata: [DONE]\n\n";

  private const string TerminalWithoutReasoning =
      "data: {\"type\":\"response.completed\",\"response\":{\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"hi\"}]}]}}\n\ndata: [DONE]\n\n";

  private static HttpResponseMessage Stream(string sse) => new(HttpStatusCode.OK)
  {
    Content = new StringContent(sse, Encoding.UTF8, "text/event-stream"),
  };

  private static string Serialize(object[] items) => JsonSerializer.Serialize(items);
}
