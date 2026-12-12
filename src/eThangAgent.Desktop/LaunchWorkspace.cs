using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop;

/// <summary>The workspace a launch named on its command line.
///     <para>THE RESULT IS ABSOLUTE AND NORMALIZED: a relative argument resolves against the
///     directory the process was started in, so the instance name, the recent list and the
///     window title all compare one spelling of one directory.</para></summary>
internal static class LaunchWorkspace
{
  /// <summary>The root of the directory <paramref name="argument"/> names, or null when the
  ///     launch named none or named a path that is not a directory. A path that is not there
  ///     has no workspace behind it, so the launch starts on the launcher instead.</summary>
  /// <param name="argument">The launch's workspace argument, or null when it named none.
  ///     </param>
  internal static string? Resolve(string? argument)
      => string.IsNullOrWhiteSpace(argument) || !Directory.Exists(argument)
          ? null
          : NullIfBlank(WorkspaceIdentity.Normalize(Path.GetFullPath(argument)));

  private static string? NullIfBlank(string normalized) => normalized.Length == 0 ? null : normalized;
}
