namespace eThangAgent.Storage.ACL.Ef;

public sealed class WorkflowRunRow
{
  public int Id { get; set; }

  public string WorkspaceId { get; set; } = null!;

  public int WorkflowId { get; set; }

  public int DefinitionVersion { get; set; }

  public string Status { get; set; } = null!;

  public DateTimeOffset? StartedAt { get; set; }

  public DateTimeOffset? EndedAt { get; set; }

  public string? SessionId { get; set; }

  public string? ScriptFingerprint { get; set; }

  public string? ExitValue { get; set; }

  public WorkflowRow Workflow { get; set; } = null!;

  public ICollection<WorkflowNodeRow> WorkflowNodes { get; } = [];

  public ICollection<WorkflowRunLogRow> WorkflowRunLogs { get; } = [];

  public ICollection<WorkflowStepRow> WorkflowSteps { get; } = [];
}
