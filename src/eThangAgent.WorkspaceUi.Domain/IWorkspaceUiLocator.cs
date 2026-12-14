using eThangAgent.SharedKernel;

namespace eThangAgent.WorkspaceUiDomain;

/// <summary>Finds a workspace's UI, if it has one.</summary>
public interface IWorkspaceUiLocator
{
  /// <summary>Locates the UI under a workspace root.</summary>
  /// <param name="workspaceRoot">The absolute workspace root to look in.</param>
  /// <returns>The UI's source, or a success holding null when the workspace has no UI.</returns>
  Result<WorkspaceUiSource?> Locate(string workspaceRoot);
}
