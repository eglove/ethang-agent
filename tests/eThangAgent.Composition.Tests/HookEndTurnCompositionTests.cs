using eThangAgent.ConversationDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Composition.Tests;

/// <summary>End to end over the composed container: a real session with a real database and a
///     local mock model provider runs an end-turn hook script from the workspace's
///     .ethang/hooks directory. The hook posts a user message once, which keeps the session
///     going for a second turn, and the conversation holds one copy of each user message.</summary>
[Trait("Category", "Process")]
public class HookEndTurnCompositionTests
{
  private const string Head = "alpha/model";

  [Fact]
  public async Task EndTurnHook_OverComposedSession_RunsASecondTurn()
  {
    using ComposedHostHarness session = await ComposedHostHarness.StartAsync([Head]);
    string hooksDir = Path.Combine(session.WorkspaceRoot, ".ethang", "hooks");
    _ = Directory.CreateDirectory(hooksDir);
    string script =
        "string marker = ResolvePath(\".hook-fired\"); " +
        "if (!File.Exists(marker)) { File.WriteAllText(marker, \"1\"); Hook.User(\"follow up\"); }";
    await File.WriteAllTextAsync(Path.Combine(hooksDir, "end-turn.cs"), script,
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Result<string> turn = await session.SendAsync("hello").ConfigureAwait(true);

    Assert.True(turn.IsSuccess, turn.Error?.Message);
    // The user's turn plus the hook-initiated turn: two model requests and two usage rows.
    Assert.Equal(2, session.Provider.ResponseBodies.Count);
    Assert.Equal(2, session.Usage.Count);
    Assert.Equal(["hello", "follow up"],
        session.Conversation.Messages.Where(m => m.Role == Role.User).Select(m => m.Content));
  }
}
