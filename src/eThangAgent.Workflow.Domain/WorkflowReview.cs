using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain;

/// <summary>A persisted workflow review: which workflow, which version it judged, the verdict,
///     the rubric scores, the cited findings, who reviewed, and when.
///     <para>KEYED ON WORKFLOW ID PLUS THE JUDGED VERSION. A verdict about version 3 must stay
///     distinguishable from a verdict about version 7 after the author revises, otherwise a
///     stale approve silently covers content nobody reviewed. The definition already carries its
///     version, so the key needs no new state on the aggregate.</para>
///     <para>THE REVIEWER IS A SESSION, not an agent: every agent IS a session, and a session id
///     is what makes the review resumable and inspectable. The model id is recorded beside it
///     because the same session can be resumed on a different model, and a verdict's provenance
///     is part of the verdict.</para>
///     <para>APPEND-ONLY. A review is a historical fact - there is no update operation, and
///     revising a verdict would mean recording a new review of the version as it now stands.
///     </para>
///     <para>VALIDATION IS A METHOD, NOT A CONSTRUCTOR, because the store rehydrates this record
///     from a row it already trusts, so construction must not be able to fail, while a WRITE
///     must. <see cref="Validate"/> is the write-time gate and the store calls it before
///     inserting, which is what makes 'rejected at write time' true of a record a caller
///     assembled by hand rather than through a factory.</para></summary>
/// <param name="Id">The store-assigned id; 0 on a record that has not been saved.</param>
/// <param name="WorkflowId">The workflow that was judged.</param>
/// <param name="WorkflowVersion">The exact definition version the reviewer saw.</param>
/// <param name="Verdict">What the reviewer concluded.</param>
/// <param name="ReviewerSessionId">The session that produced the verdict.</param>
/// <param name="ReviewerModel">The model that session ran on.</param>
/// <param name="Scores">The four rubric dimensions.</param>
/// <param name="Findings">The cited findings; empty is legal for a clean approve.</param>
/// <param name="Notes">Optional free-text context from the reviewer.</param>
/// <param name="CreatedAt">When the review was recorded.</param>
public sealed record WorkflowReview(
    int Id,
    int WorkflowId,
    int WorkflowVersion,
    WorkflowReviewVerdict Verdict,
    string? ReviewerSessionId,
    string? ReviewerModel,
    WorkflowReviewScores Scores,
    IReadOnlyList<WorkflowReviewFinding> Findings,
    string? Notes,
    DateTimeOffset CreatedAt)
{
  /// <summary>Builds an UNSAVED review (id 0).
  ///     <para>This factory does NOT validate: <see cref="Validate"/> is the single gate, called
  ///     by the store at write time. Two gates would be two copies of one rule, and the one that
  ///     matters is the one every write goes through - including a record a caller assembled
  ///     directly.</para></summary>
  /// <param name="draft">The review as the caller assembled it; its Id is ignored.</param>
  public static WorkflowReview New(WorkflowReview draft)
  {
    ArgumentNullException.ThrowIfNull(draft);
    return draft with { Id = 0, Findings = [.. draft.Findings ?? []] };
  }

  /// <summary>True when this verdict lets the work advance: approve, or approve-with-conditions.
  ///     </summary>
  public bool IsApproval =>
      Verdict is WorkflowReviewVerdict.Approve or WorkflowReviewVerdict.ApproveWithConditions;

  /// <summary>The write-time gate: every required field is present, the verdict is a defined
  ///     member, the scores are non-negative, and every finding cites something. Returns the
  ///     first refusal as a typed <see cref="DomainError"/> so the store can hand it back through
  ///     <see cref="Result{T}"/> without throwing.
  ///     <para>FINDINGS ARE CHECKED ONE BY ONE and the refusal names the offender's index, so a
  ///     caller with twelve findings is not told only that 'something' was uncited.</para>
  ///     <para>THE GUARDS ARE SEPARATE METHODS rather than one expression: each answers a
  ///     different question, and a single chained conditional would be unreadable at this length.
  ///     </para></summary>
  public Result<WorkflowReview> Validate() =>
      RefusalFor() is { } refusal ? Result.Failure<WorkflowReview>(refusal) : Result.Success(this);

  /// <summary>The first reason this review cannot be written, or null when it can, in the order
  ///     the rules are stated.</summary>
  private DomainError? RefusalFor() => IdRefusal()
      ?? VerdictRefusal()
      ?? ProvenanceRefusal()
      ?? ScoreRefusal()
      ?? FindingRefusal();

  private DomainError? IdRefusal() => WorkflowId <= 0 ? WorkflowRefusal() : VersionRefusal();

  private DomainError WorkflowRefusal() => Refuse("WorkflowNotFound",
      $"a review must name the workflow it judged; {WorkflowId} is not a workflow id.");

  private DomainError? VersionRefusal() => WorkflowVersion <= 0
      ? Refuse("InvalidWorkflowVersion",
          $"a review must name the workflow version it judged; {WorkflowVersion} is not a version.")
      : null;

  private DomainError? VerdictRefusal() => WorkflowReviewVerdictCodec.IsDefined(Verdict)
      ? null
      : Refuse("UnknownVerdict",
          $"'{(int)Verdict}' is not a workflow review verdict; the allowed values are "
          + string.Join(", ", WorkflowReviewVerdictCodec.Tokens) + ".");

  /// <summary>The session is required and the model is not, because the two are known
  ///     differently: every review is produced by a session the harness launched, while the model
  ///     that served it is a property of that session's configuration and may be unknown to the
  ///     caller. Recording a blank model is honest; refusing the verdict for want of one would make
  ///     a review impossible on a host that cannot report it.</summary>
  private DomainError? ProvenanceRefusal() => string.IsNullOrWhiteSpace(ReviewerSessionId)
      ? Refuse("MissingReviewerSession",
          "a review must name the session that produced it, or its verdict has no provenance.")
      : null;

  private DomainError? ScoreRefusal() => WorkflowReviewScores.RefusalFor(
      Scores.RequirementCoverage, Scores.Testability, Scores.BlastRadius, Scores.StepDesign);

  private DomainError? FindingRefusal()
  {
    for (int i = 0; i < Findings.Count; i++)
    {
      if (!Findings[i].IsWellFormed)
      {
        return Refuse("UncitedFinding", $"finding {i}: " + Describe(Findings[i]));
      }
    }

    return null;
  }

  private static string Describe(WorkflowReviewFinding finding) =>
      string.IsNullOrWhiteSpace(finding.Text)
          ? "the finding says nothing."
          : WorkflowReviewFinding.MissingCitation(finding.Text).Message;

  private static DomainError Refuse(string code, string message) => new(code, message);
}
