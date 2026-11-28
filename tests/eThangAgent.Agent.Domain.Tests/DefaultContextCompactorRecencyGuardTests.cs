using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>Tail compression never touches a result in the exchange group the model has
///     just been handed: replacing it with a relocation marker would take away the answer
///     to the call it made, before it ever read it.</summary>
public class DefaultContextCompactorRecencyGuardTests
{
  private static readonly ModelConfig Serving = ModelConfig.Create("serving", 1000, 0.5f, 1000).Value!;

  // Window 1000 -> budget 4000 chars, Small policy 40% target = 1600, 5% threshold = 200.
  private const int Window = 1000;
  private const double TargetPercent = 40.0;

  private sealed class RecordingFactory : IModelProviderFactory
  {
    public ScriptedProvider Provider { get; } = new();

    public IModelProvider Create(ModelConfig config) => Provider;
  }

  private sealed class ScriptedProvider : IModelProvider
  {
    public ModelRequest? LastRequest { get; private set; }

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request, CancellationToken ct = default)
    {
      LastRequest = request;
      return Task.FromResult(Result.Success(new ModelResponse("summary text", [])));
    }

    public Task<Result<ModelResponse>> SendStreamingAsync(ModelConfig config, ModelRequest request,
        Action<string>? onContentDelta = null, Action<string>? onReasoningDelta = null, CancellationToken ct = default)
        => SendAsync(config, request, ct);
  }

  /// <summary>Three exchange groups of one oversized result each: the newest result is the
  ///     one the model has just received, and the two older ones are compressible.</summary>
  private static Conversation ThreeGroups()
  {
    Conversation conversation = new();
    conversation.AddUserMessage("task");
    for (int i = 0; i < 3; i++)
    {
      conversation.AddUserMessage($"kept user {i}");
      conversation.AddAssistantMessage("", [new ToolCall($"c{i}", "read", "{}")]);
      conversation.AddToolResult($"c{i}", new string('r', 800));
    }

    return conversation;
  }

  private static bool Compressed(Message message) =>
      message.Content.StartsWith(ToolResultMarker.Prefix, StringComparison.Ordinal);

  [Fact]
  public void CompressTail_LeavesTheMostRecentGroupsResultUntouched()
  {
    Conversation conversation = ThreeGroups();
    ContextEvictionPlan plan = new(ProtectedCount: 0, EvictCount: 0, KeptCount: conversation.Messages.Count);

    DefaultContextCompactor.TailCompression compression = DefaultContextCompactor.CompressTail(
        conversation.Messages, plan, Window, TargetPercent);

    Assert.False(Compressed(compression.Kept[9]));
    Assert.Equal(new string('r', 800), compression.Kept[9].Content);
    Assert.Equal("c2", compression.Kept[9].ToolCallId);
  }

  [Fact]
  public void CompressTail_StillCompressesOlderOversizedResultsOldestFirst()
  {
    Conversation conversation = ThreeGroups();
    ContextEvictionPlan plan = new(ProtectedCount: 0, EvictCount: 0, KeptCount: conversation.Messages.Count);

    DefaultContextCompactor.TailCompression compression = DefaultContextCompactor.CompressTail(
        conversation.Messages, plan, Window, TargetPercent);

    Assert.True(Compressed(compression.Kept[3]));
    Assert.True(Compressed(compression.Kept[6]));
    Assert.Equal("c0", compression.Kept[3].ToolCallId);
    Assert.Equal("c1", compression.Kept[6].ToolCallId);
  }

  [Fact]
  public async Task CompactAsync_NewestResultOnly_IsNotCompressedAndTheFallbackSaysWhy()
  {
    // The newest group carries the only oversized result: nothing is compressible, so the
    // deep clean fails and names the just-received result instead of relocating it.
    Conversation conversation = new();
    conversation.AddUserMessage("task");
    for (int i = 0; i < 3; i++)
    {
      conversation.AddUserMessage($"kept user {i}");
      conversation.AddAssistantMessage(new string('a', 1000));
    }

    conversation.AddAssistantMessage("", [new ToolCall("c9", "read", "{}")]);
    conversation.AddToolResult("c9", new string('r', 800));

    RecordingFactory factory = new();
    DefaultContextCompactor compactor = new(factory, () => null);

    Result<CompactionOutcome> outcome = await compactor.CompactAsync(
        conversation, Serving, TestContext.Current.CancellationToken);

    Assert.False(outcome.IsSuccess);
    Assert.Equal("CompactionImpossible", outcome.Error.Code);
    Assert.Contains("most recent exchange", outcome.Error.Message, StringComparison.Ordinal);
    Assert.Contains("has not read it yet", outcome.Error.Message, StringComparison.Ordinal);
    Assert.Equal(new string('r', 800), conversation.Messages[^1].Content);
  }

  [Fact]
  public async Task CompactAsync_OversizedOldAndCurrent_CompressesOnlyTheOldOne()
  {
    Conversation conversation = new();
    conversation.AddUserMessage("task");
    conversation.AddUserMessage("kept user 0");
    conversation.AddAssistantMessage("", [new ToolCall("c0", "read", "{}")]);
    conversation.AddToolResult("c0", new string('r', 800));
    conversation.AddUserMessage("kept user 1");
    conversation.AddAssistantMessage(new string('a', 1000));
    conversation.AddUserMessage("kept user 2");
    conversation.AddAssistantMessage(new string('a', 1000));
    conversation.AddAssistantMessage("", [new ToolCall("c9", "read", "{}")]);
    conversation.AddToolResult("c9", new string('q', 800));

    RecordingFactory factory = new();
    DefaultContextCompactor compactor = new(factory, () => null);

    Result<CompactionOutcome> outcome = await compactor.CompactAsync(
        conversation, Serving, TestContext.Current.CancellationToken);

    Assert.True(outcome.IsSuccess, outcome.Error?.Code + ": " + outcome.Error?.Message);
    Assert.Equal(0, outcome.Value.MessagesEvicted);
    IReadOnlyList<Message> after = conversation.Messages;
    Assert.True(Compressed(after.First(m => m.ToolCallId == "c0")));
    Assert.Equal(new string('q', 800), after.First(m => m.ToolCallId == "c9").Content);
  }

  [Fact]
  public async Task CompactAsync_NoOversizedResults_FailsExactlyAsBefore()
  {
    Conversation conversation = new();
    conversation.AddUserMessage("task");
    for (int i = 0; i < 3; i++)
    {
      conversation.AddUserMessage(new string('u', 1000));
      conversation.AddAssistantMessage(new string('a', 1000));
    }

    RecordingFactory factory = new();
    DefaultContextCompactor compactor = new(factory, () => null);

    Result<CompactionOutcome> outcome = await compactor.CompactAsync(
        conversation, Serving, TestContext.Current.CancellationToken);

    Assert.False(outcome.IsSuccess);
    Assert.Equal("CompactionImpossible", outcome.Error.Code);
    Assert.Equal("Nothing outside the kept tail to evict.", outcome.Error.Message);
    Assert.Equal(7, conversation.Messages.Count);
  }

  [Fact]
  public void LastGroupStart_IsTheStartOfTheGroupTheConversationIsIn()
  {
    Conversation three = ThreeGroups();
    Assert.Equal(7, ContextEvictionPolicy.LastGroupStart(three.Messages));

    // One user message: the protected head consumes it, so the whole remainder is one
    // group and the guard protects all of it - the policy's own grouping, not a guess.
    Conversation single = new();
    single.AddUserMessage("task");
    single.AddAssistantMessage("", [new ToolCall("c0", "read", "{}")]);
    single.AddToolResult("c0", new string('r', 800));
    Assert.Equal(1, ContextEvictionPolicy.LastGroupStart(single.Messages));

    Assert.Equal(0, ContextEvictionPolicy.LastGroupStart([]));
  }
}
