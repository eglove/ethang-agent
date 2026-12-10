namespace eThangAgent.Storage.ACL.Ef;

public sealed class TransitionRow
{
  public string Id { get; set; } = null!;

  public string WorkspaceId { get; set; } = null!;

  public string FromState { get; set; } = null!;

  public string ToState { get; set; } = null!;

  public string Summary { get; set; } = null!;

  public string EvidenceJson { get; set; } = null!;

  public string Status { get; set; } = null!;

  public DateTimeOffset CreatedAt { get; set; }
}
