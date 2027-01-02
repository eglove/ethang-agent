using eThangAgent.AgentDomain;
using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;
using Microsoft.Data.Sqlite;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>The reasoning loop guard over the real SQLite session store: the line the guard states
///     when a model's reasoning keeps returning to one sentence reaches the persisted transcript
///     through the store boundary and names that sentence, and the loop-guard stop line is
///     persisted when the turn's nudge budget is spent.</summary>
public sealed class ReasoningLoopTranscriptPersistenceTests : IDisposable
{
  private static readonly string[] CycleItems =
  [
    "Wait, I should check if ReportUsage is called for every error. Yes, it's called for every error because SendOnceAsync calls ReportUsage for errors too. So the statusline will update after every error. This is correct.\nI'll do it.\n",
    "Wait, I should check if ReportUsage is called for every success. Yes, it's called for every success because SendOnceAsync calls ReportUsage for successes too. So the statusline will update after every success. This is correct.\nI'll do it.\n",
    "Wait, I should check if ReportUsage is called for every content delta. No, it's not called for content deltas because SendOnceAsync returns early. This is correct.\nI'll do it.\n",
    "Wait, I should check if ReportUsage is called for every reasoning delta. No, it's not called for reasoning deltas because SendOnceAsync returns early. This is correct.\nI'll do it.\n",
  ];

  private static readonly string LoopText =
      string.Concat(Enumerable.Repeat(string.Concat(CycleItems), 4));

  private readonly List<string> _paths = [];

  public void Dispose()
  {
    SqliteConnection.ClearAllPools();
    foreach (string path in _paths)
    {
      // Named decision (CA1031): temp-db cleanup is best effort.
#pragma warning disable CA1031, S108 // Do not catch general exception types
      try
      {
        File.Delete(path);
      }
      catch
      {
      }
#pragma warning restore CA1031, S108
    }

    GC.SuppressFinalize(this);
  }

  private static ModelConfig Config => ModelConfig.Create("test-model", 100, 0.5f, 8192).Value!;

  private sealed record Attempt(
      Func<Action<string>?, Action<string>?, CancellationToken, Result<ModelResponse>> Run);

  /// <summary>Replays one scripted attempt per provider call.</summary>
  private sealed class ScriptedProvider(params Attempt[] attempts) : IModelProvider
  {
    private readonly Queue<Attempt> _attempts = new(attempts);

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request,
        CancellationToken ct = default)
        => throw new NotSupportedException("the agent loop must use SendStreamingAsync.");

    public Task<Result<ModelResponse>> SendStreamingAsync(ModelConfig config, ModelRequest request,
        Action<string>? onContentDelta = null, Action<string>? onReasoningDelta = null,
        CancellationToken ct = default)
        => Task.FromResult(_attempts.Dequeue().Run(onContentDelta, onReasoningDelta, ct));
  }

  /// <summary>Streams the looping reasoning in chunks; an attempt that honors cancellation returns
  ///     the provider's timeout failure once the guard cancelled its token.</summary>
  private static Attempt Looping(bool honorCancellation) => new((_, onReasoningDelta, ct) =>
  {
    for (int i = 0; i < LoopText.Length; i += 100)
    {
      onReasoningDelta?.Invoke(LoopText[i..Math.Min(i + 100, LoopText.Length)]);
      if (honorCancellation && ct.IsCancellationRequested)
      {
        return Result.Failure<ModelResponse>(new DomainError("ProviderTimeout", "Request timed out."));
      }
    }

    return Result.Success(new ModelResponse("looped but finished", []));
  });

  private static Attempt Answering(string answer) => new((_, _, _) =>
      Result.Success(new ModelResponse(answer, [])));

  private static Agent Build(AgentId id, IModelProvider provider, Conversation conversation,
      RootTranscriptSink sink)
      => new(provider, conversation, Config, new ToolRegistry([]),
          new AgentOptions { Id = id, TranscriptSink = sink });

  private async Task<(SqliteAgentStore Store, AgentId Id)> SeededStoreAsync()
  {
    string path = TemplateDatabase.Copy();
    _paths.Add(path);
    SqliteAgentStore store = new(new AppDatabase(path));
    AgentId id = AgentId.NewId();
    AgentRecord record = new(id, AgentStatus.Running, null, "test-model", null, "go",
        DateTimeOffset.UtcNow, null, null, "workspace", "openrouter");
    Result<string> saved = await store.SaveAsync(record, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(saved.IsSuccess, saved.Error?.Message);
    return (store, id);
  }

  [Fact]
  public async Task TheLoopGuardNudge_ReachesThePersistedTranscript_NamingTheLineThatRecurred()
  {
    (SqliteAgentStore store, AgentId id) = await SeededStoreAsync().ConfigureAwait(true);
    Conversation conversation = new();
    RootTranscriptSink sink = new(store, conversation, () => id);
    Agent agent = Build(id, new ScriptedProvider(Looping(honorCancellation: true), Answering("done")),
        conversation, sink);

    Result<string> result = await agent.SendMessage("go",
        new TurnCallbacks(OnReasoningDelta: _ => { }),
        ct: TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(result.IsSuccess, result.Error?.Message);
    await sink.FlushAsync().ConfigureAwait(true);
    Result<IReadOnlyList<Message>> transcript = await store.GetTranscriptAsync(id,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(transcript.IsSuccess, transcript.Error?.Message);
    Assert.Contains(transcript.Value, message => message.Role is Role.System
        && message.Content.StartsWith(Agent.ReasoningLoopNudge, StringComparison.Ordinal)
        && message.Content.Contains("ReportUsage", StringComparison.Ordinal));
  }

  [Fact]
  public async Task TheLoopGuardStopLine_IsPersisted_WhenTheNudgeBudgetIsSpent()
  {
    (SqliteAgentStore store, AgentId id) = await SeededStoreAsync().ConfigureAwait(true);
    Conversation conversation = new();
    RootTranscriptSink sink = new(store, conversation, () => id);
    Agent agent = Build(id, new ScriptedProvider(
        Looping(honorCancellation: true),
        Looping(honorCancellation: true),
        Looping(honorCancellation: true),
        Answering("never reached")), conversation, sink);

    Result<string> result = await agent.SendMessage("go",
        new TurnCallbacks(OnReasoningDelta: _ => { }),
        ct: TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.False(result.IsSuccess);
    Assert.Equal(Agent.ReasoningLoopStopCode, result.Error.Code);
    await sink.FlushAsync().ConfigureAwait(true);
    Result<IReadOnlyList<Message>> transcript = await store.GetTranscriptAsync(id,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(transcript.IsSuccess, transcript.Error?.Message);
    Assert.Contains(transcript.Value,
        message => message.Role is Role.System && message.Content == Agent.ReasoningLoopStopLine);
  }
}
