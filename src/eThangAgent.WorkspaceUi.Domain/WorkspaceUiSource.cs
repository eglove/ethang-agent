namespace eThangAgent.WorkspaceUiDomain;

/// <summary>One workspace UI that was found: where its source lives, and the file whose
///     presence declares it.</summary>
/// <param name="WorkspaceRoot">The absolute workspace root the UI belongs to.</param>
/// <param name="Directory">The absolute path of the UI's source directory.</param>
/// <param name="Entry">The absolute path of the declaring file.</param>
public sealed record WorkspaceUiSource(string WorkspaceRoot, string Directory, string Entry);
