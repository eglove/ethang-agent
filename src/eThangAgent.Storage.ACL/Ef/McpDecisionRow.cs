namespace eThangAgent.Storage.ACL.Ef;

public sealed class McpDecisionRow
{
  public int Id { get; set; }

  public int ServerId { get; set; }

  public string Decision { get; set; } = null!;

  public string? Detail { get; set; }

  public DateTimeOffset CreatedAt { get; set; }
}
