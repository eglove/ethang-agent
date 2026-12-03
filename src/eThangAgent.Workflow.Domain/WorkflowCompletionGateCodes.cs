namespace eThangAgent.WorkflowDomain;

/// <summary>The codes a completion gate refusal carries, so a caller branches on a name rather
///     than on a sentence.
///     <para>THE SAME NAME THE PLAN SYSTEM USED, because it is the same refusal: a session that
///     settled without a fresh passing command has not finished its work, and a workflow that
///     renamed the code would make one refusal look like two.</para></summary>
public static class WorkflowCompletionGateCodes
{
  /// <summary>The session's evidence is missing, failed, or older than the newest workspace
  ///     change.</summary>
  public const string NotFresh = "CompletionGateNotFresh";
}
