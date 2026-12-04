using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain;

/// <summary>Decides whether a workflow script may be started from the path it names.
///     <para>A WORKFLOW SCRIPT IS CODE, AND CODE FROM A GLOBAL DIRECTORY IS CODE SOMEONE ELSE
///     WROTE. `exec` already grants the workspace's rights to anything it runs, so the trust
///     question is not what a script may do - it is where a script may come from. Two places
///     answer it: the workspace itself, and the workflow directories the user configured.
///     </para>
///     <para>A PATH FROM ANYWHERE ELSE IS REFUSED BY NAME, with the two places it could have
///     been. 'Not allowed' tells an author nothing to act on; naming the configured
///     directories is the fix.</para>
///     <para>THE CHECK IS A PREFIX CHECK ON NORMALIZED PATHS, NOT A FILE-SYSTEM PROBE. A path
///     that does not exist yet is still inside or outside the workspace, and a start that
///     refused it for not existing would report the wrong reason.</para></summary>
public static class WorkflowScriptTrust
{
  /// <summary>Why <paramref name="path"/> may not be started, or null when it may.
  ///     <para>THE WORKSPACE IS ITS OWN APPROVAL. A script inside the workspace runs with the
  ///      workspace's rights because that is what the workspace is - the user already chose to
  ///      open it - so it needs no further configuration.</para>
  ///     <para>EVERY OTHER PLACE MUST BE CONFIGURED. A configured directory is one the user
  ///      approved in the app or workspace settings window, which is the only thing that makes
  ///      code from outside the workspace the user's own choice.</para></summary>
  /// <param name="path">The script path the caller asked to start.</param>
  /// <param name="workspaceRoot">The workspace root.</param>
  /// <param name="directories">The configured workflow directories.</param>
  public static DomainError? Refusal(string? path, string workspaceRoot,
      IReadOnlyList<WorkflowDirectory> directories)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
    ArgumentNullException.ThrowIfNull(directories);
    if (string.IsNullOrWhiteSpace(path))
    {
      return new DomainError("InvalidActionInput",
          "a workflow script path is required; the path was blank.");
    }

    string full;
    try
    {
      full = Path.GetFullPath(path.Trim());
    }
    catch (ArgumentException ex)
    {
      return new DomainError("InvalidWorkflowScriptPath",
          $"'{path}' is not a usable path: {ex.Message}");
    }

    if (IsInside(full, workspaceRoot))
    {
      return null;
    }

    if (directories.Any(directory => IsInside(full, directory.Path)))
    {
      return null;
    }

    string configured = directories.Count == 0
        ? "no workflow directories are configured"
        : "the configured workflow directories are " + string.Join(", ",
            directories.Select(directory => directory.Path));
    return new DomainError("WorkflowScriptOutsideTrustedDirectories",
        $"'{full}' is neither inside the workspace '{workspaceRoot}' nor inside a configured "
        + $"workflow directory, and {configured}. A workflow script may only be started from "
        + "the workspace or from a workflow directory approved in settings.");
  }

  /// <summary>True when <paramref name="path"/> sits inside <paramref name="root"/>.
  ///     <para>A SIBLING PREFIX DOES NOT COUNT. <c>C:\work-other</c> starts with the text
  ///      <c>C:\work</c>, so the comparison is made on a separator-terminated root - otherwise
  ///      an unrelated directory would be trusted for sharing a name.</para></summary>
  /// <param name="path">The full path to test.</param>
  /// <param name="root">The directory it must sit inside.</param>
  private static bool IsInside(string path, string root)
  {
    string full;
    try
    {
      full = Path.GetFullPath(root.Trim());
    }
    catch (ArgumentException)
    {
      return false;
    }

    string prefix = Path.TrimEndingDirectorySeparator(full) + Path.DirectorySeparatorChar;
    return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
        || string.Equals(Path.TrimEndingDirectorySeparator(path),
            Path.TrimEndingDirectorySeparator(full), StringComparison.OrdinalIgnoreCase);
  }
}
