namespace eThangAgent.Storage.ACL.Ef;

public sealed class WorkflowReviewRow
{
  public int Id { get; set; }

  public int WorkflowId { get; set; }

  public int WorkflowVersion { get; set; }

  public string Verdict { get; set; } = null!;

  public string ReviewerSessionId { get; set; } = null!;

  public string? ReviewerModel { get; set; }

  public int RequirementCoverage { get; set; }

  public int Testability { get; set; }

  public int BlastRadius { get; set; }

  public int StepDesign { get; set; }

  public string FindingsJson { get; set; } = null!;

  public string? Notes { get; set; }

  public DateTimeOffset CreatedAt { get; set; }

  public WorkflowRow Workflow { get; set; } = null!;
}
