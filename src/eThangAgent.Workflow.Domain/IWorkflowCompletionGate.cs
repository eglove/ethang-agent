using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain;

/// <summary>The question a session node asks before it counts as done: may this session's work be
///     declared complete?
///     <para>THE GATE IS ASKED, NOT IMPLEMENTED, HERE. Whether a session's evidence is current is a
///     question about a shell ledger and a workspace snapshot, and neither belongs in the domain
///     that models a graph; the composition root adapts the real gate to this port.</para>
///     <para>A REFUSAL IS A FAILURE CARRYING ITS CODE. The code is what a caller branches on and
///     what the node's failure reports, so it crosses this seam as a
///     <see cref="DomainError"/> rather than as a sentence a caller would have to parse.
///     </para>
///     <para>THE GATE IS CONSULTED ONLY FOR A SESSION THAT SETTLED AS DONE. A session that failed
///     already fails its node, and a gate asked about it would report a second, unrelated reason.
///     </para></summary>
public interface IWorkflowCompletionGate
{
  /// <summary>Answers whether the session <paramref name="sessionId"/> ran may be counted as
  ///     complete.</summary>
  /// <param name="sessionId">The session that ran the node. Non-blank.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<bool>> EvaluateAsync(string sessionId, CancellationToken ct = default);
}
