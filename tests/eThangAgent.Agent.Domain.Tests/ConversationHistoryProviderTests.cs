using eThangAgent.ConversationDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>THE RUNTIME'S HISTORY IS THE HARNESS'S CONVERSATION. Every case drives a real
///     <see cref="ConversationHistoryProvider"/> through a real <see cref="ChatClientAgent"/> over a
///     scripted <see cref="IChatClient"/>, so what is asserted is the provider's own behaviour
///     inside the runtime's loop rather than a description of it.
///     <para>THE PROPERTY THIS FILE EXISTS FOR is the increment: the runtime asks the provider to
///     store after EACH model call inside a tool loop, so a turn interrupted on its third
///     iteration has its first two on disk. Each test reads the persisted count AS THE MODEL IS
///     CALLED, which is the only way to tell incremental persistence from a write at the end.
///     </para></summary>
public class ConversationHistoryProviderTests
{
  private const string ToolName = "probe";

  /// <summary>One scripted model call: the tool calls it requests, or the answer it gives.
  ///     </summary>
  private sealed record Reply(IReadOnlyList<string> CallIds, string? Answer);

  private static Reply CallsTool(params string[] callIds) => new(callIds, null);

  private static Reply Answers(string text) => new([], text);

  /// <summary>A model that answers from a script and records every request it was sent, so the
  ///     history the provider offered is observable per model call. It also records how many
  ///     messages had been persisted by the time each call was made, which is what proves the
  ///     store ran BETWEEN calls rather than after the last one.
  ///     </summary>
  private sealed class ScriptedChatClient(params Reply[] replies) : IChatClient
  {
    private int _next;

    public List<IReadOnlyList<ChatMessage>> Conversations { get; } = [];

    /// <summary>The persisted-message count observed at each model call, in order.</summary>
    public List<int> PersistedAtCall { get; } = [];

    /// <summary>Reads the persisted count as each model call is made.</summary>
    public Func<int>? PersistedCount { get; set; }

    public int Calls => Conversations.Count;

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
      Conversations.Add([.. messages]);
      PersistedAtCall.Add(PersistedCount?.Invoke() ?? 0);
      Reply reply = replies[Math.Min(_next++, replies.Length - 1)];
      ChatMessage message = reply.CallIds.Count > 0
          ? new ChatMessage(ChatRole.Assistant, [.. reply.CallIds.Select(callId =>
              (AIContent)new FunctionCallContent(callId, ToolName, new Dictionary<string, object?>()))])
          : new ChatMessage(ChatRole.Assistant, reply.Answer ?? string.Empty);
      return Task.FromResult(new ChatResponse(message));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("the agent runtime calls the non-streaming path here.");

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
      ArgumentNullException.ThrowIfNull(serviceType);
      return serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
    }

    public void Dispose()
    {
    }
  }

  /// <summary>A tool that answers with a fixed result, so a tool-using turn runs without a
  ///     registry behind it.</summary>
  private sealed class ProbeTool : ITool
  {
    public ToolDefinition Definition { get; } = new(ToolName, "probe description",
        [new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber,
            ToolTimeout.ParameterDescription)]);

    public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default) =>
        Task.FromResult(new ToolResult("tool output", false));
  }

  /// <summary>An image store that resolves nothing, so a stored reference part is the part the
  ///     provider cannot send.</summary>
  private sealed class MissingImageStore : IImageStore
  {
    public Task<Result<StoredImage>> PersistAsync(string mediaType, byte[] bytes, CancellationToken ct = default) =>
        throw new NotSupportedException("the provider never persists an image.");

    public Task<Result<StoredImage>> PersistBase64Async(string mediaType, string base64Data, CancellationToken ct = default) =>
        throw new NotSupportedException("the provider never persists an image.");

    public Task<Result<StoredImageContent>> ResolveAsync(string path, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure<StoredImageContent>(
            new DomainError("ImageNotFound", $"no image is stored at {path}.")));

    public Task<Result<int>> SweepAsync(IReadOnlySet<string> referencedPaths, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(0));
  }

  /// <summary>An image store that resolves a path to fixed bytes, so a reference part becomes
  ///     the data the model reads.</summary>
  private sealed class ResolvingImageStore(byte[] bytes) : IImageStore
  {
    public Task<Result<StoredImage>> PersistAsync(string mediaType, byte[] bytes, CancellationToken ct = default) =>
        throw new NotSupportedException("the provider never persists an image.");

    public Task<Result<StoredImage>> PersistBase64Async(string mediaType, string base64Data, CancellationToken ct = default) =>
        throw new NotSupportedException("the provider never persists an image.");

    public Task<Result<StoredImageContent>> ResolveAsync(string path, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(new StoredImageContent(ImagePayload.Png, bytes)));

    public Task<Result<int>> SweepAsync(IReadOnlySet<string> referencedPaths, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(0));
  }

  /// <summary>Runs one turn: the provider over <paramref name="conversation"/>, the scripted
  ///     model, and an invoker that records each tool result the way the harness does.
  ///     </summary>
  private static async Task RunTurnAsync(
      Conversation conversation, RecordingStore? store, IImageStore? images, ScriptedChatClient client)
  {
    client.PersistedCount = () => store?.Persisted.Count ?? 0;
    ConversationHistoryProvider history = new(conversation, store, AgentId.NewId(), images);
    AIAgent agent = ChatClientAgentFactory.Create(
        client, "probe-agent", [new ProbeTool()], providers: null,
        invoker: (context, ct) =>
        {
          conversation.AddToolResult(context.CallContent.CallId, "tool output");
          return new ValueTask<object?>("tool output");
        },
        history: history);
    _ = await agent.RunAsync([], session: null, cancellationToken: TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
  }

  /// <summary>A turn with three model calls stores three increments, and no message reaches the
  ///     conversation twice: the provider appends what the conversation does not already carry, so
  ///     the two writers - the harness recording a tool result and the provider recording a reply -
  ///     each own a disjoint part of the turn. This is the property issue #270 established:
  ///     persistence is per model call, not per turn.
  ///     </summary>
  [Fact]
  public async Task StoreChatHistoryAsync_ThreeModelCallTurn_StoresThreeIncrementsWithoutDuplicates()
  {
    Conversation conversation = new();
    conversation.AddUserMessage("hi");
    RecordingStore store = new();
    using ScriptedChatClient client = new(
        CallsTool("call_1"), CallsTool("call_2"), Answers("done"));

    await RunTurnAsync(conversation, store, images: null, client);

    Assert.Equal(3, client.Calls);
    // Three increments, one per model call: each call's reply was stored before the next ran.
    Assert.Equal(3, store.Persisted.Count);
    Assert.All(store.Persisted, message => Assert.Equal(Role.Assistant, message.Role));
    // Nothing the provider stored is missing from the conversation, and nothing appears twice.
    Assert.All(store.Persisted, message => Assert.Contains(message, conversation.Messages));
    Assert.Equal(conversation.Messages.Count, conversation.Messages.Distinct().Count());
  }

  /// <summary>Each increment is persisted BEFORE the next model call runs: the count the model
  ///     observes rises on every call, so a turn interrupted on its third iteration has its
  ///     first two on disk. A provider that wrote only at the end would show zero on every call.
  ///     </summary>
  [Fact]
  public async Task StoreChatHistoryAsync_WithAStore_PersistsEachIncrementBeforeTheNextModelCall()
  {
    Conversation conversation = new();
    conversation.AddUserMessage("hi");
    RecordingStore store = new();
    using ScriptedChatClient client = new(
        CallsTool("call_1"), CallsTool("call_2"), Answers("done"));

    await RunTurnAsync(conversation, store, images: null, client);

    Assert.Equal(3, client.Calls);
    Assert.Equal(0, client.PersistedAtCall[0]);
    Assert.True(client.PersistedAtCall[1] > client.PersistedAtCall[0],
        "the first iteration's messages were on disk before the second call");
    Assert.True(client.PersistedAtCall[2] > client.PersistedAtCall[1],
        "the second iteration's messages were on disk before the third call");
  }

  /// <summary>A conversation already holding the turn's user message appends nothing for it, so
  ///     exactly one copy exists after the turn. The identity, never the text, is what makes a
  ///     resent turn idempotent.</summary>
  [Fact]
  public async Task StoreChatHistoryAsync_ResentUserMessage_AppendsNothingForIt()
  {
    Conversation conversation = new();
    conversation.AddUserMessage("hi", userMessageId: "u1");
    RecordingStore store = new();
    using ScriptedChatClient client = new(Answers("done"));

    await RunTurnAsync(conversation, store, images: null, client);

    _ = Assert.Single(conversation.Messages, message => message.Role is Role.User);
    Assert.DoesNotContain(store.Persisted, message => message.Role is Role.User);
  }

  /// <summary>A summary message is a System message on the wire, so the model receives it as
  ///     one.</summary>
  [Fact]
  public async Task ProvideChatHistoryAsync_SummaryMessage_IsASystemMessage()
  {
    Conversation conversation = new();
    conversation.AddUserMessage("hi");
    conversation.Seed([new Message(Role.Assistant, "a chain step brief", DateTimeOffset.UtcNow,
        IsSummary: true)]);
    using ScriptedChatClient client = new(Answers("done"));

    await RunTurnAsync(conversation, store: null, images: null, client);

    ChatMessage summary = Assert.Single(client.Conversations[0],
        message => message.Text == "a chain step brief");
    Assert.Equal(ChatRole.System, summary.Role);
  }

  /// <summary>Two tool calls on one assistant message: the model receives one assistant message
  ///     carrying both calls.</summary>
  [Fact]
  public async Task ProvideChatHistoryAsync_TwoCalls_ConvertToTwoFunctionCalls()
  {
    Conversation conversation = new();
    conversation.AddUserMessage("hi");
    conversation.AddAssistantMessage(string.Empty,
        [new ToolCall("c1", ToolName, "{}"), new ToolCall("c2", ToolName, "{}")]);
    using ScriptedChatClient client = new(Answers("done"));

    await RunTurnAsync(conversation, store: null, images: null, client);

    ChatMessage calls = Assert.Single(client.Conversations[0],
        message => message.Role == ChatRole.Assistant);
    Assert.Equal(["c1", "c2"],
        calls.Contents.OfType<FunctionCallContent>().Select(call => call.CallId));
  }

  /// <summary>A tool message becomes a Tool-role message carrying the result keyed by its call
  ///     id, so the model reads the pairing the conversation recorded.</summary>
  [Fact]
  public async Task ProvideChatHistoryAsync_ToolMessage_CarriesTheResultKeyedByItsCallId()
  {
    Conversation conversation = new();
    conversation.AddUserMessage("hi");
    conversation.AddAssistantMessage(string.Empty, [new ToolCall("c1", ToolName, "{}")]);
    conversation.AddToolResult("c1", "tool output");
    using ScriptedChatClient client = new(Answers("done"));

    await RunTurnAsync(conversation, store: null, images: null, client);

    ChatMessage tool = Assert.Single(client.Conversations[0],
        message => message.Role == ChatRole.Tool);
    FunctionResultContent result = Assert.Single(tool.Contents.OfType<FunctionResultContent>());
    Assert.Equal("c1", result.CallId);
  }

  /// <summary>The awkward case: a stored image reference whose bytes the image store cannot
  ///     resolve is omitted, and the message still converts. Nothing throws.</summary>
  [Fact]
  public async Task ProvideChatHistoryAsync_UnresolvableImageReference_IsOmittedAndTheMessageStillConverts()
  {
    Conversation conversation = new();
    conversation.AddUserMessage("look at this",
        [new MessagePart.TextPart("look at this"),
         new MessagePart.ImageReferencePart(@"C:\images\gone.png", ImagePayload.Png)]);
    using ScriptedChatClient client = new(Answers("done"));

    await RunTurnAsync(conversation, store: null, new MissingImageStore(), client);

    ChatMessage user = Assert.Single(client.Conversations[0],
        message => message.Role == ChatRole.User);
    Assert.Equal("look at this", user.Text);
    Assert.Empty(user.Contents.OfType<DataContent>());
  }

  /// <summary>A reference the store CAN resolve becomes the data the model reads, so a stored
  ///     picture is not silently dropped when it is available.</summary>
  [Fact]
  public async Task ProvideChatHistoryAsync_ResolvableImageReference_BecomesDataContent()
  {
    Conversation conversation = new();
    conversation.AddUserMessage("look at this",
        [new MessagePart.ImageReferencePart(@"C:\images\here.png", ImagePayload.Png)]);
    using ScriptedChatClient client = new(Answers("done"));

    await RunTurnAsync(conversation, store: null, new ResolvingImageStore([1, 2, 3]), client);

    ChatMessage user = Assert.Single(client.Conversations[0],
        message => message.Role == ChatRole.User);
    DataContent image = Assert.Single(user.Contents.OfType<DataContent>());
    Assert.Equal(ImagePayload.Png, image.MediaType);
  }

  /// <summary>An inline image part becomes the data the model reads, carrying the part's own
  ///     media type and bytes.</summary>
  [Fact]
  public async Task ProvideChatHistoryAsync_InlineImagePart_BecomesDataContentWithItsMediaType()
  {
    Conversation conversation = new();
    conversation.AddUserMessage("look",
        [new MessagePart.ImagePart(ImagePayload.Png, Convert.ToBase64String([1, 2, 3]))]);
    using ScriptedChatClient client = new(Answers("done"));

    await RunTurnAsync(conversation, store: null, images: null, client);

    ChatMessage user = Assert.Single(client.Conversations[0],
        message => message.Role == ChatRole.User);
    DataContent image = Assert.Single(user.Contents.OfType<DataContent>());
    Assert.Equal(ImagePayload.Png, image.MediaType);
    Assert.Equal([1, 2, 3], image.Data.ToArray());
  }

  /// <summary>A text part becomes text content, so a message whose text rides its parts is not
  ///     sent empty.</summary>
  [Fact]
  public async Task ProvideChatHistoryAsync_TextPart_BecomesTextContent()
  {
    Conversation conversation = new();
    conversation.AddUserMessage("look", [new MessagePart.TextPart("a caption")]);
    using ScriptedChatClient client = new(Answers("done"));

    await RunTurnAsync(conversation, store: null, images: null, client);

    ChatMessage user = Assert.Single(client.Conversations[0],
        message => message.Role == ChatRole.User);
    Assert.Contains(user.Contents.OfType<TextContent>(), text => text.Text == "a caption");
  }

  /// <summary>An assistant reply is recorded once, not twice: the history seam records it as it
  ///     arrives and the answer policy's own append of the same reply is a no-op.</summary>
  [Fact]
  public async Task StoreChatHistoryAsync_AssistantReply_IsRecordedOnce()
  {
    Conversation conversation = new();
    conversation.AddUserMessage("hi");
    using ScriptedChatClient client = new(Answers("done"));

    await RunTurnAsync(conversation, store: null, images: null, client);
    conversation.AddAssistantMessageUnlessHeld("done");

    _ = Assert.Single(conversation.Messages, message => message.Content == "done");
  }

  /// <summary>A reply the conversation does not end with is still appended, so the idempotent
  ///     append cannot swallow a genuinely new answer.</summary>
  [Fact]
  public async Task StoreChatHistoryAsync_NewReplyAfterANudge_IsAppended()
  {
    Conversation conversation = new();
    conversation.AddUserMessage("hi");
    using ScriptedChatClient client = new(Answers("done"));

    await RunTurnAsync(conversation, store: null, images: null, client);
    conversation.AddSystemMessage("a nudge");
    conversation.AddAssistantMessageUnlessHeld("a second answer");

    _ = Assert.Single(conversation.Messages, message => message.Content == "a second answer");
  }

  /// <summary>An assistant message's text and its recorded calls both reach the model, so a
  ///     reply that carried text beside a call is not reduced to the call.</summary>
  [Fact]
  public async Task ProvideChatHistoryAsync_TextBesideACall_CarriesBoth()
  {
    Conversation conversation = new();
    conversation.AddUserMessage("hi");
    conversation.AddAssistantMessage("let me look", [new ToolCall("c1", ToolName, "{}")]);
    using ScriptedChatClient client = new(Answers("done"));

    await RunTurnAsync(conversation, store: null, images: null, client);

    ChatMessage assistant = Assert.Single(client.Conversations[0],
        message => message.Role == ChatRole.Assistant);
    Assert.Equal("let me look", assistant.Text);
    _ = Assert.Single(assistant.Contents.OfType<FunctionCallContent>());
  }

  /// <summary>A conversation with nothing in it offers the model nothing, so the provider adds no
  ///     history of its own.</summary>
  [Fact]
  public async Task ProvideChatHistoryAsync_EmptyConversation_OffersNoHistory()
  {
    Conversation conversation = new();
    using ScriptedChatClient client = new(Answers("done"));

    await RunTurnAsync(conversation, store: null, images: null, client);

    Assert.Empty(client.Conversations[0]);
  }

  /// <summary>A store that records every message it is asked to persist, so what reached disk and
  ///     in what order are both observable.</summary>
  private sealed class RecordingStore : IAgentStore
  {
    public List<Message> Persisted { get; } = [];

    public Task<Result<string>> SaveAsync(AgentRecord record, CancellationToken ct = default) =>
        throw new NotSupportedException("the provider never saves a record.");

    public Task<Result<string>> UpdateAsync(AgentRecord record, CancellationToken ct = default) =>
        throw new NotSupportedException("the provider never updates a record.");

    public Task<Result<AgentRecord>> GetAsync(AgentId id, CancellationToken ct = default) =>
        throw new NotSupportedException("the provider never reads a record.");

    public Task<Result<string>> AppendMessageAsync(AgentId id, Message message, CancellationToken ct = default)
    {
      Persisted.Add(message);
      return Task.FromResult(Result.Success(id.ToString()));
    }

    public Task<Result<string>> ReplaceTranscriptAsync(AgentId id, IReadOnlyList<Message> messages,
        CancellationToken ct = default) =>
        throw new NotSupportedException("the provider never replaces a transcript.");

    public Task<Result<IReadOnlyList<Message>>> GetTranscriptAsync(AgentId id, CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<Message>>([.. Persisted]));

    public Task<Result<IReadOnlyList<AgentRecord>>> ListAllAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<AgentRecord>>([]));
  }
}
