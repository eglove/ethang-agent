using eThangAgent.AgentDomain;
using eThangAgent.ConversationDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>The provider's reasoning item persists inside agent_messages.meta_json - no schema
///     migration. A resumed session must echo the same item the original turn received, so the
///     round trip has to be exact: a re-serialized or truncated item is a different request.</summary>
public sealed class SqliteAgentStoreReasoningItemTests : IDisposable
{
  private const string Item =
                           /*lang=json,strict*/
                           "{\"id\":\"rs_1\",\"type\":\"reasoning\",\"summary\":[],\"encrypted_content\":\"gAAAA-verbatim\"}";

  private readonly string _dbPath = TemplateDatabase.Copy();
  private readonly SqliteAgentStore _store;

  public SqliteAgentStoreReasoningItemTests()
      => _store = new SqliteAgentStore(new AppDatabase(_dbPath));

  public void Dispose()
  {
    GC.SuppressFinalize(this);
    // Named decision (CA1031): temp-db cleanup is best effort.
#pragma warning disable CA1031, S108 // Do not catch general exception types
    try
    {
      File.Delete(_dbPath);
    }
    catch { }
#pragma warning restore CA1031, S108
  }

  private async Task<AgentId> SavedAgentAsync()
  {
    AgentId id = AgentId.NewId();
    _ = await _store.SaveAsync(AgentRecord.Started(id, "provider/model", null, "task",
        new DateTimeOffset(2026, 8, 21, 10, 0, 0, TimeSpan.Zero)),
        ct: TestContext.Current.CancellationToken).ConfigureAwait(true);
    return id;
  }

  [Fact]
  public async Task AppendAndGetTranscript_RoundTripsTheReasoningItemVerbatim()
  {
    AgentId id = await SavedAgentAsync();
    Message assistant = new(Role.Assistant, "391",
        new DateTimeOffset(2026, 8, 21, 10, 0, 1, TimeSpan.Zero),
        [new ToolCall("call_1", "get_weather", "{}")],
        ReasoningJson: Item);
    _ = await _store.AppendMessageAsync(id, assistant, ct: TestContext.Current.CancellationToken);

    Result<IReadOnlyList<Message>> transcript =
        await _store.GetTranscriptAsync(id, ct: TestContext.Current.CancellationToken);

    Assert.True(transcript.IsSuccess);
    Assert.Equal(Item, transcript.Value[0].ReasoningJson);
  }

  [Fact]
  public async Task AppendAndGetTranscript_MessageWithoutReasoning_ReadsBackNull()
  {
    AgentId id = await SavedAgentAsync();
    Message assistant = new(Role.Assistant, "plain",
        new DateTimeOffset(2026, 8, 21, 10, 0, 1, TimeSpan.Zero));
    _ = await _store.AppendMessageAsync(id, assistant, ct: TestContext.Current.CancellationToken);

    Result<IReadOnlyList<Message>> transcript =
        await _store.GetTranscriptAsync(id, ct: TestContext.Current.CancellationToken);

    Assert.True(transcript.IsSuccess);
    Assert.Null(transcript.Value[0].ReasoningJson);
  }
}
