using eThangAgent.SharedKernel;

namespace eThangAgent.Cli;

/// <summary>What a command line asked the launcher to do.</summary>
internal enum CliVerb
{
  /// <summary>Open the desktop, on a named workspace or on its launcher.</summary>
  Launch,

  /// <summary>Print how another agent starts the HTTP API and reads its OpenAPI document.</summary>
  ApiInstructions,

  /// <summary>Compile a workspace's UI and print the compiler's answer.</summary>
  UiCheck,

  /// <summary>Print the version this deployment carries.</summary>
  Version,

  /// <summary>Print the usage.</summary>
  Help,
}

/// <summary>One parsed command line.</summary>
/// <param name="Verb">What the launch asked for.</param>
/// <param name="Workspace">The absolute workspace directory a launch opens, or null to open
///     the desktop on its launcher.</param>
internal sealed record CliCommand(CliVerb Verb, string? Workspace)
{
  /// <summary>The switch that prints the HTTP API instructions.</summary>
  internal const string ApiSwitch = "--api";

  /// <summary>The switch that compiles a workspace's UI and prints the compiler's answer.
  ///     </summary>
  internal const string UiCheckSwitch = "--ui-check";

  /// <summary>The switch that prints the version this deployment carries.</summary>
  internal const string VersionSwitch = "--version";

  /// <summary>The switch that prints the usage.</summary>
  internal const string HelpSwitch = "--help";

  /// <summary>The short spelling of <see cref="HelpSwitch"/>.</summary>
  internal const string ShortHelpSwitch = "-h";

  /// <summary>Parses one command line.
  ///     <para>AT MOST ONE ARGUMENT, except for the ui-check switch, which takes the workspace
  ///     it compiles. A second argument anywhere else is a named refusal rather than a silently
  ///     ignored token, because a caller that typed something the launcher did not honour must
  ///     learn that it was not honoured.</para>
  ///     </summary>
  /// <param name="args">The process arguments.</param>
  internal static Result<CliCommand> Parse(string[] args)
  {
    ArgumentNullException.ThrowIfNull(args);

    return args.Length switch
    {
      0 => Result.Success(new CliCommand(CliVerb.Launch, null)),
      2 when string.Equals(args[0], UiCheckSwitch, StringComparison.Ordinal) => UiCheck(args[1]),
      1 => ParseOne(args[0]),
      _ => Result.Failure<CliCommand>(new DomainError("TooManyArguments",
          $"expected one workspace path or one switch; got {args.Length} arguments.")),
    };
  }

  /// <summary>One-argument command lines: a workspace path or a switch.</summary>
  /// <param name="argument">The single argument.</param>
  private static Result<CliCommand> ParseOne(string argument)
  {
    if (IsHelp(argument))
    {
      return Result.Success(new CliCommand(CliVerb.Help, null));
    }

    if (string.Equals(argument, ApiSwitch, StringComparison.Ordinal))
    {
      return Result.Success(new CliCommand(CliVerb.ApiInstructions, null));
    }

    if (string.Equals(argument, VersionSwitch, StringComparison.Ordinal))
    {
      return Result.Success(new CliCommand(CliVerb.Version, null));
    }

    if (argument.StartsWith(UiCheckSwitch + "=", StringComparison.Ordinal))
    {
      return UiCheck(argument[(UiCheckSwitch.Length + 1)..]);
    }

    if (string.Equals(argument, UiCheckSwitch, StringComparison.Ordinal))
    {
      return Result.Failure<CliCommand>(new DomainError("MissingArgument",
          $"'{UiCheckSwitch}' needs the workspace whose UI to compile."));
    }

    if (argument.StartsWith('-', StringComparison.Ordinal))
    {
      return Result.Failure<CliCommand>(new DomainError("UnknownArgument",
          $"unknown argument '{argument}'; the launcher accepts a workspace path, "
          + $"'{ApiSwitch}', '{UiCheckSwitch}', '{VersionSwitch}' or '{HelpSwitch}'."));
    }

    Result<string> workspace = WorkspaceArgument.Resolve(argument);
    return workspace.IsSuccess
        ? Result.Success(new CliCommand(CliVerb.Launch, workspace.Value))
        : Result.Failure<CliCommand>(workspace.Error);
  }

  /// <summary>One ui-check command: the workspace whose UI is compiled.</summary>
  /// <param name="workspace">The workspace argument as the caller typed it.</param>
  private static Result<CliCommand> UiCheck(string workspace)
  {
    Result<string> resolved = WorkspaceArgument.Resolve(workspace);
    return resolved.IsSuccess
        ? Result.Success(new CliCommand(CliVerb.UiCheck, resolved.Value))
        : Result.Failure<CliCommand>(resolved.Error);
  }

  private static bool IsHelp(string argument)
      => string.Equals(argument, HelpSwitch, StringComparison.Ordinal)
          || string.Equals(argument, ShortHelpSwitch, StringComparison.Ordinal);
}
