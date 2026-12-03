using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain.Tests;

/// <summary>The review record: the verdict codec, the write-time gate, and the cited-finding rule.
///     <para>THE GATE IS THE RECORD'S, NOT THE PROVIDER'S. A store rehydrates a row it already
///     trusts, so construction cannot fail; a WRITE must, and <c>Validate</c> is what every write
///     goes through - including a record a caller assembled by hand.</para></summary>
public sealed class WorkflowReviewTests
{
  private static readonly DateTimeOffset Clock = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

  private static WorkflowReview Draft(WorkflowReviewVerdict verdict,
      IReadOnlyList<WorkflowReviewFinding>? findings = null) =>
      new(0, 1, 3, verdict, "session-1", "model-1", new WorkflowReviewScores(4, 3, 2, 5),
          findings ?? [], null, Clock);

  private static WorkflowReviewFinding Cited(string text, string citation)
  {
    Result<WorkflowReviewFinding> finding = WorkflowReviewFinding.Create(text, citation);
    Assert.True(finding.IsSuccess, finding.Error?.Message ?? "expected a well-formed finding");
    return finding.Value;
  }

  // ---- the verdict codec ---------------------------------------------------

  [Theory]
  [InlineData(WorkflowReviewVerdict.Approve, "approve")]
  [InlineData(WorkflowReviewVerdict.Deny, "deny")]
  [InlineData(WorkflowReviewVerdict.ApproveWithConditions, "approve-with-conditions")]
  public void TheCodec_RoundTripsEveryVerdict(WorkflowReviewVerdict verdict, string token)
  {
    Assert.Equal(token, WorkflowReviewVerdictCodec.Encode(verdict));
    Result<WorkflowReviewVerdict> decoded = WorkflowReviewVerdictCodec.Decode(token);
    Assert.True(decoded.IsSuccess);
    Assert.Equal(verdict, decoded.Value);
  }

  /// <summary>A case-insensitive match would be a silent coercion at a boundary that must be
  ///     exact, and a blank value must never read as an approve.</summary>
  [Theory]
  [InlineData("Approve")]
  [InlineData("approved")]
  [InlineData("")]
  [InlineData(null)]
  public void TheCodec_RefusesAnythingElse_NamingWhatItSaw(string? token)
  {
    Result<WorkflowReviewVerdict> decoded = WorkflowReviewVerdictCodec.Decode(token);

    Assert.False(decoded.IsSuccess);
    Assert.Equal("UnknownVerdict", decoded.Error.Code);
  }

  // ---- findings ------------------------------------------------------------

  [Fact]
  public void AFinding_WithTextAndCitation_IsWellFormed()
  {
    Result<WorkflowReviewFinding> finding = WorkflowReviewFinding.Create("  the graph is unclear  ",
        "  node_3  ");

    Assert.True(finding.IsSuccess);
    Assert.Equal("the graph is unclear", finding.Value.Text);
    Assert.Equal("node_3", finding.Value.Citation);
    Assert.True(finding.Value.IsWellFormed);
  }

  [Fact]
  public void AFinding_WithNoCitation_IsRefused()
  {
    Result<WorkflowReviewFinding> finding = WorkflowReviewFinding.Create("the graph is unclear", " ");

    Assert.False(finding.IsSuccess);
    Assert.Equal("UncitedFinding", finding.Error.Code);
    Assert.Contains("the graph is unclear", finding.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void AFinding_WithNoText_IsRefused()
  {
    Result<WorkflowReviewFinding> finding = WorkflowReviewFinding.Create(null, "node_3");

    Assert.False(finding.IsSuccess);
    Assert.Equal("UncitedFinding", finding.Error.Code);
  }

  // ---- scores --------------------------------------------------------------

  [Fact]
  public void Scores_OfNonNegativeIntegers_AreWellFormed()
  {
    Result<WorkflowReviewScores> scores = WorkflowReviewScores.Create(0, 1, 2, 3);

    Assert.True(scores.IsSuccess);
    Assert.True(scores.Value.IsWellFormed);
  }

  [Theory]
  [InlineData(-1, 0, 0, 0, "requirement coverage")]
  [InlineData(0, -1, 0, 0, "testability")]
  [InlineData(0, 0, -1, 0, "blast radius")]
  [InlineData(0, 0, 0, -1, "node design")]
  public void Scores_WithANegativeDimension_AreRefused_NamingIt(int coverage, int testability,
      int blastRadius, int stepDesign, string dimension)
  {
    Result<WorkflowReviewScores> scores =
        WorkflowReviewScores.Create(coverage, testability, blastRadius, stepDesign);

    Assert.False(scores.IsSuccess);
    Assert.Equal("InvalidRubricScore", scores.Error.Code);
    Assert.Contains(dimension, scores.Error.Message, StringComparison.Ordinal);
  }

  // ---- the write-time gate -------------------------------------------------

  [Fact]
  public void AWellFormedReview_PassesTheGate()
  {
    Result<WorkflowReview> validated = Draft(WorkflowReviewVerdict.Approve).Validate();

    Assert.True(validated.IsSuccess);
  }

  [Fact]
  public void AReview_OfNoWorkflow_IsRefused()
  {
    Result<WorkflowReview> validated = (Draft(WorkflowReviewVerdict.Approve) with { WorkflowId = 0 })
        .Validate();

    Assert.False(validated.IsSuccess);
    Assert.Equal("WorkflowNotFound", validated.Error.Code);
  }

  [Fact]
  public void AReview_OfNoVersion_IsRefused()
  {
    Result<WorkflowReview> validated =
        (Draft(WorkflowReviewVerdict.Approve) with { WorkflowVersion = 0 }).Validate();

    Assert.False(validated.IsSuccess);
    Assert.Equal("InvalidWorkflowVersion", validated.Error.Code);
  }

  [Fact]
  public void AReview_WithNoReviewerSession_IsRefused()
  {
    Result<WorkflowReview> validated =
        (Draft(WorkflowReviewVerdict.Approve) with { ReviewerSessionId = " " }).Validate();

    Assert.False(validated.IsSuccess);
    Assert.Equal("MissingReviewerSession", validated.Error.Code);
  }

  /// <summary>The model is optional: it is a property of the session's configuration, and a host
  ///     that cannot report it must still be able to record a verdict.</summary>
  [Fact]
  public void AReview_WithNoReviewerModel_PassesTheGate()
  {
    Result<WorkflowReview> validated =
        (Draft(WorkflowReviewVerdict.Approve) with { ReviewerModel = null }).Validate();

    Assert.True(validated.IsSuccess);
  }

  [Fact]
  public void AReview_WithAnUndefinedVerdict_IsRefused()
  {
    Result<WorkflowReview> validated =
        Draft((WorkflowReviewVerdict)99).Validate();

    Assert.False(validated.IsSuccess);
    Assert.Equal("UnknownVerdict", validated.Error.Code);
  }

  /// <summary>The refusal names the offender's index, so a reviewer with twelve findings is not
  ///     told only that 'something' was uncited.</summary>
  [Fact]
  public void AReview_WithAnUncitedFinding_IsRefused_NamingItsIndex()
  {
    WorkflowReview review = Draft(WorkflowReviewVerdict.Deny,
    [
        Cited("the first finding is fine", "R1"),
        new WorkflowReviewFinding("this one cites nothing", " "),
    ]);

    Result<WorkflowReview> validated = review.Validate();

    Assert.False(validated.IsSuccess);
    Assert.Equal("UncitedFinding", validated.Error.Code);
    Assert.Contains("finding 1", validated.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void AReview_WithANegativeScore_IsRefused()
  {
    Result<WorkflowReview> validated = (Draft(WorkflowReviewVerdict.Approve) with
    {
      Scores = new WorkflowReviewScores(4, -2, 2, 5),
    }).Validate();

    Assert.False(validated.IsSuccess);
    Assert.Equal("InvalidRubricScore", validated.Error.Code);
  }

  // ---- the record's own answers --------------------------------------------

  [Theory]
  [InlineData(WorkflowReviewVerdict.Approve, true)]
  [InlineData(WorkflowReviewVerdict.ApproveWithConditions, true)]
  [InlineData(WorkflowReviewVerdict.Deny, false)]
  public void IsApproval_IsTrueForTheTwoApprovingVerdicts(WorkflowReviewVerdict verdict,
      bool approval) =>
      Assert.Equal(approval, Draft(verdict).IsApproval);

  [Fact]
  public void New_ClearsTheIdAndKeepsTheFindings()
  {
    WorkflowReview draft = Draft(WorkflowReviewVerdict.Approve, [Cited("a finding", "R2")]);
    WorkflowReview saved = WorkflowReview.New(draft with { Id = 12 });

    Assert.Equal(0, saved.Id);
    _ = Assert.Single(saved.Findings);
  }
}
