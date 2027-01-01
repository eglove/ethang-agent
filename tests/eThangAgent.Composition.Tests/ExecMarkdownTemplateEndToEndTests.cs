using System.Text.Json;
using eThangAgent.ConversationDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Composition.Tests;

/// <summary>End to end over the composed container: a session whose mock provider asks for an
///     exec call written as the literal markdown template runs the program against the real
///     workspace, records the canonical JSON arguments in the conversation, and replays that
///     JSON to the provider on the next model call.</summary>
[Trait("Category", "Process")]
public sealed class ExecMarkdownTemplateEndToEndTests
{
  private const string Head = "alpha/model";

  private const string ProgramText =
      "File.WriteAllText(Path.Combine(Workspace, \"probe.txt\"), \"from-template\");\nreturn \"marker written\";";

  private const string TemplateText =
      "---\ntitle: write the probe\ntimeoutSeconds: 30\n---\n\n```csharp\n" + ProgramText + "\n```";

  private static string FunctionCall(string callId, string arguments) =>
      JsonSerializer.Serialize(new
      {
        model = (string?)null,
        status = "completed",
        output = new object[]
        {
          new { type = "function_call", call_id = callId, name = "exec", arguments },
        },
        usage = new { input_tokens = 11, output_tokens = 5 },
      });

  [Fact]
  public async Task RootTurn_ExecCallWrittenAsMarkdownTemplate_RunsAndReplaysAsJson()
  {
    using ComposedHostHarness session = await ComposedHostHarness.StartAsync([Head]);
    int calls = 0;
    session.Provider.Responder = _ =>
    {
      calls++;
      return calls == 1
          ? MockAnswer.Ok(FunctionCall("call_1", TemplateText))
          : MockAnswer.Ok(MockProviderServer.Completion(null, "template ran"));
    };

    Result<string> turn = await session.SendAsync("write the probe");

    Assert.True(turn.IsSuccess, turn.Error?.Message);
    Assert.Equal("template ran", turn.Value);
    Assert.Equal(2, calls);
    string written = await File.ReadAllTextAsync(
        Path.Combine(session.WorkspaceRoot, "probe.txt"), TestContext.Current.CancellationToken);
    Assert.Equal("from-template", written);

    IReadOnlyList<Message> messages = session.Conversation.Messages;
    Message answered = Assert.Single(messages, m => m.Role == Role.Tool);
    Assert.Contains("marker written", answered.Content, StringComparison.Ordinal);

    Message call = Assert.Single(messages, m => m.Role == Role.Assistant && m.ToolCalls is { Count: > 0 });
    ToolCall recorded = Assert.Single(call.ToolCalls!);
    using JsonDocument recordedArgs = JsonDocument.Parse(recorded.Arguments);
    Assert.Equal("write the probe", recordedArgs.RootElement.GetProperty("title").GetString());
    Assert.Equal(30, recordedArgs.RootElement.GetProperty("timeoutSeconds").GetInt32());
    Assert.Equal(ProgramText, recordedArgs.RootElement.GetProperty("program").GetString());

    Assert.Equal(2, session.Provider.ResponseBodies.Count);
    using JsonDocument replay = JsonDocument.Parse(session.Provider.ResponseBodies[1]);
    JsonElement replayedCall = Assert.Single(
        replay.RootElement.GetProperty("input").EnumerateArray(),
        item => item.TryGetProperty("type", out JsonElement type) && type.GetString() == "function_call");
    using JsonDocument replayArgs = JsonDocument.Parse(replayedCall.GetProperty("arguments").GetString()!);
    Assert.Equal("write the probe", replayArgs.RootElement.GetProperty("title").GetString());
    Assert.Equal(30, replayArgs.RootElement.GetProperty("timeoutSeconds").GetInt32());
    Assert.Equal(ProgramText, replayArgs.RootElement.GetProperty("program").GetString());
  }
}
