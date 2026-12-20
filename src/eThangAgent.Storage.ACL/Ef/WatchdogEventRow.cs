namespace eThangAgent.Storage.ACL.Ef;

public sealed class WatchdogEventRow
{
  public string Id { get; set; } = null!;

  public string? AgentId { get; set; }

  public string Kind { get; set; } = null!;

  public string Detail { get; set; } = null!;

  public int Attempt { get; set; }

  public double? RssMb { get; set; }

  public DateTimeOffset CreatedAt { get; set; }

  public int Occurrences { get; set; }

  public DateTimeOffset? LastSeenAt { get; set; }

  public string? WorkspaceId { get; set; }
}
