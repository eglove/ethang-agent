namespace eThangAgent.Storage.ACL.Ef;

public sealed class WorkflowStepRow
{
  public int RunId { get; set; }

  public string StepId { get; set; } = null!;

  public string Kind { get; set; } = null!;

  public string Status { get; set; } = null!;

  public string? ValueJson { get; set; }

  public DateTimeOffset? StartedAt { get; set; }

  public DateTimeOffset? EndedAt { get; set; }

  public string? Detail { get; set; }

  public int Ordinal { get; set; }

  public WorkflowRunRow Run { get; set; } = null!;
}
