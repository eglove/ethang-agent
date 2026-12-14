namespace eThangAgent.WorkspaceUiDomain;

/// <summary>One workspace UI that was found: where its source lives, and the module to
///     compile.</summary>
/// <param name="WorkspaceRoot">The absolute workspace root the UI belongs to.</param>
/// <param name="Directory">The absolute path of the UI's source directory.</param>
/// <param name="Entry">The absolute path of the entry module.</param>
public sealed record WorkspaceUiSource(string WorkspaceRoot, string Directory, string Entry);
