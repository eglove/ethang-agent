using System.Globalization;
using eThangAgent.ConversationDomain;

namespace eThangAgent.HookDomain;

/// <summary>The Hook object a hook script calls: Hook.User(text), Hook.System(text),
///     Hook.Turn. Every public member posts to the conversation and is recorded so the
///     runner can collect the posted messages after the script finishes.</summary>
public sealed class HookApi(Conversation conversation, HookTurn turn)
{
  private readonly Conversation _conversation = conversation ?? throw new ArgumentNullException(nameof(conversation));
  private readonly List<HookMessage> _posted = [];

  /// <summary>Read-only facts about the turn this hook runs at.</summary>
  public HookTurn Turn { get; } = turn ?? throw new ArgumentNullException(nameof(turn));

  /// <summary>Posts <paramref name="text"/> as a user message to the conversation.
  ///     <para>The message carries a fresh identity, and the runner hands that identity to the
  ///     next turn, so the conversation holds exactly one copy of the message.</para></summary>
  public void User(string text)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(text);
    Guid id = Guid.NewGuid();
    HookMessage message = HookMessage.User(text, id);
    _conversation.AddUserMessage(text, userMessageId: id.ToString("D", CultureInfo.InvariantCulture));
    _posted.Add(message);
  }

  /// <summary>Posts <paramref name="text"/> as a system message to the conversation.</summary>
  public void System(string text)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(text);
    HookMessage message = HookMessage.System(text);
    _conversation.AddSystemMessage(text);
    _posted.Add(message);
  }

  /// <summary>The messages this hook has posted, in posting order.</summary>
  public IReadOnlyList<HookMessage> Posted => _posted;
}
