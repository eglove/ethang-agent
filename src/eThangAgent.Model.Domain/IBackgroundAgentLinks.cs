using eThangAgent.SharedKernel;

namespace eThangAgent.ModelDomain;

/// <summary>Records that one session was started in the background by another, so the spend
///     it records rolls into the requesting session's statusline after a reopen.
///     <para>IT IS A ROLLUP LINK AND NOTHING ELSE. It carries no ownership, no nesting fact and
///     no ordering: the background agent is an ordinary session row, and the only question this
///     record answers is which statusline its spend belongs to. The read side is
///     <see cref="IUsageQueries.SessionSummaryAsync"/>, which sums a session's own rows and
///     the rows of the sessions linked to it.</para></summary>
public interface IBackgroundAgentLinks
{
  /// <summary>Records one background agent's link to the session that started it. The link is
  ///     keyed by the background agent's own session id, so recording one agent twice is the
  ///     same link rather than a second one.</summary>
  /// <param name="parentSessionId">The session whose statusline the spend rolls into.</param>
  /// <param name="agentSessionId">The background agent's session.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<bool>> RecordAsync(string parentSessionId, string agentSessionId,
      CancellationToken ct = default);
}
