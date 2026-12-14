namespace eThangAgent.WorkspaceUiDomain;

/// <summary>One entry in a directory a workspace UI is reading.</summary>
/// <param name="Path">The entry's path, relative to the workspace root, with forward
///     slashes so a browser can address it.</param>
/// <param name="Name">The entry's own name.</param>
/// <param name="IsDirectory">Whether it is a directory.</param>
public sealed record WorkspaceUiFileEntry(string Path, string Name, bool IsDirectory);
