using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows.Declarative;
using Microsoft.Extensions.AI;

namespace eThangAgent.Workflow.ACL;

/// <summary>The agent provider a document with session nodes is built against: every agent
///     invocation becomes a harness session, launched through the runner the desktop binds.
///     <para>THE PROVIDER IS THE BRIDGE. The runtime asks for an agent by name and expects a
///     stream of response updates; the harness has sessions, not named agents, so the node's own
///     input becomes the prompt and the session's report is the one update the stream yields -
///     after the session has settled. Nothing is polled: the runner's task completes when the
///     session settles, and the stream yields from it.</para>
///     <para>THE ACTION ID IS RESOLVED FROM THE DOCUMENT. The runtime names the agent, never the
///     action, at this seam, so the provider maps the name back to the action that declared it; an
///     action id is what a node record, a checkpoint and a failure message are keyed by.</para>
///     <para>THE GATE IS ACQUIRED HERE, AROUND THE RUNNER CALL. A slot is taken before the launch
///     and returned when the session settles, so the number of sessions this workflow has in
///     flight never exceeds the limit it declared.</para>
///     <para>THE COMPLETION GATE IS ASKED BEFORE THE NODE COUNTS AS DONE. A session that settles
///     without a fresh passing command is refused with the gate's own code, because a node whose
///     work cannot be backed is not a node that finished.</para>
///     <para>THE CONVERSATION MEMBERS ARE ANSWERED FROM THE RUN'S OWN BOOKKEEPING, not from the
///     harness conversation store: the runtime opens a conversation and posts one message into it
///     before any action runs, and a node's session is what actually holds the work. A message the
///     runtime asks for by id is refused with a named error, because the runtime never asks for one
///     it did not just create.</para>
///     <para>A FAILED SESSION FAILS THE NODE. The runner reports a failure as a Failed outcome
///     rather than an error, and this provider turns that into an error update carrying both the
///     action id and the session id, which is what fails the run.</para></summary>
/// <param name="runner">The session launcher.</param>
/// <param name="gate">The run's concurrency gate, or null to give this provider its own.</param>
/// <param name="maxConcurrency">The workflow's declared limit, carried on every request.</param>
/// <param name="actions">The actions the run's document declares, used to resolve an agent name
///     back to the action id that names it.</param>
/// <param name="completionGate">The completion gate, or null when the host wired none.</param>
/// <param name="workflowName">The workflow's catalog name, used to render a node's brief; null
///     when the caller renders none.</param>
/// <param name="runId">The run the node belongs to, used to render its brief; 0 when the caller
///     renders none.</param>
public sealed class SessionResponseAgentProvider(IWorkflowSessionRunner runner,
    WorkflowConcurrencyGate? gate, int maxConcurrency, IReadOnlyList<DeclaredAction> actions,
    IWorkflowCompletionGate? completionGate = null, string? workflowName = null, int runId = 0)
    : ResponseAgentProvider
{
  private readonly IWorkflowSessionRunner _runner =
      runner ?? throw new ArgumentNullException(nameof(runner));
  private readonly WorkflowConcurrencyGate _gate =
      gate ?? new WorkflowConcurrencyGate(maxConcurrency);
  private readonly int _maxConcurrency = WorkflowSessionRequest.RequireConcurrency(maxConcurrency);
  private readonly IReadOnlyList<DeclaredAction> _actions =
      actions ?? throw new ArgumentNullException(nameof(actions));
  private readonly IWorkflowCompletionGate? _completionGate = completionGate;
  private readonly string? _workflowName = workflowName;
  private readonly int _runId = runId;
  private readonly ConcurrentDictionary<string, int> _resolved = new(StringComparer.Ordinal);

  /// <summary>The session that ran the last settled node, or null before the first settles.
  ///     <para>SET AS NODES SETTLE, so the next node's request can name the work it continues;
  ///     one provider serves one run, so this is the run's own state.</para></summary>
  public string? PredecessorSessionId { get; set; }

  public override Task<string> CreateConversationAsync(CancellationToken cancellationToken = default)
    => Task.FromResult(Guid.NewGuid().ToString("N"));

  public override Task<ChatMessage> CreateMessageAsync(string conversationId,
      ChatMessage conversationMessage, CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(conversationMessage);
    return Task.FromResult(conversationMessage);
  }

  /// <summary>Refused: the runtime reads a message only when an action names one, and a session
  ///     node's conversation lives in the harness rather than here.</summary>
  public override Task<ChatMessage> GetMessageAsync(string conversationId, string messageId,
      CancellationToken cancellationToken = default)
    => throw new InvalidOperationException(
        "a session node's conversation is the harness session itself; this provider holds no messages to read back.");

  /// <summary>Refused: the runtime lists a conversation only when an action asks for it, and the
  ///     harness session that ran the node is where those messages are.</summary>
  public override IAsyncEnumerable<ChatMessage> GetMessagesAsync(string conversationId,
      int? limit = null, string? after = null, string? before = null, bool newestFirst = false,
      CancellationToken cancellationToken = default)
    => throw new InvalidOperationException(
        "a session node's conversation is the harness session itself; this provider holds no messages to list.");

  /// <summary>Launches the session the node asks for and yields its report once it settles.
  ///     <para>THE STREAM YIELDS ONE UPDATE, AFTER SETTLEMENT. The runtime consumes the enumerable
  ///     to completion and only then reads the response, so yielding early would report a node as
  ///     done while its session was still working.</para></summary>
  /// <param name="agentId">The agent name the runtime invokes; resolved to the action id that
  ///     declared it.</param>
  /// <param name="agentVersion">Unused: a session has no version.</param>
  /// <param name="conversationId">Unused: the session owns its own conversation.</param>
  /// <param name="messages">The node's input messages.</param>
  /// <param name="inputArguments">Unused: a session takes a prompt, not structured arguments.
  ///     </param>
  /// <param name="cancellationToken">Cancellation; cancelling the run cancels the session.
  ///     </param>
  public override async IAsyncEnumerable<AgentResponseUpdate> InvokeAgentAsync(string agentId,
      string? agentVersion, string? conversationId, IEnumerable<ChatMessage>? messages,
      IDictionary<string, object?>? inputArguments,
      [EnumeratorCancellation] CancellationToken cancellationToken = default)
  {
    string actionId = ActionIdFor(agentId);
    Result<WorkflowSessionRequest> request = WorkflowSessionNodeExecutor.Request(
        actionId, messages, PredecessorSessionId, _maxConcurrency);
    if (!request.IsSuccess)
    {
      yield return Failure(request.Error.Code, request.Error.Message);
      yield break;
    }

    // THE BRIEF IS THE PROMPT THE SESSION RECEIVES. It carries the node's own input verbatim plus
    // the two facts a session cannot infer - which node it is, and that its work re-runs from
    // scratch if the run is interrupted.
    WorkflowSessionRequest brief = _workflowName is { Length: > 0 }
        ? request.Value with { Prompt = WorkflowSessionBrief.Render(request.Value, _workflowName, _runId) }
        : request.Value;

    using IDisposable slot = await _gate.AcquireAsync(cancellationToken).ConfigureAwait(false);
    Result<WorkflowSessionOutcome> settled =
        await _runner.RunAsync(brief, cancellationToken).ConfigureAwait(false);
    if (!settled.IsSuccess)
    {
      yield return Failure(settled.Error.Code, settled.Error.Message);
      yield break;
    }

    WorkflowSessionOutcome outcome = settled.Value;
    if (!outcome.IsSuccess)
    {
      yield return Failure("SessionNodeFailed",
          $"the session node '{actionId}' failed in session '{outcome.SessionId}': "
          + (string.IsNullOrWhiteSpace(outcome.Report) ? "the session reported nothing." : outcome.Report));
      yield break;
    }

    if (_completionGate is not null)
    {
      Result<bool> allowed =
          await _completionGate.EvaluateAsync(outcome.SessionId, cancellationToken).ConfigureAwait(false);
      if (!allowed.IsSuccess)
      {
        yield return Failure(allowed.Error.Code, allowed.Error.Message);
        yield break;
      }

      if (!allowed.Value)
      {
        yield return Failure(WorkflowCompletionGateCodes.NotFresh,
            $"the session node '{actionId}' settled in session '{outcome.SessionId}' but its work cannot be backed.");
        yield break;
      }
    }

    PredecessorSessionId = outcome.SessionId;
    yield return new AgentResponseUpdate(ChatRole.Assistant, outcome.Report ?? string.Empty);
  }

  /// <summary>The action id that declares <paramref name="agentName"/>.
  ///     <para>THE RUNTIME NAMES THE AGENT AND NEVER THE ACTION, so the name is resolved back to
  ///     the action that declared it. A name declared by one action resolves exactly; a name
  ///     several actions share is resolved in document order, one action per invocation, which is
  ///     what distinguishes two nodes that happen to call the same agent.</para>
  ///     <para>A NAME THE DOCUMENT DOES NOT DECLARE IS RETURNED AS ITSELF, so a failure still names
  ///     what the runtime asked for rather than an id that does not exist.</para></summary>
  /// <param name="agentName">The agent name the runtime invoked.</param>
  private string ActionIdFor(string agentName)
  {
    string[] declaring = [.. _actions
        .Where(action => string.Equals(action.AgentName, agentName, StringComparison.Ordinal))
        .Select(action => action.Id)];
    if (declaring.Length == 0)
    {
      return agentName;
    }

    int seen = _resolved.AddOrUpdate(agentName, 0, (_, previous) => previous + 1);
    return declaring[seen % declaring.Length];
  }

  /// <summary>One update carrying an error, which is how the runtime fails the action and the
  ///     run rather than settling the node as done.</summary>
  private static AgentResponseUpdate Failure(string code, string message) =>
      new(ChatRole.Assistant, $"[{code}] {message}")
      {
        Contents = [new ErrorContent(message) { ErrorCode = code }],
      };
}
