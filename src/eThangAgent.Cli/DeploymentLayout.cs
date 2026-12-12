namespace eThangAgent.Cli;

/// <summary>The executables a launcher ships beside: the desktop it opens and the HTTP
///     service it describes.
///     <para>ONE DIRECTORY, RESOLVED FROM THE LAUNCHER'S OWN: the deployment is the folder
///     the launcher was started from, so nothing has to be installed, registered, or found
///     on the PATH.</para></summary>
/// <param name="DesktopExecutable">The absolute path of the desktop executable.</param>
/// <param name="ApiExecutable">The absolute path of the HTTP service executable.</param>
internal sealed record DeploymentLayout(string DesktopExecutable, string ApiExecutable)
{
  /// <summary>The file name of the desktop executable.</summary>
  internal const string DesktopFileName = "eThangAgent.Desktop.exe";

  /// <summary>The file name of the HTTP service executable.</summary>
  internal const string ApiFileName = "eThangAgent.Api.exe";

  /// <summary>The layout of the deployment rooted at <paramref name="baseDirectory"/>.</summary>
  /// <param name="baseDirectory">The directory the two executables sit in.</param>
  internal static DeploymentLayout For(string baseDirectory)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);

    return new DeploymentLayout(Path.Combine(baseDirectory, DesktopFileName),
        Path.Combine(baseDirectory, ApiFileName));
  }

  /// <summary>The layout of the deployment this process was started from.</summary>
  internal static DeploymentLayout ForThisProcess() => For(AppContext.BaseDirectory);
}
