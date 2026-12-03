using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain;

/// <summary>One cited finding from a workflow review.
///     <para>A FINDING THAT CITES NOTHING IS NOT A FINDING. 'the graph is unclear' cannot be
///     acted on or audited, while 'the node at position 3 has no acceptance criterion' can. The
///     citation is what makes the note actionable, so it is REQUIRED - checked by
///     <see cref="Create"/> and again by <see cref="WorkflowReview.Validate"/> at write time,
///     because a default would let an uncited finding into the record and make the rule
///     unenforceable afterwards.</para>
///     <para>THE CITATION IS NOT PARSED. It names a requirement id or a node's action id, and
///     which of the two it is belongs to the document it cites, not to this record.</para>
///     <para>A NULL ARGUMENT IS A BLANK ONE, not a programmer error. The realistic caller is a
///     model filling a JSON payload, so a missing key arrives as null and earns the same typed
///     refusal an empty string does.</para></summary>
/// <param name="Text">What the reviewer observed.</param>
/// <param name="Citation">The requirement id or action id the finding is about.</param>
public sealed record WorkflowReviewFinding(string Text, string Citation)
{
  /// <summary>Builds a finding, refusing a blank text or a blank citation with a typed
  ///     <c>UncitedFinding</c> error naming which half was missing.</summary>
  /// <param name="text">What the reviewer observed.</param>
  /// <param name="citation">The requirement id or action id it is about.</param>
  public static Result<WorkflowReviewFinding> Create(string? text, string? citation)
  {
    string said = text ?? string.Empty;
    string cites = citation ?? string.Empty;
    return RefusalFor(said, cites) is { } refusal
        ? Result.Failure<WorkflowReviewFinding>(refusal)
        : Result.Success(new WorkflowReviewFinding(said.Trim(), cites.Trim()));
  }

  /// <summary>True when this finding says something AND cites something. The single predicate
  ///     <see cref="Create"/> and <see cref="WorkflowReview.Validate"/> both read, so the rule
  ///     has one home and a hand-built record cannot dodge it.</summary>
  public bool IsWellFormed =>
      !string.IsNullOrWhiteSpace(Text) && !string.IsNullOrWhiteSpace(Citation);

  internal static DomainError MissingText { get; } = new("UncitedFinding",
      "a finding must say what the reviewer observed; the text was empty.");

  internal static DomainError MissingCitation(string text) => new("UncitedFinding",
      $"the finding '{text.Trim()}' cites nothing; name a requirement id or a node action id, "
      + "or it cannot be acted on or audited.");

  private static DomainError? RefusalFor(string text, string citation) => (text, citation) switch
  {
    _ when string.IsNullOrWhiteSpace(text) => MissingText,
    _ when string.IsNullOrWhiteSpace(citation) => MissingCitation(text),
    _ => null,
  };
}

/// <summary>The four rubric dimensions a workflow review scores: requirement coverage,
///     testability, blast radius, and node design.
///     <para>NAMED DIMENSIONS, NOT A FREE-TEXT SCORE. Named dimensions are what a rubric-scored
///     judge is for: they can be compared across reviews and trended, which free text cannot.
///     </para>
///     <para>THE SCALE IS THE RUBRIC'S, NOT THE RECORD'S. Only non-negativity is enforced here,
///     because that is the one thing the record can know without owning the rubric: pinning a
///     1..5 range in the schema would make the record the authority on the scale the review skill
///     defines.</para></summary>
/// <param name="RequirementCoverage">How completely the workflow covers its requirements.</param>
/// <param name="Testability">How checkable its nodes are.</param>
/// <param name="BlastRadius">How much of the workspace the workflow touches.</param>
/// <param name="StepDesign">Whether each node states what must be observably true rather than a
///     procedure to follow.</param>
public sealed record WorkflowReviewScores(int RequirementCoverage, int Testability,
    int BlastRadius, int StepDesign)
{
  /// <summary>Builds a score set, refusing any negative dimension with a typed
  ///     <c>InvalidRubricScore</c> error naming the dimension and the value.</summary>
  /// <param name="requirementCoverage">How completely the workflow covers its requirements.</param>
  /// <param name="testability">How checkable its nodes are.</param>
  /// <param name="blastRadius">How much of the workspace the workflow touches.</param>
  /// <param name="stepDesign">Whether each node states what must be observably true.</param>
  public static Result<WorkflowReviewScores> Create(int requirementCoverage, int testability,
      int blastRadius, int stepDesign) =>
      RefusalFor(requirementCoverage, testability, blastRadius, stepDesign) is { } refusal
          ? Result.Failure<WorkflowReviewScores>(refusal)
          : Result.Success(new WorkflowReviewScores(requirementCoverage, testability, blastRadius,
              stepDesign));

  /// <summary>True when every dimension is non-negative - the predicate
  ///     <see cref="WorkflowReview.Validate"/> reads at write time.</summary>
  public bool IsWellFormed =>
      RequirementCoverage >= 0 && Testability >= 0 && BlastRadius >= 0 && StepDesign >= 0;

  internal static DomainError? RefusalFor(int coverage, int testability, int blastRadius,
      int stepDesign) =>
      (coverage, testability, blastRadius, stepDesign) switch
      {
        _ when coverage < 0 => Negative("requirement coverage", coverage),
        _ when testability < 0 => Negative("testability", testability),
        _ when blastRadius < 0 => Negative("blast radius", blastRadius),
        _ when stepDesign < 0 => Negative("node design", stepDesign),
        _ => null,
      };

  internal static DomainError Negative(string dimension, int value) => new("InvalidRubricScore",
      $"the {dimension} score is {value}; a rubric score cannot be negative.");
}
