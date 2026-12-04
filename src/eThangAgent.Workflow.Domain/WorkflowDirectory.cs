namespace eThangAgent.WorkflowDomain;

/// <summary>Which preference list a workflow directory was configured in.</summary>
public enum WorkflowDirectoryScope
{
  /// <summary>Configured in the app settings window, so every workspace scans it.</summary>
  Global,

  /// <summary>Configured in one workspace's settings window, so only that workspace scans it.
  ///   </summary>
  Workspace,
}

/// <summary>One configured directory a workflow script is discovered in.
///     <para>A DIRECTORY IS A CONFIGURED, USER-APPROVED PLACE, never an arbitrary path. A script
///     outside the workspace runs with the workspace's rights, so the set of places it may come
///     from is the set the user approved - which is what makes the trust model a rule rather
///     than a hope.</para></summary>
/// <param name="Path">The absolute directory.</param>
/// <param name="Scope">Which preference list configured it.</param>
public sealed record WorkflowDirectory(string Path, WorkflowDirectoryScope Scope)
{
  /// <summary>Builds a directory entry, refusing a blank path.</summary>
  /// <param name="path">The absolute directory.</param>
  /// <param name="scope">Which preference list configured it.</param>
  public static WorkflowDirectory Of(string? path, WorkflowDirectoryScope scope) =>
      new(string.IsNullOrWhiteSpace(path)
          ? throw new WorkflowInputException("a workflow directory needs a path; the path was blank.")
          : path, scope);
}

/// <summary>The configured workflow directories, in the order they are scanned.
///     <para>GLOBAL DIRECTORIES COME FIRST AND WORKSPACE DIRECTORIES LAST, because a workspace
///     entry shadows a global one on the same name: the later entry is the winner.</para>
///     </summary>
public static class WorkflowDirectories
{
  /// <summary>Orders <paramref name="directories"/> global first, workspace last, keeping each
  ///     scope's own configured order.</summary>
  /// <param name="directories">The configured directories.</param>
  public static IReadOnlyList<WorkflowDirectory> Ordered(IReadOnlyList<WorkflowDirectory> directories)
  {
    ArgumentNullException.ThrowIfNull(directories);
    return
    [
        .. directories.Where(directory => directory.Scope == WorkflowDirectoryScope.Global),
        .. directories.Where(directory => directory.Scope == WorkflowDirectoryScope.Workspace),
    ];
  }
}
