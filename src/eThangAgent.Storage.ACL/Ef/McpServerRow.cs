namespace eThangAgent.Storage.ACL.Ef;

public sealed class McpServerRow
{
  public int Id { get; set; }

  public string Name { get; set; } = null!;

  public string Transport { get; set; } = null!;

  // Named decision (CA1056): the column holds a command line for a stdio server and a URL for
  // an HTTP one, so it is not a URI and must not be typed as one.
#pragma warning disable CA1056 // URI-like properties should not be strings
  public string CommandOrUrl { get; set; } = null!;
#pragma warning restore CA1056 // URI-like properties should not be strings

  public string ArgsJson { get; set; } = null!;

  public string EnvJson { get; set; } = null!;

  public string HeadersJson { get; set; } = null!;

  public string? WorkspaceId { get; set; }

  public string ApprovalState { get; set; } = null!;

  public string? PinnedVersion { get; set; }

  public DateTimeOffset CreatedAt { get; set; }

  public string GateMode { get; set; } = null!;

  public ICollection<McpOauthTokenRow> McpOauthTokens { get; } = [];
}
