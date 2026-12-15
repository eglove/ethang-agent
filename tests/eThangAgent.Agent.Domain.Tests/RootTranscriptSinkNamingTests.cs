using eThangAgent.ConversationDomain;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>The root session takes its name from the first user message it persists: the
///     Sessions dialog lists sessions by that name, so two sessions of one provider are told
///     apart by what the user asked for. The write happens once and only onto a record that
///     carries no title, so a resumed session keeps the name its first prompt gave it.</summary>
public class RootTranscriptSinkNamingTests
{
  private static readonly DateTimeOffset Now = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

  [Fact]
  public async Task TheOpeningUserMessage_Names_The_Session()
  {
    (FakeAgentStore store, RootTranscriptSink sink) = await BuildAsync().ConfigureAwait(true);
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using RootTranscriptSink owned = sink;
#pragma warning restore CA2007

    await sink.AppendAsync(new Message(Role.User, "Fix the flaky resume test\nplease", Now)).ConfigureAwait(true);

    AgentRecord named = Assert.Single(store.Updated);
    Assert.Equal("Fix the flaky resume test", named.Title);
  }

  [Fact]
  public async Task ALaterUserMessage_Never_Renames_The_Session()
  {
    (FakeAgentStore store, RootTranscriptSink sink) = await BuildAsync().ConfigureAwait(true);
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using RootTranscriptSink owned = sink;
#pragma warning restore CA2007

    await sink.AppendAsync(new Message(Role.User, "first prompt", Now)).ConfigureAwait(true);
    await sink.AppendAsync(new Message(Role.User, "second prompt", Now)).ConfigureAwait(true);

    AgentRecord named = Assert.Single(store.Updated);
    Assert.Equal("first prompt", named.Title);
  }

  [Fact]
  public async Task AMessageThatIsNotTheUser_Never_Names_The_Session()
  {
    (FakeAgentStore store, RootTranscriptSink sink) = await BuildAsync().ConfigureAwait(true);
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using RootTranscriptSink owned = sink;
#pragma warning restore CA2007

    await sink.AppendAsync(new Message(Role.Assistant, "hello", Now)).ConfigureAwait(true);

    Assert.Empty(store.Updated);
  }

  [Fact]
  public async Task AUserMessageWithNoText_Leaves_TheNextOne_ToName_The_Session()
  {
    (FakeAgentStore store, RootTranscriptSink sink) = await BuildAsync().ConfigureAwait(true);
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using RootTranscriptSink owned = sink;
#pragma warning restore CA2007

    await sink.AppendAsync(new Message(Role.User, "   ", Now)).ConfigureAwait(true);
    Assert.Empty(store.Updated);

    await sink.AppendAsync(new Message(Role.User, "name it after me", Now)).ConfigureAwait(true);

    AgentRecord named = Assert.Single(store.Updated);
    Assert.Equal("name it after me", named.Title);
  }

  private static async Task<(FakeAgentStore Store, RootTranscriptSink Sink)> BuildAsync()
  {
    FakeAgentStore store = new();
    AgentId rootId = AgentId.NewId();
    _ = await store.SaveAsync(AgentRecord.Root(rootId, Now, @"C:\work\demo", "openrouter"),
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    return (store, new RootTranscriptSink(store, new Conversation(), () => rootId));
  }
}
