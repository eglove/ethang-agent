using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>In-loop context-window overflow recovery: when the provider call fails with
///     ContextWindowExceeded and no overflow recovery has run this turn, the loop runs a
///     FORCED prune (bypassing the utilization threshold) and re-sends the same request
///     ONCE. A second overflow, or a prune that cannot change anything, fails the turn.
///     Everything here uses fakes only — the domain never knows HTTP or OpenRouter exist.</summary>
public class AgentOverflowRecoveryTests
{
  private static readonly ModelConfig Config = ModelConfig.Create("test-model", 100, 0.5f, 1000).Value!;

  // Opaque to the domain: the message text is provider-wire detail the ACL attached.
  private static readonly DomainError Overflow = new("ContextWindowExceeded",
      "This model's maximum context length is 131072 tokens. However, you requested 150000 tokens.");

  /// <summary>Fails with ContextWindowExceeded on the 1-based call window
  ///     [failStart, failStart + failCount), then answers successfully; records every
  ///     request's message count. failStart null never fails.</summary>
  private sealed class OverflowThenOkProvider(int? failStart = null, int failCount = 1) : IModelProvider
  {
    private int _calls;
    public System.Collections.ObjectModel.Collection<int> RequestMessageCounts { get; } = [];

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request, CancellationToken ct = default)
    {
      _calls++;
      RequestMessageCounts.Add(request.Messages.Count);
      return Task.FromResult(failStart is { } start && _calls >= start && _calls < start + failCount
          ? Result.Failure<ModelResponse>(Overflow)
          : Result.Success(new ModelResponse("done", [])));
    }
  }

  /// <summary>Overflow on every call — drives the retry-also-overflows path.</summary>
  private sealed class AlwaysOverflowProvider : IModelProvider
  {
    public int Calls { get; private set; }

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request, CancellationToken ct = default)
    {
      Calls++;
      return Task.FromResult(Result.Failure<ModelResponse>(Overflow));
    }
  }

  /// <summary>Ten exchange groups of 500 characters behind the protected head: against the
  ///     1,000-token window (4,000-character budget, 40% target) the pruner keeps the last
  ///     four groups and evicts the rest, so a forced recovery has something to remove.</summary>
  private static Conversation Evictable()
  {
    Conversation conversation = new();
    conversation.Seed([new Message(Role.User, "task", DateTimeOffset.UtcNow)]);
    for (int i = 0; i < 10; i++)
    {
      conversation.Seed(
      [
          new Message(Role.User, new string((char)('a' + i), 400), DateTimeOffset.UtcNow),
          new Message(Role.Assistant, new string((char)('a' + i), 100), DateTimeOffset.UtcNow),
      ]);
    }

    return conversation;
  }

  [Fact]
  public async Task Overflow_PrunesOnce_AndRetriesOnce_Succeeds()
  {
    OverflowThenOkProvider provider = new(failStart: 1);
    Conversation conversation = Evictable();
    int before = conversation.Messages.Count;
    Agent agent = new(provider, conversation, Config, new ToolRegistry([]));

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess, result.Error?.Code + " " + result.Error?.Message);
    Assert.Equal(2, provider.RequestMessageCounts.Count); // exactly one retry
    Assert.True(provider.RequestMessageCounts[1] < provider.RequestMessageCounts[0]);
    Assert.True(conversation.Messages.Count < before); // the conversation really shrank
    Assert.DoesNotContain(conversation.Messages,
        m => m.Content.Contains(Agent.TurnFailedPrefix, StringComparison.Ordinal));
    // The recovery states what it did in one line, so the model reads a history it knows
    // lost its middle rather than one it has no record of losing.
    _ = Assert.Single(conversation.Messages, m => m.Content.StartsWith(Agent.PruneNoticePrefix,
        StringComparison.Ordinal));
  }

  [Fact]
  public async Task OverflowRetry_AlsoOverflows_TurnFailsWithOriginalError()
  {
    AlwaysOverflowProvider provider = new();
    Conversation conversation = Evictable();
    Agent agent = new(provider, conversation, Config, new ToolRegistry([]));

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal("ContextWindowExceeded", result.Error.Code);
    Assert.Equal(2, provider.Calls); // one retry, no more
    // The recovery pruned once and said so; the SECOND overflow is the turn's failure.
    _ = Assert.Single(conversation.Messages, m => m.Content.StartsWith(Agent.PruneNoticePrefix,
        StringComparison.Ordinal));
    Message failure = agent.Conversation.Messages[^1];
    Assert.Equal(Role.System, failure.Role);
    Assert.StartsWith(Agent.TurnFailedPrefix, failure.Content, StringComparison.Ordinal);
    Assert.Contains("Error [ContextWindowExceeded]:", failure.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Overflow_PruneImpossible_TurnFailsWithoutRetry()
  {
    // One user message and one assistant reply: nothing sits outside the kept tail, so the
    // forced prune cannot change anything and the turn ends on the prune's own code.
    OverflowThenOkProvider provider = new(failStart: 1);
    Conversation conversation = new();
    conversation.AddUserMessage(new string('x', 8000));
    Agent agent = new(provider, conversation, Config, new ToolRegistry([]));

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    // The prune failure is the actionable cause: both the returned error and the
    // transcript line carry ITS code, never the overflow that triggered recovery.
    Assert.Equal("PruneImpossible", result.Error.Code);
    _ = Assert.Single(provider.RequestMessageCounts); // no retry
    Message failure = Assert.Single(agent.Conversation.Messages, m => m.Role is Role.System);
    Assert.StartsWith(Agent.TurnFailedPrefix, failure.Content, StringComparison.Ordinal);
    Assert.Contains("Error [PruneImpossible]:", failure.Content, StringComparison.Ordinal);
    Assert.Contains("Error [ContextWindowExceeded]:", failure.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Overflow_UnresolvedWindow_TurnFailsWithoutRetry()
  {
    // A serving model whose window is not yet catalog-resolved cannot plan a prune:
    // re-sending would fail identically, so recovery refuses with its own code.
    ModelConfig unresolved = ModelConfig.Create("test-model", 100, 0.5f, null).Value!;
    AlwaysOverflowProvider provider = new();
    Conversation conversation = Evictable();
    Agent agent = new(provider, conversation, unresolved, new ToolRegistry([]));

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal("PruneUnavailable", result.Error.Code);
    Assert.Contains("maximum context length", result.Error.Message, StringComparison.Ordinal);
    Assert.Equal(1, provider.Calls); // nothing to prune against: no retry
  }

  [Fact]
  public async Task NoOverflow_BehaviorUnchanged_NoForcedPrune()
  {
    OverflowThenOkProvider provider = new(); // never fails
    Conversation conversation = Evictable();
    int before = conversation.Messages.Count;
    Agent agent = new(provider, conversation, Config, new ToolRegistry([]));

    Result<string> result = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    _ = Assert.Single(provider.RequestMessageCounts);
    Assert.Equal(before + 2, conversation.Messages.Count); // the answer, and nothing removed
  }
}
