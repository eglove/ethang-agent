using System.Text.Json;
using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain;

/// <summary>The pressure phase of an iteration, outermost in the policy pipeline: it reads the
///     context monitor's utilization BEFORE the provider is called and, when utilization is at or
///     above the ceiling the window's <see cref="ContextPressurePolicy"/> derives, sends the
///     pruned message list instead of the one it was handed.
///     <para>THE REWRITE IS THE PRUNER'S, NOT A SECOND IMPLEMENTATION: the request is projected
///     onto the domain's message shape, <see cref="ContextPruner.Apply"/> performs the rewrite on
///     that projection, and the rewritten list is then aligned back onto the caller's own
///     messages. So the model receives the objects the caller built - an image, a function call's
///     argument dictionary and a tool result's identity all survive - and only a message the
///     rewrite evicted is absent, and only a message it compressed has its text replaced by the
///     relocation marker the pruner produced.</para>
///     <para>THE REQUEST IS REWRITTEN, NOT THE HISTORY: the conversation the harness persists is
///     untouched, so a prune is a decision about one request and never a silent mutation of the
///     turn's record. <see cref="TurnCallbacks.OnPruned"/> is what tells the turn a prune happened.</para>
///     <para>NO MONITOR, NO UTILIZATION OR NO WINDOW MEANS NO DECISION: a context that has reported
///     nothing yet, and a model whose window does not resolve, both forward the request unchanged.
///     A rewrite that changes nothing, or one the conversation's own pairing invariants refuse,
///     also forwards the original list unchanged - the phase never fails a turn.</para></summary>
public sealed class ContextPressureMiddleware(IChatClient innerClient, PolicyContext context)
    : DelegatingChatClient(innerClient)
{
  private readonly PolicyContext _context = context ?? throw new ArgumentNullException(nameof(context));

  /// <summary>Prunes the request when the monitor reports the ceiling, then calls the inner client
  ///     with whatever list that decision produced.</summary>
  public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
      ChatOptions? options = null, CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(messages);
    return base.GetResponseAsync(Pressured(messages), options, cancellationToken);
  }

  /// <summary>Prunes the request before the provider is asked to stream it.</summary>
  public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages, ChatOptions? options = null,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(messages);
    return base.GetStreamingResponseAsync(Pressured(messages), options, cancellationToken);
  }

  /// <summary>The messages this call sends: the list it was handed, or the pruned list when the
  ///     monitor reports the ceiling.</summary>
  private IReadOnlyList<ChatMessage> Pressured(IEnumerable<ChatMessage> messages)
  {
    IReadOnlyList<ChatMessage> original = messages as IReadOnlyList<ChatMessage> ?? [.. messages];
    if (_context.Monitor is not { } monitor)
    {
      return original;
    }

    // ONE READ OF THE STATUS: it is a snapshot, so reading it twice could plan against a window
    // that belongs to a different report than the utilization it decides on.
    ContextStatus status = monitor.Status;
    if (status.UtilizationPercent is not { } utilization || status.ContextWindow is not { } window)
    {
      return original;
    }

    ContextPressurePolicy policy = ContextPressurePolicy.For(window);
    if (utilization < policy.CeilingPercent)
    {
      return original;
    }

    PrunedRequest? pruned = Prune(original, window, policy.TargetPercent);
    if (pruned is not { } rewrite)
    {
      return original;
    }

    _context.Callbacks?.OnPruned?.Invoke(rewrite.Outcome);
    return rewrite.Messages;
  }

  /// <summary>The request after the rewrite, and what the rewrite did.</summary>
  private readonly record struct PrunedRequest(IReadOnlyList<ChatMessage> Messages, PruneOutcome Outcome);

  /// <summary>Performs the rewrite through <see cref="ContextPruner.Apply"/> on a projection of the
  ///     request and aligns the result back onto the caller's messages. Null when the rewrite
  ///     changed nothing, was refused, or could not be aligned - every one of which means the
  ///     original list is what the provider receives.</summary>
  private PrunedRequest? Prune(IReadOnlyList<ChatMessage> messages, int window, double targetPercent)
  {
    List<Message> projected = [.. messages.Select(Project)];
    Conversation scratch = new(projected);
    Result<PruneOutcome> outcome = ContextPruner.Apply(scratch, window, targetPercent);
    if (!outcome.IsSuccess || !outcome.Value.Changed)
    {
      return null;
    }

    PruneOutcome rewrite = outcome.Value;
    List<ChatMessage>? sent = Align(messages, projected, [.. scratch.Messages]);
    return sent is null ? null : new PrunedRequest(sent, rewrite);
  }

  /// <summary>The caller's messages the rewritten list names, in order, with a compressed message's
  ///     text replaced and every other content carried over untouched. Null when a rewritten
  ///     message cannot be matched to an original, which would mean the pruner invented a message.
  ///     <para>ALIGNMENT IS BY IDENTITY, NOT BY POSITION: eviction removes a contiguous middle
  ///     block, so the rewritten list is an ordered subsequence of the projection, and each entry is
  ///     found by advancing through the projection to the next message carrying the same role, the
  ///     same tool-call identity and the same tool-call ids.</para></summary>
  private static List<ChatMessage>? Align(IReadOnlyList<ChatMessage> messages,
      List<Message> projected, IReadOnlyList<Message> rewritten)
  {
    List<ChatMessage> sent = [];
    int cursor = 0;
    foreach (Message message in rewritten)
    {
      int found = IndexOf(projected, cursor, message);
      if (found < 0)
      {
        return null;
      }

      sent.Add(Reconcile(messages[found], projected[found], message));
      cursor = found + 1;
    }

    return sent;
  }

  /// <summary>The first index at or after <paramref name="from"/> holding the same message identity.
  ///     </summary>
  private static int IndexOf(List<Message> projected, int from, Message message)
  {
    for (int i = from; i < projected.Count; i++)
    {
      if (SameIdentity(projected[i], message))
      {
        return i;
      }
    }

    return -1;
  }

  /// <summary>True when two projections describe the same message: same role, same tool-result
  ///     pairing, and the same tool calls in the same order. Text is deliberately excluded, because
  ///     a compressed message differs from its original in exactly that.</summary>
  private static bool SameIdentity(Message left, Message right)
  {
    if (left.Role != right.Role || !string.Equals(left.ToolCallId, right.ToolCallId, StringComparison.Ordinal))
    {
      return false;
    }

    IReadOnlyList<ToolCall> leftCalls = left.ToolCalls ?? [];
    IReadOnlyList<ToolCall> rightCalls = right.ToolCalls ?? [];
    return leftCalls.Count == rightCalls.Count
        && leftCalls.Zip(rightCalls).All(pair => string.Equals(pair.First.Id, pair.Second.Id, StringComparison.Ordinal));
  }

  /// <summary>The message to send for one surviving original: the original itself when the rewrite
  ///     left its text alone, otherwise the original with the rewritten text in place of its own
  ///     and every non-text content preserved.</summary>
  private static ChatMessage Reconcile(ChatMessage original, Message before, Message after) =>
      string.Equals(before.Content, after.Content, StringComparison.Ordinal)
          ? original
          : WithText(original, after.Content);

  /// <summary>The message with its text replaced and its structured contents preserved: the first
  ///     text content becomes the replacement, any further text content is dropped, and every
  ///     content that is not text is carried over in place, so a tool result keeps the call id that
  ///     pairs it with its call.</summary>
  private static ChatMessage WithText(ChatMessage original, string text)
  {
    List<AIContent> contents = [];
    bool replaced = false;
    foreach (AIContent content in original.Contents)
    {
      if (content is TextContent)
      {
        if (!replaced)
        {
          contents.Add(new TextContent(text));
          replaced = true;
        }

        continue;
      }

      contents.Add(content);
    }

    if (!replaced)
    {
      contents.Insert(0, new TextContent(text));
    }

    return new ChatMessage(original.Role, contents)
    {
      AuthorName = original.AuthorName,
      CreatedAt = original.CreatedAt,
      MessageId = original.MessageId,
      AdditionalProperties = original.AdditionalProperties,
    };
  }

  /// <summary>The domain projection of one request message, used only to plan and perform the
  ///     rewrite. It carries exactly the facts the pruner measures - role, text, and each tool
  ///     call's name and arguments - so the rewrite is the one the loop would have made.</summary>
  private Message Project(ChatMessage message)
  {
    List<ToolCall> toolCalls = [.. message.Contents
        .OfType<FunctionCallContent>()
        .Select(call => new ToolCall(call.CallId, call.Name, JsonSerializer.Serialize(call.Arguments)))];
    FunctionResultContent? result = message.Contents.OfType<FunctionResultContent>().FirstOrDefault();
    return new Message(RoleOf(message.Role), message.Text, message.CreatedAt ?? _context.Clock(),
        toolCalls.Count == 0 ? null : toolCalls, result?.CallId);
  }

  /// <summary>The domain role of a request message. A role the domain does not name reads as User,
  ///     the only role a request message can be without being one of the three the conversation
  ///     distinguishes.</summary>
  private static Role RoleOf(ChatRole role) => role switch
  {
    _ when role == ChatRole.System => Role.System,
    _ when role == ChatRole.Assistant => Role.Assistant,
    _ when role == ChatRole.Tool => Role.Tool,
    _ => Role.User,
  };
}
