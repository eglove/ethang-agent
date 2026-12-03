using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows.Declarative;
using Microsoft.Extensions.AI;

namespace eThangAgent.Workflow.ACL;

/// <summary>The agent provider a document is built and validated against when no session may be
///     launched.
///     <para>IT REFUSES EVERY AGENT INVOCATION, because validation builds a graph and invokes
///     nothing: a document that reaches an agent during validation has reached it for no reason,
///     and a provider that quietly answered would hide that.</para>
///     <para>THE CONVERSATION MEMBERS ARE ANSWERED, NOT REFUSED. Starting a run calls
///     <c>CreateConversationAsync</c> and <c>CreateMessageAsync</c> for its own bookkeeping before
///     any action executes, so a provider that refused those would fail every run for a reason
///     that has nothing to do with the document.</para></summary>
public sealed class ValidationOnlyAgentProvider : ResponseAgentProvider
{
  private const string Refusal =
      "this workflow was built for validation only; a document that invokes an agent cannot be validated without a session.";

  public override Task<string> CreateConversationAsync(CancellationToken cancellationToken = default)
      => Task.FromResult(Guid.NewGuid().ToString("N"));

  public override Task<ChatMessage> CreateMessageAsync(string conversationId,
      ChatMessage conversationMessage, CancellationToken cancellationToken = default)
      => Task.FromResult(conversationMessage);

  public override Task<ChatMessage> GetMessageAsync(string conversationId, string messageId,
      CancellationToken cancellationToken = default)
      => Task.FromResult(new ChatMessage(ChatRole.Assistant, string.Empty));

  public override IAsyncEnumerable<AgentResponseUpdate> InvokeAgentAsync(string agentId,
      string? agentVersion, string? conversationId, IEnumerable<ChatMessage>? messages,
      IDictionary<string, object?>? inputArguments, CancellationToken cancellationToken = default)
      => throw new InvalidOperationException(Refusal);

  public override IAsyncEnumerable<ChatMessage> GetMessagesAsync(string conversationId,
      int? limit = null, string? after = null, string? before = null, bool newestFirst = false,
      CancellationToken cancellationToken = default)
      => throw new InvalidOperationException(Refusal);
}
