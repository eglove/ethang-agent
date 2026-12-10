namespace eThangAgent.Storage.ACL.Ef;

public sealed class WorkspaceIdentityRow
{
  public string Id { get; set; } = null!;

  public string Root { get; set; } = null!;

  public DateTimeOffset BoundAt { get; set; }
}
