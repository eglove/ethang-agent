using System.Diagnostics;
using System.Globalization;
using eThangAgent.SharedKernel;

namespace eThangAgent.Cli;

/// <summary>The launcher a user types: it opens the desktop on a workspace, or prints how
///     another agent reaches the harness over HTTP.
///     <para>EXIT CODES: 0 for a command that ran, 1 for a launch that could not start the
///     desktop, 2 for a command line that was refused. A refusal names its reason on stderr
///     as <c>[Code] message</c>, the same shape the API's launch uses.</para>
///     <para>NOTHING IS WRITTEN TO DISK: the launcher reads its own directory, resolves the
///     path it was given, and starts a process. It is a command, not an installation.</para>
///     </summary>
internal static class Program
{
  /// <summary>The exit code of a command that ran.</summary>
  internal const int SuccessExitCode = 0;

  /// <summary>The exit code of a launch that could not start the desktop.</summary>
  internal const int LaunchFailedExitCode = 1;

  /// <summary>The exit code of a command line that was refused.</summary>
  internal const int RefusedExitCode = 2;

  /// <summary>The exit code of a workspace UI that does not compile.</summary>
  internal const int CheckFailedExitCode = 1;

  /// <summary>The usage, printed by <c>--help</c> and after a refusal.</summary>
  internal const string Usage = """
    ethang-agent - open eThang Agent on a workspace, or describe its HTTP API

      ethang-agent [<workspace>]   Open the desktop on <workspace>. The path may be
                                   absolute, relative to the current directory, or
                                   start with '~/' for the user profile. With no
                                   workspace the desktop opens on its launcher.

      ethang-agent --api           Print how another agent starts the HTTP API and
                                   reads its OpenAPI document.

      ethang-agent --ui-check <workspace>
                                   Compile the workspace's .ethang/ui source and print
                                   the compiler's answer.

      ethang-agent --version       Print the version this deployment carries.

      ethang-agent --help          Print this.

    """;

  /// <summary>Runs the launcher over this process's own streams and deployment.</summary>
  /// <param name="args">The command line.</param>
  internal static int Main(string[] args) => Run(args, Console.Out, Console.Error);

  /// <summary>Runs one command line over this process's own deployment.</summary>
  /// <param name="args">The command line.</param>
  /// <param name="output">Where a printed answer goes.</param>
  /// <param name="error">Where a refusal goes.</param>
  internal static int Run(string[] args, TextWriter output, TextWriter error)
      => Run(args, output, error, DeploymentLayout.ForThisProcess(),
          DesktopLauncher.ForThisProcess());

  /// <summary>Runs one command line against a named deployment and launcher.</summary>
  /// <param name="args">The command line.</param>
  /// <param name="output">Where a printed answer goes.</param>
  /// <param name="error">Where a refusal goes.</param>
  /// <param name="layout">The executables this launcher ships beside.</param>
  /// <param name="launcher">How the desktop is started.</param>
  internal static int Run(string[] args, TextWriter output, TextWriter error,
      DeploymentLayout layout, DesktopLauncher launcher)
  {
    ArgumentNullException.ThrowIfNull(args);
    ArgumentNullException.ThrowIfNull(output);
    ArgumentNullException.ThrowIfNull(error);
    ArgumentNullException.ThrowIfNull(layout);
    ArgumentNullException.ThrowIfNull(launcher);

    Result<CliCommand> parsed = CliCommand.Parse(args);
    if (!parsed.IsSuccess)
    {
      error.WriteLine(Refusal(parsed.Error));
      error.Write(Usage);
      return RefusedExitCode;
    }

    switch (parsed.Value.Verb)
    {
      case CliVerb.Help:
        output.Write(Usage);
        return SuccessExitCode;

      case CliVerb.ApiInstructions:
        output.Write(ApiInstructions.Compose(layout));
        return SuccessExitCode;

      case CliVerb.Version:
        output.WriteLine(ProductVersion.Current);
        return SuccessExitCode;

      case CliVerb.UiCheck:
        return WorkspaceUiCheck.Run(parsed.Value.Workspace!, output)
            ? SuccessExitCode
            : CheckFailedExitCode;

      case CliVerb.Launch:
        return Launch(parsed.Value.Workspace, layout, launcher, error);

      default:
        throw new UnreachableException($"unhandled verb '{parsed.Value.Verb}'.");
    }
  }

  /// <summary>Starts the desktop, naming the workspace when the launch chose one.</summary>
  private static int Launch(string? workspace, DeploymentLayout layout, DesktopLauncher launcher,
      TextWriter error)
  {
    Result<int> started = launcher.Launch(layout.DesktopExecutable, workspace);
    if (started.IsSuccess)
    {
      return SuccessExitCode;
    }

    error.WriteLine(Refusal(started.Error));
    return LaunchFailedExitCode;
  }

  /// <summary>One failure as the single line a caller reads.</summary>
  private static string Refusal(DomainError error)
      => string.Create(CultureInfo.InvariantCulture, $"[{error.Code}] {error.Message}");
}
