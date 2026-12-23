using eThangAgent.SharedKernel;

namespace eThangAgent.LlamaCpp.ACL;

/// <summary>Finds llama.cpp's server executable on this machine.
///     <para>THE SEARCH ORDER IS CONFIGURED PATH, THEN PATH, THEN THE CONVENTIONAL INSTALL
///     DIRECTORIES. A path the user named wins over everything, because a machine can hold
///     several builds and the one the user points at is the one they mean.</para>
///     <para>NOTHING IS EVER DOWNLOADED OR INSTALLED: llama.cpp is the user's own install, and
///     a machine without it reports a named refusal rather than fetching a binary.</para></summary>
public sealed class LlamaCppLocator
{
  /// <summary>The executable name every llama.cpp server build ships.</summary>
  public const string ServerExecutable = "llama-server.exe";

  /// <summary>The failure code a machine without llama.cpp reports.</summary>
  public const string NotFoundCode = "LlamaCppNotFound";

  /// <summary>The refusal a machine without llama.cpp reports.</summary>
  public const string NotFoundMessage =
      "llama.cpp's server (llama-server.exe) was not found on this machine. Install llama.cpp, "
      + "or enter the path to llama-server.exe.";

  private readonly IReadOnlyList<string> _pathDirectories;
  private readonly IReadOnlyList<string> _conventionalDirectories;

  /// <summary>The locator over this machine's PATH and the conventional install directories.
  ///     </summary>
  public LlamaCppLocator()
      : this(PathDirectories(Environment.GetEnvironmentVariable("PATH")), ConventionalDirectories())
  {
  }

  /// <summary>The locator over an explicit PATH and an explicit list of install directories, so
  ///     a test needs no llama.cpp on the machine.</summary>
  /// <param name="pathDirectories">The directories a PATH lookup searches, in order.</param>
  /// <param name="conventionalDirectories">The install directories searched after PATH.</param>
  internal LlamaCppLocator(IReadOnlyList<string> pathDirectories,
      IReadOnlyList<string> conventionalDirectories)
  {
    _pathDirectories = pathDirectories ?? throw new ArgumentNullException(nameof(pathDirectories));
    _conventionalDirectories =
        conventionalDirectories ?? throw new ArgumentNullException(nameof(conventionalDirectories));
  }

  /// <summary>The install directories searched after PATH: where the common Windows builds put
  ///     the server.</summary>
  /// <returns>The directories, in search order.</returns>
  public static IReadOnlyList<string> ConventionalDirectories()
  {
    string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    return
    [
        Path.Combine(localAppData, "Programs", "llama.cpp"),
        Path.Combine(localAppData, "llama.cpp"),
        Path.Combine(profile, "llama.cpp", "build", "bin", "Release"),
        Path.Combine(profile, "llama.cpp", "build", "bin"),
    ];
  }

  /// <summary>Finds the server executable, or states why it could not be found.</summary>
  /// <param name="configuredPath">The path the user configured, or null when none is. It may
  ///     name the executable itself or the directory holding it.</param>
  public Result<LlamaCppInstallation> Locate(string? configuredPath)
  {
    string? found = Candidates(configuredPath).FirstOrDefault(File.Exists);
    return found is null
        ? Result.Failure<LlamaCppInstallation>(new DomainError(NotFoundCode, NotFoundMessage))
        : Result.Success(new LlamaCppInstallation(Path.GetFullPath(found)));
  }

  /// <summary>Every path the search tries, in order.</summary>
  /// <param name="configuredPath">The path the user configured, or null when none is.</param>
  private IEnumerable<string> Candidates(string? configuredPath)
  {
    if (configuredPath?.Trim() is { Length: > 0 } configured)
    {
      yield return configured;
      yield return Path.Combine(configured, ServerExecutable);
    }

    foreach (string directory in _pathDirectories.Concat(_conventionalDirectories))
    {
      yield return Path.Combine(directory, ServerExecutable);
    }
  }

  /// <summary>The directories a PATH variable names, in order, with blanks dropped.</summary>
  /// <param name="pathVariable">The PATH variable's value, or null when it is unset.</param>
  private static IReadOnlyList<string> PathDirectories(string? pathVariable)
      => string.IsNullOrWhiteSpace(pathVariable)
          ? []
          : [.. pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries
              | StringSplitOptions.TrimEntries)];
}
