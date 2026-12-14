using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUiDomain;

namespace eThangAgent.WorkspaceUi.ACL;

/// <summary>Finds a workspace's UI by looking for its entry module on disk.
///     <para>THE ENTRY MODULE IS THE DECLARATION. A directory without it is not a UI, so a
///     half-written one is invisible rather than broken, and a workspace that never authored
///     a UI costs one failed existence check.</para></summary>
public sealed class DirectoryWorkspaceUiLocator : IWorkspaceUiLocator
{
  /// <inheritdoc />
  public Result<WorkspaceUiSource?> Locate(string workspaceRoot)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);

    if (!Path.IsPathFullyQualified(workspaceRoot))
    {
      return Result.Failure<WorkspaceUiSource?>(new DomainError("WorkspaceNotAbsolute",
          $"'{workspaceRoot}' is not an absolute path."));
    }

    string directory = Path.Combine(workspaceRoot, WorkspaceUiConvention.RelativeDirectory);
    string entry = Path.Combine(directory, WorkspaceUiConvention.EntryFileName);

    return Result.Success(File.Exists(entry)
        ? new WorkspaceUiSource(workspaceRoot, directory, entry)
        : null);
  }
}
