namespace eThangAgent.Storage.ACL.Ef;

/// <summary>One installed artifact's provenance: what was installed, where, from which
///     address, by whom, and when. Skills and MCP servers share the table because the
///     question it answers is the same for both - 'where did this come from' - and the
///     Skills dialog reads it to name the source of a skill it lists.</summary>
public sealed class SkillInstallationRow
{
  public int Id { get; set; }

  public string Kind { get; set; } = null!;

  public string Name { get; set; } = null!;

  public string Scope { get; set; } = null!;

  public string? WorkspaceId { get; set; }

  public string? TargetPath { get; set; }

  public string SourceAddress { get; set; } = null!;

  public string InstalledBy { get; set; } = null!;

  public DateTimeOffset InstalledAt { get; set; }
}
