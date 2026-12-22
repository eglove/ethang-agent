namespace eThangAgent.Storage.ACL.Ef;

/// <summary>One background agent's link to the session that started it: the row the statusline
///     rollup walks so a background agent's spend counts toward the agent the user is looking
///     at. Keyed by the background agent's own session id, so an agent has at most one link.
///     </summary>
public sealed class BackgroundAgentRow
{
  public string AgentSessionId { get; set; } = null!;

  public string ParentSessionId { get; set; } = null!;

  public DateTimeOffset CreatedAt { get; set; }
}
