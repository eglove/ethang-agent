using System.Text.Json;
using eThangAgent.ConversationDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Composition.Tests;

/// <summary>End to end over the composed container and the local mock provider: a scripted
///     turn runs an exec that writes one file and then an exec that changes nothing, and the
///     tool result answering each call carries its own workspace change report.</summary>
[Trait("Category", "Process")]
public sealed class ExecChangeReportE2ETests
{
  private const string Model = "alpha/model";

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

  private static string Exec(string title, string program) =>
      JsonSerializer.Serialize(new { timeoutSeconds = 30, title, program });

  [Fact]
  public async Task RootTurn_WritesAFileThenChangesNothing_ToolResultsCarryEachChangeReport()
  {
    ComposedHostHarness session = await ComposedHostHarness.StartAsync([Model]).ConfigureAwait(true);
    try
    {
      int calls = 0;
      session.Provider.Responder = _ =>
      {
        calls++;
        return calls switch
        {
          1 => MockAnswer.Ok(FunctionCall("call_1", Exec("write a file",
              "File.WriteAllText(Path.Combine(Workspace, \"made-by-exec.txt\"), \"hello\"); return \"written\";"))),
          2 => MockAnswer.Ok(FunctionCall("call_2", Exec("change nothing", "return \"untouched\";"))),
          _ => MockAnswer.Ok(MockProviderServer.Completion(null, "both steps done")),
        };
      };

      Result<string> turn = await session.SendAsync("write then check").ConfigureAwait(true);

      Assert.True(turn.IsSuccess, turn.Error?.Message);
      Assert.Equal("both steps done", turn.Value);
      Assert.Equal(3, session.Provider.ResponseRequestCount);
      List<Message> results = [.. session.Conversation.Messages.Where(message => message.Role == Role.Tool)];
      Assert.Equal(2, results.Count);
      Assert.Equal("call_1", results[0].ToolCallId);
      Assert.Contains("written", results[0].Content, StringComparison.Ordinal);
      Assert.Contains("modified 1 workspace file — made-by-exec.txt (added)", results[0].Content,
          StringComparison.Ordinal);
      Assert.Equal("call_2", results[1].ToolCallId);
      Assert.Contains("modified 0 workspace files — the program completed but changed nothing",
          results[1].Content, StringComparison.Ordinal);
      Assert.Equal("hello", await File.ReadAllTextAsync(
          Path.Combine(session.WorkspaceRoot, "made-by-exec.txt"),
          TestContext.Current.CancellationToken).ConfigureAwait(true));
    }
    finally
    {
      session.Dispose();
    }
  }
}
