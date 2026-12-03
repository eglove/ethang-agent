using System.Text.Json;
using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain;

/// <summary>The runtime's chat-history seam over the harness's own <see cref="Conversation"/>: the
///     history the model is offered is the conversation the harness holds, and what the runtime
///     reports is written back into that same conversation.
///     <para>THE CONVERSATION IS THE ONLY RECORD. Nothing is kept on the runtime's side: every
///     call re-reads the conversation, so a message the harness appended between two model calls
///     is what the next call is offered.</para>
///     <para>NOTHING IS APPENDED TWICE. A turn appends in one increment per model call, and each
///     increment is matched against what the conversation already carries, so a message already
///     recorded is never recorded a second time.</para>
///     </summary>
public sealed class ConversationHistoryProvider : ChatHistoryProvider
{
  /// <summary>The conversation role each runtime role maps to. A lookup rather than a chain of
  ///     comparisons, so the mapping is total and one place.
  ///     </summary>
  private static readonly Dictionary<ChatRole, Role> Roles = new()
  {
    [ChatRole.System] = Role.System,
    [ChatRole.User] = Role.User,
    [ChatRole.Assistant] = Role.Assistant,
    [ChatRole.Tool] = Role.Tool,
  };

  private readonly Conversation _conversation;
  private readonly IAgentStore? _store;
  private readonly AgentId? _agentId;
  private readonly IImageStore? _images;

  /// <summary>Builds the provider over one conversation. <paramref name="store"/> is the
  ///     persistence seam for a message this provider appends; with none wired the conversation
  ///     remains the record and whatever writes the conversation persists it.
  ///     <paramref name="images"/> resolves a stored image reference into the bytes the model
  ///     reads; without it a reference part is omitted rather than sent as a bare path.
  ///     </summary>
  /// <param name="conversation">The conversation that is both the history and the record.</param>
  /// <param name="store">Where an appended message is persisted, or null.</param>
  /// <param name="agentId">The agent whose transcript an appended message joins, or null.</param>
  /// <param name="images">Resolves a stored image reference, or null.</param>
  public ConversationHistoryProvider(Conversation conversation, IAgentStore? store, AgentId? agentId,
      IImageStore? images = null)
  {
    ArgumentNullException.ThrowIfNull(conversation);
    _conversation = conversation;
    _store = store;
    _agentId = agentId;
    _images = images;
  }

  /// <summary>The conversation's messages as the model reads them, converted on every call.
  ///     </summary>
  /// <param name="context">The invocation the history is offered to.</param>
  /// <param name="cancellationToken">Cancels a stored image's resolution.</param>
  protected override async ValueTask<IEnumerable<ChatMessage>> ProvideChatHistoryAsync(
      InvokingContext context, CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(context);
    List<ChatMessage> history = [];
    foreach (Message message in _conversation.Messages)
    {
      history.Add(await ToChatMessageAsync(message, cancellationToken).ConfigureAwait(false));
    }

    return history;
  }

  /// <summary>The history offered to the model is exactly the conversation. The runtime's own
  ///     request messages are not concatenated onto it, because the harness writes every message
  ///     it exchanges into the conversation itself.
  ///     </summary>
  /// <param name="context">The invocation the history is offered to.</param>
  /// <param name="cancellationToken">Cancels a stored image's resolution.</param>
  protected override ValueTask<IEnumerable<ChatMessage>> InvokingCoreAsync(
      InvokingContext context, CancellationToken cancellationToken = default) =>
      ProvideChatHistoryAsync(context, cancellationToken);

  /// <summary>Appends the messages this call added - the reported messages the conversation does
  ///     not already carry - and persists each through the wired store before the runtime's next
  ///     model call runs. A message the conversation already carries is skipped, so a turn that
  ///     appends in several increments never duplicates what an earlier increment wrote.
  ///     </summary>
  /// <param name="context">The invocation whose messages are stored.</param>
  /// <param name="cancellationToken">Cancels the append and its persistence.</param>
  protected override async ValueTask StoreChatHistoryAsync(InvokedContext context,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(context);
    Dictionary<string, int> held = await HeldKeysAsync(cancellationToken).ConfigureAwait(false);
    foreach (ChatMessage message in context.RequestMessages.Concat(context.ResponseMessages ?? [])
        .Where(message => Carries(message) && !Consume(held, message)))
    {
      await AppendAsync(ToMessage(message), cancellationToken).ConfigureAwait(false);
    }
  }

  /// <summary>Appends one message to the conversation, and persists it through the wired store
  ///     only when the conversation has no subscriber. A subscribed transcript sink persists every
  ///     append it observes, so writing through the store as well would record the message twice.
  ///     </summary>
  /// <param name="message">The message to append.</param>
  /// <param name="ct">Cancels the persistence.</param>
  private async Task AppendAsync(Message message, CancellationToken ct)
  {
    bool observed = _conversation.HasSubscribers;
    _conversation.Append(message);
    if (observed || _store is null || _agentId is not { } id)
    {
      return;
    }

    _ = await _store.AppendMessageAsync(id, message, ct).ConfigureAwait(false);
  }

  /// <summary>How many times the conversation already carries each message, keyed by what
  ///     identifies it: a tool call by its call id, a tool result by the call it answers, and
  ///     anything else by its role and text. A count rather than a flag, so two identical
  ///     messages are two messages.
  ///     </summary>
  /// <param name="ct">Cancels a stored image's resolution.</param>
  private async Task<Dictionary<string, int>> HeldKeysAsync(CancellationToken ct)
  {
    Dictionary<string, int> held = [];
    foreach (Message message in _conversation.Messages)
    {
      ChatMessage converted = await ToChatMessageAsync(message, ct).ConfigureAwait(false);
      foreach (string key in KeysOf(converted))
      {
        held[key] = held.TryGetValue(key, out int count) ? count + 1 : 1;
      }
    }

    return held;
  }

  /// <summary>True when a message carries something to record: text, a tool call, a tool result
  ///     or image data. A reply carrying none of those is not recorded.
  ///     </summary>
  /// <param name="message">The reported message.</param>
  private static bool Carries(ChatMessage message) =>
      !string.IsNullOrWhiteSpace(message.Text) || message.Contents.Any(content =>
          content is FunctionCallContent or FunctionResultContent or DataContent);

  /// <summary>True when the conversation already carries every key this message names, in which
  ///     case those counts are spent and the message is not appended. A message carrying one key
  ///     the conversation does not have is new, and nothing is spent for it.
  ///     </summary>
  /// <param name="held">The remaining counts of what the conversation carries.</param>
  /// <param name="message">The reported message.</param>
  private static bool Consume(Dictionary<string, int> held, ChatMessage message)
  {
    List<string> keys = KeysOf(message);
    foreach (string key in keys)
    {
      if (!held.TryGetValue(key, out int count) || count == 0)
      {
        return false;
      }
    }

    foreach (string key in keys)
    {
      held[key]--;
    }

    return true;
  }

  /// <summary>The keys one message is identified by: one per tool call, one per tool result, or
  ///     its role and text when it carries neither.
  ///     </summary>
  /// <param name="message">The message to key.</param>
  private static List<string> KeysOf(ChatMessage message)
  {
    List<string> keys = [.. message.Contents.Select(content => content switch
    {
      FunctionCallContent call => "call:" + call.CallId,
      FunctionResultContent result => "result:" + result.CallId,
      _ => string.Empty,
    }).Where(key => key.Length > 0)];
    if (keys.Count == 0)
    {
      keys.Add("text:" + message.Role.Value + ":" + message.Text);
    }

    return keys;
  }

  /// <summary>One conversation message as the runtime's message: its text, then one data part per
  ///     image part, then one function call per recorded call, then the result a tool message
  ///     answers. A summary message is a System message, which is how the wire serializes it.
  ///     </summary>
  /// <param name="message">The conversation message.</param>
  /// <param name="ct">Cancels a stored image's resolution.</param>
  private async Task<ChatMessage> ToChatMessageAsync(Message message, CancellationToken ct)
  {
    List<AIContent> contents = await PartContentsAsync(message, ct).ConfigureAwait(false);
    return new ChatMessage(RoleOf(message), [.. contents, .. CallContents(message)]);
  }

  /// <summary>The message's text and parts as content, in the order the wire emits them.
  ///     <para>A text part already carries its text, so the message's own content rides first only
  ///     when its parts carry none of it - the rule the wire applies.</para></summary>
  /// <param name="message">The conversation message.</param>
  /// <param name="ct">Cancels a stored image's resolution.</param>
  private async Task<List<AIContent>> PartContentsAsync(Message message, CancellationToken ct)
  {
    List<AIContent> contents = [];
    foreach (MessagePart part in message.Parts ?? [])
    {
      if (await ToContentAsync(part, ct).ConfigureAwait(false) is { } content)
      {
        contents.Add(content);
      }
    }

    if (!string.IsNullOrEmpty(message.Content)
        && !(message.Parts ?? []).Any(part => part is MessagePart.TextPart))
    {
      contents.Insert(0, new TextContent(message.Content));
    }

    return contents;
  }

  /// <summary>The function calls the message recorded, and the result a tool message answers.
  ///     </summary>
  /// <param name="message">The conversation message.</param>
  private static List<AIContent> CallContents(Message message)
  {
    List<AIContent> contents = [.. (message.ToolCalls ?? []).Select(call =>
        (AIContent)new FunctionCallContent(call.Id, call.Name,
            ChatResponseMapping.ParseArguments(call.Arguments)))];
    if (message.Role is Role.Tool && message.ToolCallId is { Length: > 0 } toolCallId)
    {
      contents.Add(new FunctionResultContent(toolCallId, message.Content));
    }

    return contents;
  }

  /// <summary>The role a message is sent as: a summary is a System message, and every other
  ///     message keeps its own role.
  ///     </summary>
  /// <param name="message">The conversation message.</param>
  private static ChatRole RoleOf(Message message) => message.IsSummary
      ? ChatRole.System
      : message.Role switch
      {
        Role.System => ChatRole.System,
        Role.User => ChatRole.User,
        Role.Assistant => ChatRole.Assistant,
        Role.Tool => ChatRole.Tool,
        _ => ChatRole.Tool,
      };

  /// <summary>One message part as content the model reads, or null for a part that cannot be
  ///     sent: a stored image reference whose bytes the image store cannot resolve is omitted, so
  ///     the rest of the message still converts.
  ///     </summary>
  /// <param name="part">The message part.</param>
  /// <param name="ct">Cancels a stored image's resolution.</param>
  private async Task<AIContent?> ToContentAsync(MessagePart part, CancellationToken ct)
  {
    switch (part)
    {
      case MessagePart.TextPart text:
        return new TextContent(text.Text);
      case MessagePart.ImagePart image:
        return new DataContent(Convert.FromBase64String(image.Base64Data), image.MediaType);
      case MessagePart.ImageReferencePart reference when _images is not null:
        Result<StoredImageContent> resolved =
            await _images.ResolveAsync(reference.Path, ct).ConfigureAwait(false);
        return resolved.IsSuccess
            ? new DataContent(resolved.Value.Bytes, resolved.Value.MediaType)
            : null;
      default:
        return null;
    }
  }

  /// <summary>One runtime message as a conversation message: its text, its recorded calls, the
  ///     result a tool message answers, and its image parts. Parts ride only the roles the
  ///     conversation admits them on.
  ///     </summary>
  /// <param name="message">The runtime message.</param>
  private static Message ToMessage(ChatMessage message)
  {
    Role role = ToRole(message.Role);
    List<ToolCall>? calls = null;
    List<MessagePart>? parts = null;
    string? toolCallId = null;
    foreach (AIContent content in message.Contents)
    {
      switch (content)
      {
        case FunctionCallContent call:
          calls ??= [];
          calls.Add(new ToolCall(call.CallId, call.Name, SerializeArguments(call.Arguments)));
          break;
        case FunctionResultContent result:
          toolCallId = result.CallId;
          break;
        case DataContent data when role is Role.User or Role.Tool
            && data.MediaType is ImagePayload.Png or ImagePayload.Jpeg:
          parts ??= [];
          parts.Add(new MessagePart.ImagePart(data.MediaType, Convert.ToBase64String(data.Data.Span)));
          break;
        default:
          break;
      }
    }

    return new Message(role, message.Text, DateTimeOffset.UtcNow, calls, toolCallId, Parts: parts);
  }

  /// <summary>The conversation role a runtime role names.
  ///     </summary>
  /// <param name="role">The runtime role.</param>
  private static Role ToRole(ChatRole role) =>
      Roles.TryGetValue(role, out Role mapped) ? mapped : Role.Tool;

  /// <summary>A call's arguments as the JSON object string the conversation records.
  ///     </summary>
  /// <param name="arguments">The runtime call's arguments.</param>
  private static string SerializeArguments(IDictionary<string, object?>? arguments) =>
      arguments is null ? "{}" : JsonSerializer.Serialize(arguments);
}
