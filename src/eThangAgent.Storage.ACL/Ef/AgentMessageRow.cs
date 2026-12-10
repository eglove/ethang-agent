namespace eThangAgent.Storage.ACL.Ef;

public sealed class AgentMessageRow
{
  public string AgentId { get; set; } = null!;

  public int Seq { get; set; }

  public string Role { get; set; } = null!;

  public string Content { get; set; } = null!;

  public string? MetaJson { get; set; }
}
