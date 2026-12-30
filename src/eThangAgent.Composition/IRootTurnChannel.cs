using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Transport.ACL;

namespace eThangAgent.Composition;

/// <summary>The app-facing port for one conversation's root turn (spec D6). The app runs
///     NO agent work: a turn travels to this conversation's host process and its events
///     stream back, so the rendered surface is unchanged while the agent itself lives
///     elsewhere.
/// <para>WHY A PORT AND NOT THE RUNTIME ITSELF: the view-model is a UI concern and the wire
///     runtime is a transport concern. A session container with no wire runtime (a headless
///     or test host that deliberately opted into the in-process runtime) has no channel at
///     all, which is exactly how the app decides that a turn must go out of process — the
///     presence of the channel IS the decision, never a flag that can drift from it.</para>
/// <para>CONTRACT: the implementation mints a fresh generation per turn and delivers an
///     event only when both the turn id and the generation match the live turn, so a stale
///     settle from a timed-out predecessor can never complete the current turn. Every
///     failure is a typed <see cref="Result{T}"/> value — a host that never answers fails
///     <c>TurnUnaddressable</c> on the idle bound, so a turn can never hang. The idle bound
///     measures LIVENESS: the host heartbeats while a turn is quiet (2026-10-22), so a long
///     script is not mistaken for a dead host, and a turn the app gives up on is stopped on
///     the host so the session keeps working.</para></summary>
public interface IRootTurnChannel
{
  /// <summary>Sends one root turn and routes its events, in arrival order, to
  ///     <paramref name="onEvent"/>. The returned value is the turn's settled payload: the
  ///     answer, or the host's <c>Error [&lt;code&gt;]: &lt;message&gt;</c> line for a turn the
  ///     host itself refused or faulted. A transport-level failure is a failed Result whose
  ///     error code names the fault.</summary>
  Task<Result<string>> SendRootTurnAsync(RootTurnRequest request, Action<RootTurnEvent> onEvent,
      CancellationToken ct = default);

  /// <summary>Sends one plan-mode change to the conversation host, which applies it to its
  ///     own session flag and persists it. Awaiting the result orders a following turn behind
  ///     the change; false means the host could not be reached.</summary>
  Task<bool> SetPlanModeAsync(bool enabled, CancellationToken ct = default);

  /// <summary>Interrupts one live root turn IN THE HOST. Cancelling the send token alone only
  ///     abandons the caller's local wait: the host keeps executing the turn, keeps growing
  ///     its conversation, and persists a turn the user stopped. A stop button must do both.</summary>
  void InterruptRootTurn(string turnId);

  /// <summary>Re-establishes this conversation's connection to its host after a
  ///     transport-level failure, so the turn that failed <c>HostUnavailable</c> can be sent
  ///     again. True when a connection is live as a result, false when the host could not be
  ///     reached and nothing was sent.
  ///     <para>IDEMPOTENT: a reconnect against a host that is already alive opens no second
  ///     process and does not replace a live connection, so a caller may ask any number of
  ///     times. A caller's own cancellation is a <see cref="Result{T}"/> failure, never an
  ///     escaped exception: the turn loop reads this on a turn that is already failing.</para>
  ///     </summary>
  /// <param name="ct">The caller's stop. A cancelled reconnect asks for no work.</param>
  Task<Result<bool>> ReconnectAsync(CancellationToken ct = default);

  /// <summary>Delivers one steering message to the LIVE root turn IN THE HOST (issue #253).
  ///     <para>WHY THE WIRE: the app's own container runs no agent work (spec D6), so its
  ///     steering inbox is a mailbox nothing drains — a message typed mid-turn was queued in
  ///     the wrong process and never reached the model. The host delivers into the ROOT
  ///     container's inbox, which is the box the root loop drains.</para>
  ///     <para>Best-effort by contract, like the session answer above: a lost steer surfaces
  ///     as the model simply not seeing it, never as a fault on the UI thread.</para></summary>
  void SteerRootTurn(string turnId, string text, Guid messageId);

  /// <summary>Delivers one steering message to an AGENT running in its own host (issue #330).
  ///     <para>WHY ON THIS PORT: the cell that shows such an agent has no container of its own,
  ///     and this channel is the container-side seam that already speaks to the host where the
  ///     agent runs. Steering an agent and answering a session-request are the same question -
  ///     'say something to the process that owns the work' - so they ride one port rather than
  ///     a second channel that could disagree about which connection it is on.</para>
  ///     <para>ADDRESSED BY AGENT ID: a launched host serves exactly one agent, so the id is the
  ///     whole address and no turn identity crosses the wire.</para>
  ///     <para>THE RESULT IS THE HOST'S ANSWER, awaited: the human typed the message, so a
  ///     refusal (no live run, a full or closed mailbox, a host that never answers) comes back
  ///     as a typed failure the cell renders. A fire-and-forget steer would be
  ///     indistinguishable from a slow agent.</para></summary>
  /// <param name="agentId">The agent whose mailbox the message belongs in.</param>
  /// <param name="text">The message text.</param>
  /// <param name="messageId">The identity the app pinned its echo under.</param>
  Task<Result<bool>> SteerAgentAsync(AgentId agentId, string text, Guid messageId);

  /// <summary>Answers one <c>session-request</c> (issue #234): the new session's id, or the
  ///     typed failure the app refused with. The host's launch (a chain launch or a model's
  ///     own) is BLOCKED awaiting this answer, so every request must be
  ///     answered exactly once — a silent drop leaves the tool waiting out its own budget.
  ///     Fire-and-forget by contract: a lost answer surfaces on the host as the request's
  ///     own timeout, never here. A channel with no live connection drops it, which is
  ///     exactly the case where no request can be pending either.</summary>
  void SendSessionResponse(string requestId, string? sessionId, string? errorCode, string? errorMessage);
}

/// <summary>The production adapter: forwards to the conversation's wire runtime
///     (<see cref="RemoteAgentRuntime.SendRootTurnAsync"/>), which owns the turn identity,
///     the settle matching, and the idle/ceiling bounds.</summary>
public sealed class RemoteRootTurnChannel(RemoteAgentRuntime runtime,
    Func<RemoteHostSupervisor>? supervisor = null) : IRootTurnChannel
{
  private readonly RemoteAgentRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));

  // The supervisor this runtime was attached through, or null when the container wired no
  // reconnect path (a headless host, or a rig that only ever sends). Null makes a reconnect an
  // honest failure rather than a second way to launch a host. Resolved per reconnect rather
  // than held: the supervisor keys its pipe name on the conversation id, which is published
  // after this port is constructed.
  private readonly Func<RemoteHostSupervisor>? _supervisor = supervisor;

  /// <inheritdoc />
  public Task<Result<string>> SendRootTurnAsync(RootTurnRequest request, Action<RootTurnEvent> onEvent,
      CancellationToken ct = default)
      => _runtime.SendRootTurnAsync(request, onEvent, ct);

  /// <inheritdoc />
  public async Task<Result<bool>> ReconnectAsync(CancellationToken ct = default)
  {
    if (_supervisor is null)
    {
      return Result.Failure<bool>(new DomainError("HostUnavailable",
          "this channel has no host supervisor to reconnect through."));
    }

    RemoteHostSupervisor attached = _supervisor();

    if (ct.IsCancellationRequested)
    {
      return Result.Failure<bool>(new DomainError("TurnCancelled", "the turn was stopped."));
    }

    try
    {
      // The SAME runtime this channel was built over: a reconnect that resolved a second one
      // would move the turn onto a connection the rest of this container knows nothing about.
      _ = await attached.AttachAsync(_runtime, ct).ConfigureAwait(false);
      return Result.Success(!_runtime.HostLost);
    }
    // Named decision (CA1031): every way an attach fails is a host this caller could not
    // reach, and the turn loop reads that as a typed failure rather than a fault.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      return Result.Failure<bool>(new DomainError("HostUnavailable",
          "the conversation host could not be reconnected: " + ex.Message));
    }
#pragma warning restore CA1031 // Do not catch general exception types
  }

  /// <inheritdoc />
  public Task<bool> SetPlanModeAsync(bool enabled, CancellationToken ct = default)
      => _runtime.SetPlanModeAsync(enabled, ct);

  /// <inheritdoc />
  public void InterruptRootTurn(string turnId) => _runtime.InterruptRootTurn(turnId);

  /// <inheritdoc />
  public void SteerRootTurn(string turnId, string text, Guid messageId)
      => _runtime.SteerRootTurn(turnId, text, messageId);

  /// <inheritdoc />
  public Task<Result<bool>> SteerAgentAsync(AgentId agentId, string text, Guid messageId)
      => _runtime.SteerAgentAsync(agentId, text, messageId);

  /// <inheritdoc />
  public void SendSessionResponse(string requestId, string? sessionId, string? errorCode, string? errorMessage)
      => _runtime.SendSessionResponse(requestId, sessionId, errorCode, errorMessage);
}
