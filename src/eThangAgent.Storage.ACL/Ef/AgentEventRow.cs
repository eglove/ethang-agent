namespace eThangAgent.Storage.ACL.Ef;

public sealed class AgentEventRow
{
  public int Id { get; set; }

  public string AgentId { get; set; } = null!;

  public DateTimeOffset OccurredAt { get; set; }

  public string Type { get; set; } = null!;

  public string PayloadJson { get; set; } = null!;
}
