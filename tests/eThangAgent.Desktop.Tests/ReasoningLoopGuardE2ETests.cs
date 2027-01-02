using eThangAgent.Desktop.ViewModels;
using Ag = eThangAgent.AgentDomain.Agent;

namespace eThangAgent.Desktop.Tests;

/// <summary>The reasoning loop guard over the composed host, the mock provider and the host's own
///     temporary SQLite database: reasoning that keeps returning to one sentence is stopped
///     mid-stream, the nudge names that sentence, the re-sent request carries it, and the composed
///     turn settles on the model's answer.</summary>
[Collection("Desktop E2E")]
[Trait("Category", "Process")]
public sealed class ReasoningLoopGuardE2ETests
{
  private static string LoopingReasoning() => string.Concat(Enumerable.Repeat(
      "Wait let me think about the retention window again.\n\nOk just write the tests.\n\n", 30));

  [Fact]
  public async Task AReasoningLoop_IsStoppedAndNudged_NamingTheLineThatRecurred()
  {
#pragma warning disable CA2007 // 'await using' cannot carry ConfigureAwait.
    await using E2E.HostHarness host = new();
#pragma warning restore CA2007
    host.ClaimHostsForCurrentTest();
    _ = await host.StartAsync();

    _ = host.Mock.Returns(E2E.ReasoningToolCall("call_1", LoopingReasoning(), "exec",
        E2E.ExecProgram("return 1;")));
    _ = host.Mock.Returns(E2E.RawCompletion("done"));

    await host.Vm.RunTurnAsync("go");

    SystemMessageEntry nudge = Assert.Single(host.Vm.Transcript.Entries.OfType<SystemMessageEntry>(),
        entry => entry.Text.StartsWith(Ag.ReasoningLoopNudge, StringComparison.Ordinal));
    Assert.Contains("Wait let me think about the retention window again", nudge.Text,
        StringComparison.Ordinal);

    Assert.True(host.Mock.RequestBodies.Count >= 2,
        $"expected the nudged re-send, got {host.Mock.RequestBodies.Count} request(s)");
    Assert.Contains("The line that recurred", host.Mock.RequestBodies[1], StringComparison.Ordinal);
    string assistant = string.Concat(host.Vm.Transcript.Entries
        .OfType<AssistantTextEntry>().Select(entry => entry.Text));
    Assert.Contains("done", assistant, StringComparison.Ordinal);
  }
}
