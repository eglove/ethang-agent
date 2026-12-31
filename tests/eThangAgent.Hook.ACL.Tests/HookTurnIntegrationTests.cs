using eThangAgent.Agent.Application;
using eThangAgent.CapabilityDomain;
using eThangAgent.ConversationDomain;
using eThangAgent.HookDomain;
using eThangAgent.ModelDomain;
using eThangAgent.Roslyn.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;
using Ag = eThangAgent.AgentDomain.Agent;

namespace eThangAgent.Hook.ACL.Tests;

/// <summary>Integration: a real hook script on a real exec engine, held by the real turn handler,
///     driving a real agent over a real conversation. Nothing is faked except the model provider.</summary>
public class HookTurnIntegrationTests
{
  [Fact]
  public async Task EndTurnHook_StartsASecondTurn_AndTheConversationHoldsOneCopyOfEachUserMessage()
  {
    string temp = TestTempRoot.CreateDirectory("hook-integration").FullName;
    string hooksDir = Path.Combine(temp, HookConvention.RelativeDirectory);
    _ = Directory.CreateDirectory(hooksDir);
    CancellationToken ct = TestContext.Current.CancellationToken;
    string script =
        "string marker = ResolvePath(\".hook-fired\"); " +
        "if (!File.Exists(marker)) { File.WriteAllText(marker, \"1\"); Hook.User(\"again\"); }";
    await File.WriteAllTextAsync(Path.Combine(hooksDir, "end-turn.cs"), script, ct).ConfigureAwait(true);

    ICapabilityRegistry registry = CapabilityRegistry.Create([]);
    CSharpScriptExecEngine engine = new(() => registry, () => temp, null);
    Conversation conversation = new();
    HookScriptRunner runner = new(engine, new HookScriptLocator(temp), conversation);
    StubProvider provider = new();
    Ag agent = new(provider, conversation, ModelConfig.Create("m", 100, 0.5f, 8192).Value!,
        new ToolRegistry([]));
    SendMessageCommandHandler handler = new(agent, conversation, hookRunner: runner);

    Result<string> result = await handler.Handle(new SendMessageCommand("first"), ct: ct);

    Assert.True(result.IsSuccess, result.Error?.Message);
    Assert.Equal(2, provider.Calls);
    Assert.Equal(["first", "again"],
        conversation.Messages.Where(m => m.Role == Role.User).Select(m => m.Content));
    Message again = Assert.Single(conversation.Messages, m => m.Content == "again");
    Assert.True(again.UserMessageId is not null);
  }

  private sealed class StubProvider : IModelProvider
  {
    public int Calls { get; private set; }

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request,
        CancellationToken ct = default)
    {
      Calls++;
      return Task.FromResult(Result.Success(new ModelResponse("response", [])));
    }
  }
}
