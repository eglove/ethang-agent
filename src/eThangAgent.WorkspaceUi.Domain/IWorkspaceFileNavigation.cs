using eThangAgent.SharedKernel;

namespace eThangAgent.WorkspaceUiDomain;

/// <summary>Opens one of the workspace's files in the desktop's Files tab: the same act a
///     markdown link and the git view's heading perform.
///     <para>A PATH OUTSIDE THE WORKSPACE IS REFUSED, and so is one that is not there: the
///     Files tab shows the workspace's own files, so a link naming anything else has nothing to
///     select.</para></summary>
public interface IWorkspaceFileNavigation
{
  /// <summary>Opens a file in the Files tab, selecting it and revealing the line when one is
  ///     named.</summary>
  /// <param name="path">The file's path: absolute, or relative to the workspace root.</param>
  /// <param name="line">The 1-based line to reveal, or null to show the top.</param>
  /// <param name="ct">Cancellation.</param>
  /// <returns>True when the file was opened; a refusal naming why it was not.</returns>
  Task<Result<bool>> OpenFileAsync(string path, int? line = null, CancellationToken ct = default);
}
