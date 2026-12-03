using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;
using Microsoft.Extensions.AI;

namespace eThangAgent.Workflow.ACL;

/// <summary>Turns one agent node into the request that launches a harness session, and turns the
///     settled session back into the node's output.
///     <para>THE PROMPT IS THE NODE'S OWN INPUT. A document that gives the node messages says what
///     the session is asked to do; the harness adds nothing, because a node coarse enough to be one
///     sentence already carries the whole instruction.</para>
///     <para>A NODE WITH NO INPUT IS REFUSED, NAMING THE ACTION. A session launched with nothing
///     to do would settle without evidence and fail the completion gate for a reason that has
///     nothing to do with the work, so the refusal happens before the launch.</para>
///     <para>THE LABEL IS THE ACTION ID. The cell a session opens under is the node it runs, so a
///     user watching four sessions knows which node each one is.</para></summary>
public static class WorkflowSessionNodeExecutor
{
  /// <summary>Builds the request one node makes.
  ///     <para>THE MESSAGES ARE THE PROMPT, in the order the document lists them. A node that
  ///     supplies several messages is asking one session to hold all of them, which is why they are
  ///     joined rather than truncated to the last.</para></summary>
  /// <param name="actionId">The node's action id.</param>
  /// <param name="messages">The input messages the node declares, or null.</param>
  /// <param name="predecessorSessionId">The session that ran the previous node, or null.</param>
  /// <param name="maxConcurrency">The workflow's declared limit.</param>
  public static Result<WorkflowSessionRequest> Request(string actionId,
      IEnumerable<ChatMessage>? messages, string? predecessorSessionId, int maxConcurrency)
  {
    string id = string.IsNullOrWhiteSpace(actionId)
        ? throw new WorkflowInputException("a session node needs an action id; the action id was blank.")
        : actionId;
    string prompt = PromptOf(messages);
    return string.IsNullOrWhiteSpace(prompt)
        ? Result.Failure<WorkflowSessionRequest>(new DomainError("SessionNodeHasNoInput",
            $"the agent node '{id}' declares no input messages; a session node needs a prompt, so the node needs an input.messages expression."))
        : Result.Success(WorkflowSessionRequest.New(prompt, id, predecessorSessionId, maxConcurrency));
  }

  /// <summary>The report a settled session produced, as the node's output message.</summary>
  /// <param name="outcome">The settled session.</param>
  public static ChatMessage Output(WorkflowSessionOutcome outcome)
  {
    ArgumentNullException.ThrowIfNull(outcome);
    return new ChatMessage(ChatRole.Assistant, outcome.Report ?? string.Empty);
  }

  /// <summary>Every message's text, one per line, in the order the node listed them.</summary>
  private static string PromptOf(IEnumerable<ChatMessage>? messages) =>
      messages is null
          ? string.Empty
          : string.Join(Environment.NewLine,
              messages.Select(message => message.Text).Where(text => !string.IsNullOrWhiteSpace(text)));
}
