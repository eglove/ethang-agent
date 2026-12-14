using eThangAgent.SharedKernel;

namespace eThangAgent.WorkspaceUiDomain;

/// <summary>The workspace's files, as a UI reads them: list a directory, read a text file.
///     <para>READ-ONLY BY CONSTRUCTION. A UI that needs to change the workspace asks a
///     session, so the harness's tools, gates and trusted-directory rules apply to the
///     change exactly as they do to a change a person asked for in chat.</para>
///     <para>CONFINED TO THE WORKSPACE. Every path is resolved against the root and a path
///     that escapes it is refused, so a page cannot read the rest of the machine.</para>
///     </summary>
public interface IWorkspaceUiFiles
{
  /// <summary>Lists one directory.</summary>
  /// <param name="workspaceRoot">The absolute workspace root.</param>
  /// <param name="relativePath">The directory to list, relative to the root; empty for the
  ///     root itself.</param>
  /// <returns>The entries, directories first, each list ordered by name.</returns>
  Result<IReadOnlyList<WorkspaceUiFileEntry>> List(string workspaceRoot, string relativePath);

  /// <summary>Reads one text file.</summary>
  /// <param name="workspaceRoot">The absolute workspace root.</param>
  /// <param name="relativePath">The file to read, relative to the root.</param>
  /// <returns>The file's text, or a named refusal.</returns>
  Result<string> ReadText(string workspaceRoot, string relativePath);
}
