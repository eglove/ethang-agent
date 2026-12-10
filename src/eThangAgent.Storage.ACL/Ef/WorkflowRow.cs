namespace eThangAgent.Storage.ACL.Ef;

public sealed class WorkflowRow
{
  public int Id { get; set; }

  public string WorkspaceId { get; set; } = null!;

  public string Name { get; set; } = null!;

  public string? Description { get; set; }

  public string Yaml { get; set; } = null!;

  public int Version { get; set; }

  public string? EvidenceJson { get; set; }

  public int MaxConcurrency { get; set; }

  public DateTimeOffset CreatedAt { get; set; }

  public DateTimeOffset UpdatedAt { get; set; }

  public string? ScriptPath { get; set; }

  public ICollection<WorkflowReviewRow> WorkflowReviews { get; } = [];

  public ICollection<WorkflowRunRow> WorkflowRuns { get; } = [];
}
