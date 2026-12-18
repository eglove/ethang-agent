using System.ComponentModel;
using System.Diagnostics;
using eThangAgent.SharedKernel;

namespace eThangAgent.Cli;

/// <summary>Starts the desktop as a process of its own, so the launcher returns the caller's
///     prompt and the app outlives it.
///     <para>THE START IS A SEAM: what a launch runs is a function of the executable and its
///     arguments, so the command line a workspace produces is observable without starting
///     anything.</para></summary>
internal sealed class DesktopLauncher
{
  private readonly Func<string, IReadOnlyList<string>, Result<int>> _start;

  /// <param name="start">How the desktop is started: the executable, and the arguments it
  ///     is given.</param>
  internal DesktopLauncher(Func<string, IReadOnlyList<string>, Result<int>> start)
      => _start = start ?? throw new ArgumentNullException(nameof(start));

  /// <summary>The launcher that starts a real process.</summary>
  internal static DesktopLauncher ForThisProcess() => new(StartDetached);

  /// <summary>Starts the desktop, naming <paramref name="workspace"/> when the launch chose
  ///     one. The started process's id is the result.</summary>
  /// <param name="executable">The desktop executable to start.</param>
  /// <param name="workspace">The absolute workspace the desktop opens, or null for its
  ///     launcher.</param>
  internal Result<int> Launch(string executable, string? workspace)
      => _start(executable, workspace is null ? [] : [workspace]);

  private static Result<int> StartDetached(string executable, IReadOnlyList<string> arguments)
  {
    if (!File.Exists(executable))
    {
      return Result.Failure<int>(new DomainError("DesktopNotFound",
          $"the desktop executable is not beside this launcher: '{executable}'."));
    }

    // THE DESKTOP IS OPENED WITH ITS OWN HANDLES. It inherits none of this process's standard
    // streams, so a caller that captures the launcher's output finishes reading when the launcher
    // exits rather than when the app it started does.
    ProcessStartInfo info = new(executable)
    {
      UseShellExecute = true,
      Arguments = CommandLine(arguments),
    };

    try
    {
      using Process? started = Process.Start(info);
      return started is null
          ? Result.Failure<int>(new DomainError("DesktopNotStarted",
              $"'{executable}' did not start."))
          : Result.Success(started.Id);
    }
    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
    {
      return Result.Failure<int>(new DomainError("DesktopNotStarted",
          $"'{executable}' could not be started: {ex.Message}"));
    }
  }

  /// <summary>The command line that carries <paramref name="arguments"/>.</summary>
  /// <param name="arguments">The arguments, in order.</param>
  internal static string CommandLine(IReadOnlyList<string> arguments)
      => string.Join(' ', arguments.Select(Quoted));

  /// <summary>One argument as a command line carries it: wrapped in double quotes, with every
  ///     backslash that precedes the closing quote doubled. A backslash before a quote escapes
  ///     it, so a path ending in a separator would otherwise swallow the closing quote and
  ///     arrive at the desktop as a path that names no directory. A Windows path cannot contain
  ///     a double quote, so the backslashes before the closing quote are the only escape a
  ///     quoted path needs.</summary>
  /// <param name="argument">The argument.</param>
  internal static string Quoted(string argument)
  {
    ArgumentNullException.ThrowIfNull(argument);

    int trailing = 0;
    while (trailing < argument.Length && argument[^(trailing + 1)] == '\\')
    {
      trailing++;
    }

    return "\"" + argument + new string('\\', trailing) + "\"";
  }
}
