using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Composition;

/// <summary>The workflow directories one container resolved, registered beside the locator that
///     reads them.
///     <para>IT IS A CONTAINER SINGLETON RATHER THAN A CONSTRUCTOR ARGUMENT because the locator
///     reads it per call: a settings change replaces this registration, and the next scan sees
///     the new list without rebuilding the container.</para></summary>
/// <param name="List">The configured directories, global entries before workspace entries.</param>
public sealed record ResolvedWorkflowDirectories(IReadOnlyList<WorkflowDirectory> List)
{
  /// <summary>Resolves the configured directories from the two stored preference values.
  ///     <para>A PARSE FAILURE CONTRIBUTES NOTHING, matching the skill-directory resolution: a
  ///     corrupt stored value must not half-configure a surface, and the raw strings stay
  ///     readable for whoever repairs them.</para>
  ///     <para>A WORKSPACE PATH EQUAL TO A GLOBAL ONE IS SKIPPED, so the global entry wins and
  ///     the same directory is not scanned twice.</para></summary>
  /// <param name="globalStored">The stored global list, or null.</param>
  /// <param name="workspaceStored">The stored workspace list, or null.</param>
  public static ResolvedWorkflowDirectories Resolve(string? globalStored, string? workspaceStored)
  {
    List<WorkflowDirectory> resolved = [];
    HashSet<string> seen = [with(StringComparer.OrdinalIgnoreCase)];
    Append(resolved, seen, WorkflowDirectoryPreferences.Parse(globalStored),
        WorkflowDirectoryScope.Global);
    Append(resolved, seen, WorkflowDirectoryPreferences.Parse(workspaceStored),
        WorkflowDirectoryScope.Workspace);
    return new ResolvedWorkflowDirectories(resolved);
  }

  /// <summary>Appends one scope's enabled, not-yet-seen entries, keeping stored order.</summary>
  /// <param name="resolved">Where entries are added.</param>
  /// <param name="seen">The paths already claimed by an earlier scope.</param>
  /// <param name="parsed">The parsed list.</param>
  /// <param name="scope">The scope the list belongs to.</param>
  private static void Append(List<WorkflowDirectory> resolved, HashSet<string> seen,
      Result<IReadOnlyList<SessionFileEntry>> parsed, WorkflowDirectoryScope scope)
  {
    if (!parsed.IsSuccess)
    {
      return;
    }

    foreach (SessionFileEntry entry in parsed.Value)
    {
      if (entry.Enabled && seen.Add(entry.Path.Trim()))
      {
        resolved.Add(new WorkflowDirectory(entry.Path.Trim(), scope));
      }
    }
  }
}
