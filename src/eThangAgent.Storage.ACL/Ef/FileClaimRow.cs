namespace eThangAgent.Storage.ACL.Ef;

public sealed class FileClaimRow
{
  public string WorkspaceId { get; set; } = null!;

  public string Path { get; set; } = null!;

  public string SessionId { get; set; } = null!;

  public DateTimeOffset Expiry { get; set; }
}
