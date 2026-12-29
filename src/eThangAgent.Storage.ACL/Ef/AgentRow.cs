namespace eThangAgent.Storage.ACL.Ef;

public sealed class AgentRow
{
  public string Id { get; set; } = null!;

  public string? ParentId { get; set; }

  public int? Depth { get; set; }

  public int Status { get; set; }

  public int? FailureReason { get; set; }

  public string ModelUsed { get; set; } = null!;

  public string? Label { get; set; }

  public string TaskPrompt { get; set; } = null!;

  public DateTimeOffset CreatedAt { get; set; }

  public DateTimeOffset? CompletedAt { get; set; }

  public string? FinalReport { get; set; }

  public string? WorkspaceId { get; set; }

  public string? Provider { get; set; }

  public int Attempts { get; set; }

  public int? Phase { get; set; }

  public string? Contract { get; set; }

  public string? Title { get; set; }

  public bool PlanMode { get; set; }
}
