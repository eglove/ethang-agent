namespace eThangAgent.Desktop;

/// <summary>What a launch decided to do, before any window exists.</summary>
/// <param name="IsHandedOff">Whether the workspace was handed to the process that already had
///     it open, so this launch creates no window.</param>
/// <param name="ExitCode">The process exit code the decision calls for.</param>
/// <param name="WorkspaceRoot">The normalized workspace the launch named, or null when it
///     named none or named an argument that is not a directory.</param>
/// <param name="Message">The one line to report, or null when there is nothing to report.
///     </param>
internal sealed record LaunchHandoffResult(bool IsHandedOff, int ExitCode, string? WorkspaceRoot,
    string? Message);

/// <summary>The launch decision: a launch that names a workspace another process already owns
///     signals that process and exits, so two windows can never write one workspace's history.
///     <para>THE DECISION IS SEPARATE FROM THE WINDOW SEQUENCE. It runs before any Avalonia
///     application exists, so it is a pure function over the argument and the instance names,
///     and the program acts on its answer.</para></summary>
internal static class LaunchHandoff
{
  /// <summary>The exit code a launch returns when it handed its workspace to the process that
  ///     already had it open. Distinct from 0 (a normal run) and 1 (a failed startup).</summary>
  internal const int HandedOffExitCode = 2;

  /// <summary>Decides what a launch for <paramref name="workspaceArgument"/> should do: hand
  ///     the workspace to the process that owns it, or start the app on it.</summary>
  /// <param name="workspaceArgument">The launch's workspace argument, or null when it named
  ///     none.</param>
  internal static LaunchHandoffResult Resolve(string? workspaceArgument)
      => LaunchWorkspace.Resolve(workspaceArgument) is { } root
          ? ResolveExisting(root)
          : Start(workspaceArgument);

  /// <summary>The decision for a root that names a directory that exists.</summary>
  private static LaunchHandoffResult ResolveExisting(string root)
      => WorkspaceInstanceHandoff.TrySignalExisting(root) ? HandedOff(root) : Started(root);

  private static LaunchHandoffResult HandedOff(string root) => new(true, HandedOffExitCode, root,
      $"workspace '{root}' is already open in another process; that window was raised.");

  /// <summary>An ordinary launch that named a workspace: the app starts and opens it.</summary>
  private static LaunchHandoffResult Started(string root) => new(false, 0, root, null);

  /// <summary>An ordinary launch that named no workspace: the app starts and stops at the
  ///     launcher. A launch that named an argument that is not a directory reports it, because a
  ///     caller that typed a path and got the launcher back would have no way to tell a typo
  ///     from a deliberate start.</summary>
  private static LaunchHandoffResult Start(string? workspaceArgument)
      => string.IsNullOrWhiteSpace(workspaceArgument)
          ? new LaunchHandoffResult(false, 0, null, null)
          : new LaunchHandoffResult(false, 0, null,
              $"'{workspaceArgument}' is not a directory; the desktop opened on its launcher.");
}
