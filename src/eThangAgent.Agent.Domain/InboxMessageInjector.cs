using eThangAgent.ConversationDomain;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain;

/// <summary>The turn's steering input, delivered into the runtime's own loop: a message the human
///     posts while a turn runs is drained at a safe point, recorded in the conversation, and
///     handed to the runtime so the model reads it at its next call.
///     <para>TWO ACTS, AND BOTH ARE NEEDED. Recording the message in the conversation is what
///     DELIVERS it: the harness's model client builds every request from the conversation, so an
///     appended message is in the very next request. Enqueuing it through
///     <see cref="MessageInjectingChatClient"/> is what makes the runtime's loop CONTINUE, so the
///     steer is answered in the same turn instead of waiting for one that a pure-text exchange
///     may never open. Enqueuing alone delivers nothing, because the history provider replaces
///     the request's message list with the conversation on every call.</para>
///     <para>SAFE POINTS ONLY. <see cref="PumpAsync"/> is called where the conversation holds a
///     complete assistant message and every call it made has its result, so a drained message can
///     never land between a tool call and the result that answers it.</para>
///     <para>ONE COPY PER IDENTITY. A message is recorded under its own id and skipped when the
///     conversation already holds that id, so a resent steer is one message.</para></summary>
public sealed class InboxMessageInjector
{
  private readonly MessageInjectingChatClient? _injector;
  private readonly Func<AgentSession?> _session;
  private readonly Conversation? _conversation;
  private readonly Action<IReadOnlyList<Guid>>? _onDrained;

  /// <summary>Builds the pump over the runtime's injecting client and the session the turn owns.
  ///     <paramref name="session"/> is read at each drain rather than captured, because the
  ///     session belongs to one run of the runtime and a turn creates a fresh one.
  ///     <paramref name="conversation"/> is the record a drained message joins, and is what makes
  ///     the message reach the model; without it the pump can only enqueue.
  ///     </summary>
  /// <param name="injector">The runtime's injecting client, or null when injection is not wired.</param>
  /// <param name="session">The session to enqueue for, or null when the turn has none.</param>
  /// <param name="conversation">The conversation a drained message is recorded in, or null.</param>
  /// <param name="onDrained">Observes the identities a drain consumed, or null.</param>
  public InboxMessageInjector(MessageInjectingChatClient? injector, Func<AgentSession?> session,
      Conversation? conversation = null, Action<IReadOnlyList<Guid>>? onDrained = null)
  {
    ArgumentNullException.ThrowIfNull(session);
    _injector = injector;
    _session = session;
    _conversation = conversation;
    _onDrained = onDrained;
  }

  /// <summary>Drains every queued message into the conversation, preserving queue order, and
  ///     enqueues each through the runtime so its loop runs again. Returns how many it consumed,
  ///     which is what a caller reports and what the mid-stream safe point decides on: a non-zero
  ///     count means the turn must not finish, because the model has not answered the message yet.
  ///     <para>NOTHING IS DRAINED MID-BATCH. While the conversation's trailing assistant message
  ///     still has a call with no result, a drained message would land between that call and the
  ///     result answering it, so it stays queued for the next boundary and this returns zero. The
  ///     check reads the conversation, which is the record the safe-point rule is stated over, so
  ///     no caller has to remember to tell the pump where it is.</para>
  ///     <para>NOTHING IS ENQUEUED FOR AN EMPTY INBOX, so a turn with the feature wired and unused
  ///     sends exactly the request a turn without it sends.</para></summary>
  /// <param name="inbox">The turn's steering input.</param>
  /// <param name="ct">Cancels the enqueue.</param>
  public async Task<int> PumpAsync(IAgentInbox inbox, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(inbox);
    if (!IsSafePoint())
    {
      return 0;
    }

    List<ChatMessage> drained = [];
    List<Guid> identities = [];
    while (inbox.TryTake(out string text, out Guid messageId))
    {
      drained.Add(Record(text, messageId));
      identities.Add(messageId);
    }

    if (drained.Count == 0)
    {
      return 0;
    }

    _onDrained?.Invoke(identities);
    if (_injector is null || !NeedsContinuation() || _session() is not { } session)
    {
      return drained.Count;
    }

    await _injector.EnqueueMessagesAsync(session, drained, ct).ConfigureAwait(false);
    return drained.Count;
  }

  /// <summary>Records one drained message in the conversation under its own identity and returns
  ///     it as the runtime's message. A message whose identity the conversation already holds is
  ///     not appended again, so a resent steer is one message; the runtime's copy is returned either
  ///     way, because the model must read it once.
  ///     </summary>
  /// <param name="text">The message text.</param>
  /// <param name="messageId">The message's identity.</param>
  private ChatMessage Record(string text, Guid messageId)
  {
    string? identity = messageId == Guid.Empty
        ? null
        : messageId.ToString("D", System.Globalization.CultureInfo.InvariantCulture);
    if (_conversation is { } conversation && !conversation.HoldsUserMessage(identity))
    {
      conversation.AddUserMessage(text, userMessageId: identity);
    }

    return new ChatMessage(ChatRole.User, text) { MessageId = identity };
  }

  /// <summary>True when the runtime's loop would stop without another model call, so an enqueued
  ///     message is what keeps the turn alive to answer the steer. The loop continues by itself
  ///     while the trailing assistant message has calls awaiting their results, and the appended
  ///     message is already in the request that call will send; enqueuing there would buy a second
  ///     model call that answers a message the model has already read.
  ///     <para>A conversation with no record wired is treated as needing the continuation, because
  ///     nothing else can carry the message.</para></summary>
  private bool NeedsContinuation()
  {
    if (_conversation is not { } conversation || conversation.Messages.Count == 0)
    {
      return true;
    }

    Message last = conversation.Messages[^1];
    return last.Role is Role.Assistant && last.ToolCalls is not { Count: > 0 };
  }

  /// <summary>True when the conversation holds no call awaiting its result: the trailing assistant
  ///     message either made no calls or has one result per call. A conversation with no record
  ///     wired is always safe, because nothing can be split.
  ///     </summary>
  private bool IsSafePoint()
  {
    if (_conversation is not { } conversation)
    {
      return true;
    }

    IReadOnlyList<Message> messages = conversation.Messages;
    for (int i = messages.Count - 1; i >= 0; i--)
    {
      Message message = messages[i];
      if (message.Role is not Role.Assistant || message.ToolCalls is not { Count: > 0 } calls)
      {
        continue;
      }

      HashSet<string?> answered = [.. messages.Skip(i + 1)
          .Where(result => result.Role is Role.Tool && result.ToolCallId is not null)
          .Select(result => result.ToolCallId)];
      return calls.All(call => answered.Contains(call.Id));
    }

    return true;
  }
}
