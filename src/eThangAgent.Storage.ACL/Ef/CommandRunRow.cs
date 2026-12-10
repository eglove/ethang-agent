namespace eThangAgent.Storage.ACL.Ef;

public sealed class CommandRunRow
{
  public int Id { get; set; }

  public string WorkspaceId { get; set; } = null!;

  public string Command { get; set; } = null!;

  public int ExitCode { get; set; }

  public int TimedOut { get; set; }

  public string Output { get; set; } = null!;

  public DateTimeOffset RanAt { get; set; }
}
