using System.Globalization;
using eThangAgent.ConversationDomain;
using eThangAgent.HookDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using Ag = eThangAgent.AgentDomain.Agent;

namespace eThangAgent.Agent.Application.Tests;

public class HookTurnFlowTests
{
  private static Ag NewAgent(IModelProvider provider, Conversation conversation) =>
      new(provider, conversation, ModelConfig.Create("m", 100, 0.5f, 8192).Value!, new ToolRegistry([]));

  [Fact]
  public async Task EndTurnHook_PostingUserMessage_RunsAnotherTurn_AndOneCopyInConversation()
  {
    Conversation conversation = new();
    CountingProvider provider = new();
    Ag agent = NewAgent(provider, conversation);
    FakeHookRunner runner = new();
    int posted = 0;
    runner.On(HookPoint.EndTurn, _ =>
    {
      if (posted++ > 0)
      {
        return HookRunOutcome.Empty;
      }
      Guid id = Guid.NewGuid();
      HookMessage message = HookMessage.User("again", id);
      conversation.AddUserMessage("again", userMessageId: id.ToString("D", CultureInfo.InvariantCulture));
      return new HookRunOutcome([message], []);
    });
    SendMessageCommandHandler handler = new(agent, conversation, hookRunner: runner);

    Result<string> result = await handler.Handle(new SendMessageCommand("first"),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal(2, provider.Calls);
    Assert.Equal(2, conversation.Messages.Count(m => m.Role == Role.User));
    Assert.Equal(["first", "again"], conversation.Messages.Where(m => m.Role == Role.User).Select(m => m.Content));
  }

  [Fact]
  public async Task EndTurnHook_ThatAlwaysPosts_StopsAtTheCap()
  {
    Conversation conversation = new();
    CountingProvider provider = new();
    Ag agent = NewAgent(provider, conversation);
    FakeHookRunner runner = new();
    runner.On(HookPoint.EndTurn, _ =>
    {
      Guid id = Guid.NewGuid();
      HookMessage message = HookMessage.User("forever", id);
      conversation.AddUserMessage("forever", userMessageId: id.ToString("D", CultureInfo.InvariantCulture));
      return new HookRunOutcome([message], []);
    });
    SendMessageCommandHandler handler = new(agent, conversation, hookRunner: runner);

    Result<string> result = await handler.Handle(new SendMessageCommand("start"),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    // One user-requested turn plus ten hook-initiated turns.
    Assert.Equal(11, provider.Calls);
  }

  [Fact]
  public async Task FailedTurn_RunsEndTurnAndTurnFailedHooks_WithFailureOutcome()
  {
    Conversation conversation = new();
    FailingProvider provider = new();
    Ag agent = NewAgent(provider, conversation);
    FakeHookRunner runner = new();
    SendMessageCommandHandler handler = new(agent, conversation, hookRunner: runner);

    Result<string> result = await handler.Handle(new SendMessageCommand("hello"),
        ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Contains(runner.Calls, c => c.Point == "end-turn" && c.Turn.Outcome == "failure");
    Assert.Contains(runner.Calls, c => c.Point == "turn-failed" && c.Turn.Outcome == "failure");
  }

  [Fact]
  public async Task TurnFailedHook_PostingUserMessage_ContinuesTheSession()
  {
    Conversation conversation = new();
    FailingOnceProvider provider = new();
    Ag agent = NewAgent(provider, conversation);
    FakeHookRunner runner = new();
    runner.On(HookPoint.TurnFailed, _ =>
    {
      Guid id = Guid.NewGuid();
      HookMessage message = HookMessage.User("retry", id);
      conversation.AddUserMessage("retry", userMessageId: id.ToString("D", CultureInfo.InvariantCulture));
      return new HookRunOutcome([message], []);
    });
    SendMessageCommandHandler handler = new(agent, conversation, hookRunner: runner);

    Result<string> result = await handler.Handle(new SendMessageCommand("hello"),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal(2, provider.Calls);
  }

  [Fact]
  public async Task StartTurnHook_RunsBeforeFirstModelCall_AndSystemPostIsVisible()
  {
    Conversation conversation = new();
    CountingProvider provider = new();
    Ag agent = NewAgent(provider, conversation);
    FakeHookRunner runner = new();
    runner.On(HookPoint.StartTurn, _ =>
    {
      HookMessage message = HookMessage.System("pre-turn note");
      conversation.AddSystemMessage("pre-turn note");
      return new HookRunOutcome([message], []);
    });
    SendMessageCommandHandler handler = new(agent, conversation, hookRunner: runner);

    Result<string> result = await handler.Handle(new SendMessageCommand("hello"),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Equal("start-turn", runner.Calls[0].Point);
    Assert.Contains(provider.FirstRequest!.Messages, m => m.Role == Role.System && m.Content == "pre-turn note");
  }

  [Fact]
  public async Task HookNotices_SurfaceThroughOnNotice()
  {
    Conversation conversation = new();
    CountingProvider provider = new();
    Ag agent = NewAgent(provider, conversation);
    FakeHookRunner runner = new();
    runner.On(HookPoint.EndTurn, _ => new HookRunOutcome([], ["unknown hook point 'typo'."]));
    SendMessageCommandHandler handler = new(agent, conversation, hookRunner: runner);
    List<string> notices = [];

    Result<string> result = await handler.Handle(new SendMessageCommand("hello"),
        onNotice: notices.Add, ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Contains("unknown hook point 'typo'.", notices);
  }

  private sealed class FakeHookRunner : IHookRunner
  {
    private readonly Dictionary<string, Func<HookTurn, HookRunOutcome>> _answers = [with(StringComparer.Ordinal)];

    public List<(string Point, HookTurn Turn)> Calls { get; } = [];

    public void On(HookPoint point, Func<HookTurn, HookRunOutcome> answer) => _answers[point.Name] = answer;

    public Task<Result<HookRunOutcome>> RunAsync(HookPoint point, HookTurn turn, CancellationToken ct = default)
    {
      Calls.Add((point.Name, turn));
      HookRunOutcome outcome = _answers.TryGetValue(point.Name, out Func<HookTurn, HookRunOutcome>? answer)
          ? answer(turn)
          : HookRunOutcome.Empty;
      return Task.FromResult(Result.Success(outcome));
    }
  }

  private sealed class CountingProvider : IModelProvider
  {
    public int Calls { get; private set; }

    public ModelRequest? FirstRequest { get; private set; }

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request, CancellationToken ct = default)
    {
      Calls++;
      FirstRequest ??= request;
      return Task.FromResult(Result.Success(new ModelResponse("response", [])));
    }
  }

  private sealed class FailingProvider : IModelProvider
  {
    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<ModelResponse>(new DomainError("FAIL", "bad")));
  }

  private sealed class FailingOnceProvider : IModelProvider
  {
    public int Calls { get; private set; }

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request, CancellationToken ct = default)
    {
      Calls++;
      return Calls == 1
          ? Task.FromResult(Result.Failure<ModelResponse>(new DomainError("FAIL", "bad")))
          : Task.FromResult(Result.Success(new ModelResponse("recovered", [])));
    }
  }
}
