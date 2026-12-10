namespace eThangAgent.Storage.ACL.Ef;

public sealed class StateKeyRow
{
  public string WorkspaceId { get; set; } = null!;

  public string Ns { get; set; } = null!;

  public string Name { get; set; } = null!;

  public string Value { get; set; } = null!;

  public int Version { get; set; }

  public DateTimeOffset UpdatedAt { get; set; }
}
