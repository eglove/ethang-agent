using System.Diagnostics.CodeAnalysis;

namespace eThangAgent.ToolDomain;

/// <summary>A path resolver that knows the workspace root it confines relative paths to, so a
///     tool holding one can name the workspace paths that DO exist when a path does not.</summary>
public interface IWorkspaceRooted
{
  /// <summary>The workspace root this resolver confines relative paths to; false when the
  ///     resolver has none (an unrooted resolver).</summary>
  bool TryGetWorkspaceRoot([NotNullWhen(true)] out string? root);
}
