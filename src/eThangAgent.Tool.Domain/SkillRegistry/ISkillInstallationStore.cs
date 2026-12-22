using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>One installed artifact's provenance: what was installed, at which scope, from
///     which address, by whom, and when. Skills and MCP servers share the shape because the
///     question it answers is the same for both - where did this come from.</summary>
public sealed record SkillInstallation(
    string Kind,
    string Name,
    string Scope,
    string? WorkspaceId,
    string? TargetPath,
    string SourceAddress,
    string InstalledBy,
    DateTimeOffset InstalledAt);

/// <summary>The provenance seam: what this harness installed, recorded when an install lands
///     and dropped when the artifact is removed. A record is information, not authority - a
///     failure to write one never fails the install it describes.</summary>
public interface ISkillInstallationStore
{
  /// <summary>Every recorded installation visible to one workspace: the global rows and that
  ///     workspace's own. A null workspace reads the global rows only.</summary>
  Task<Result<IReadOnlyList<SkillInstallation>>> ListAsync(string? workspaceId, CancellationToken ct = default);

  /// <summary>Records one installation, replacing any earlier record for the same artifact
  ///     and scope.</summary>
  Task<Result<bool>> RecordAsync(SkillInstallation installation, CancellationToken ct = default);

  /// <summary>Drops the record for one artifact; a record that is not there is not an error.</summary>
  Task<Result<bool>> RemoveAsync(string kind, string name, string? workspaceId, CancellationToken ct = default);
}
