namespace eThangAgent.WorkflowDomain;

/// <summary>What a settled session node reports back: which session ran, how it settled, and what
///     it said.
///     <para>THE REPORT IS THE NODE'S OUTPUT, so a later node reads it as the value the previous
///     node produced. A session that settled without a report still settles the node - the
///     absence is visible in <see cref="Report"/> rather than hidden.</para>
///     <para>THE STATUS IS THE NODE'S STATUS. A session that failed settles its node as
///     <see cref="WorkflowNodeStatus.Failed"/> and fails the run, naming both the action id and
///     the session id.</para></summary>
/// <param name="SessionId">The session that ran the node. Non-blank.</param>
/// <param name="Status">How the node settled.</param>
/// <param name="Report">What the session reported, or null when it reported nothing.</param>
public sealed record WorkflowSessionOutcome(
    string SessionId,
    WorkflowNodeStatus Status,
    string? Report)
{
  /// <summary>Builds an outcome, refusing a blank session id or an undefined status.</summary>
  /// <param name="sessionId">The session that ran the node.</param>
  /// <param name="status">How the node settled.</param>
  /// <param name="report">What the session reported, or null.</param>
  public static WorkflowSessionOutcome Of(string? sessionId, WorkflowNodeStatus status, string? report)
  {
    string id = string.IsNullOrWhiteSpace(sessionId)
        ? throw new WorkflowInputException(
            "a session outcome needs a session id; the session id was blank.")
        : sessionId;
    return new WorkflowSessionOutcome(id, WorkflowNodeStatuses.Require(status), report);
  }

  /// <summary>True when the session settled as done.</summary>
  public bool IsSuccess => Status == WorkflowNodeStatus.Succeeded;
}
