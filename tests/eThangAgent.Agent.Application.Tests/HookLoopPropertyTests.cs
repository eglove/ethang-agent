using System.Globalization;
using CsCheck;
using eThangAgent.ConversationDomain;
using eThangAgent.HookDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using Ag = eThangAgent.AgentDomain.Agent;

namespace eThangAgent.Agent.Application.Tests;

/// <summary>Property tests for the hook turn loop: whatever number of user messages an end-turn
///     hook posts, the handler runs at most ten hook-initiated turns beyond the user's turn.</summary>
[Trait("Category", "Property")]
public class HookLoopPropertyTests
{
  [Fact]
  public void HookInitiatedTurns_NeverExceedTheCap()
  {
    Gen.Int[0, 25].Sample(posts =>
    {
      Conversation conversation = new();
      CountingProvider provider = new();
      Ag agent = new(provider, conversation,
          ModelConfig.Create("m", 100, 0.5f, 8192).Value!, new ToolRegistry([]));
      int remaining = posts;
      FakeHookRunner runner = new(() =>
      {
        if (remaining-- <= 0)
        {
          return HookRunOutcome.Empty;
        }
        Guid id = Guid.NewGuid();
        HookMessage message = HookMessage.User("again", id);
        conversation.AddUserMessage("again",
            userMessageId: id.ToString("D", CultureInfo.InvariantCulture));
        return new HookRunOutcome([message], []);
      });
      SendMessageCommandHandler handler = new(agent, conversation, hookRunner: runner);

      Result<string> result = Run(handler);

      Assert.True(result.IsSuccess);
      Assert.Equal(1 + Math.Min(posts, 10), provider.Calls);
    }, iter: 8);
  }

  private static Result<string> Run(SendMessageCommandHandler handler) =>
      handler.Handle(new SendMessageCommand("start"),
          ct: TestContext.Current.CancellationToken).GetAwaiter().GetResult();

  private sealed class FakeHookRunner(Func<HookRunOutcome> answer) : IHookRunner
  {
    public Task<Result<HookRunOutcome>> RunAsync(HookPoint point, HookTurn turn,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success(point == HookPoint.EndTurn ? answer() : HookRunOutcome.Empty));
  }

  private sealed class CountingProvider : IModelProvider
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
