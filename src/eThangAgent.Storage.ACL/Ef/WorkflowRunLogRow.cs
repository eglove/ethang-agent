namespace eThangAgent.Storage.ACL.Ef;

public sealed class WorkflowRunLogRow
{
  public int Id { get; set; }

  public int RunId { get; set; }

  public DateTimeOffset At { get; set; }

  public string Kind { get; set; } = null!;

  public string Text { get; set; } = null!;

  public string? StepId { get; set; }

  public WorkflowRunRow Run { get; set; } = null!;
}
