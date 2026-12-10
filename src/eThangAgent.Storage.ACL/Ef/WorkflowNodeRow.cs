namespace eThangAgent.Storage.ACL.Ef;

public sealed class WorkflowNodeRow
{
  public int RunId { get; set; }

  public string ActionId { get; set; } = null!;

  public string Status { get; set; } = null!;

  public DateTimeOffset? StartedAt { get; set; }

  public DateTimeOffset? EndedAt { get; set; }

  public string? Detail { get; set; }

  public WorkflowRunRow Run { get; set; } = null!;
}
