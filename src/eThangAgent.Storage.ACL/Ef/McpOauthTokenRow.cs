namespace eThangAgent.Storage.ACL.Ef;

public sealed class McpOauthTokenRow
{
  public int Id { get; set; }

  public int ServerId { get; set; }

  public string AccessToken { get; set; } = null!;

  public string? RefreshToken { get; set; }

  public DateTimeOffset? ExpiresAt { get; set; }

  public McpServerRow Server { get; set; } = null!;
}
