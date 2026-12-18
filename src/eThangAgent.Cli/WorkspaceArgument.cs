using eThangAgent.SharedKernel;

namespace eThangAgent.Cli;

/// <summary>Turns the workspace a launch named into the absolute directory it is.
///     <para>THREE SPELLINGS ARE ACCEPTED: an absolute path, a path relative to the
///     directory the launcher was run from, and a path that starts with <c>~</c> for the
///     user profile. Every one of them resolves to one absolute root with no trailing
///     separator, so the desktop is handed one spelling of one directory whatever the caller
///     typed.</para>
///     <para>A PATH THAT IS NOT A DIRECTORY IS A NAMED FAILURE, not a launch on the
///     launcher: a caller that typed a path and got the launcher back would have no way to
///     tell a typo from a deliberate start.</para></summary>
internal static class WorkspaceArgument
{
  /// <summary>The character a path may start with to name the user profile.</summary>
  private const char HomePrefix = '~';

  /// <summary>The absolute directory <paramref name="argument"/> names.</summary>
  /// <param name="argument">The workspace argument as the caller typed it.</param>
  internal static Result<string> Resolve(string argument)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(argument);

    Result<string> expanded = ExpandHome(argument);
    if (!expanded.IsSuccess)
    {
      return expanded;
    }

    string path = expanded.Value;
    return Directory.Exists(path)
        ? Result.Success(Root(Path.GetFullPath(path)))
        : Result.Failure<string>(new DomainError("WorkspaceNotFound",
            NotADirectory(argument, path)));
  }

  /// <summary>The path without a trailing separator. A drive root keeps its own separator,
  ///     because <c>C:</c> names the drive's current directory rather than the drive.
  ///     </summary>
  private static string Root(string fullPath)
  {
    string trimmed = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    return trimmed.EndsWith(':', StringComparison.Ordinal) && trimmed.Length < fullPath.Length
        ? trimmed + fullPath[trimmed.Length]
        : trimmed;
  }

  /// <summary>The refusal for a path that names no directory, naming the resolved path when
  ///     it differs from what the caller typed.</summary>
  private static string NotADirectory(string argument, string path)
      => string.Equals(path, argument, StringComparison.Ordinal)
          ? $"'{argument}' is not a directory."
          : $"'{argument}' is not a directory (resolved to '{path}').";

  /// <summary>The path with a leading <c>~</c> replaced by the user profile directory.
  ///     A <c>~</c> that is not the whole argument or followed by a separator names no
  ///     directory on Windows, so it is left to fail the existence check as typed.
  ///     </summary>
  private static Result<string> ExpandHome(string argument)
  {
    if (argument[0] != HomePrefix || (argument.Length > 1 && argument[1] is not ('/' or '\\')))
    {
      return Result.Success(argument);
    }

    string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    return profile.Length == 0
        ? Result.Failure<string>(new DomainError("UserProfileNotFound",
            $"'{argument}' names the user profile, and this machine reports none."))
        : Result.Success(Home(profile, argument));
  }

  /// <summary>The path <paramref name="argument"/> names inside <paramref name="profile"/>.
  ///     </summary>
  private static string Home(string profile, string argument)
      => argument.Length == 1 ? profile : Path.Combine(profile, argument[2..]);
}
