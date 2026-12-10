namespace eThangAgent.Storage.ACL.Ef;

public sealed class StateEventRow
{
  public int Id { get; set; }

  public string WorkspaceId { get; set; } = null!;

  public string Kind { get; set; } = null!;

  public string PayloadJson { get; set; } = null!;

  public DateTimeOffset OccurredAt { get; set; }
}
