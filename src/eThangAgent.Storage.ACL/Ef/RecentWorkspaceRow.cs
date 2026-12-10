namespace eThangAgent.Storage.ACL.Ef;

public sealed class RecentWorkspaceRow
{
  public string Root { get; set; } = null!;

  public DateTimeOffset OpenedAt { get; set; }
}
