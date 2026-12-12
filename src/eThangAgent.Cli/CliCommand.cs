using eThangAgent.SharedKernel;

namespace eThangAgent.Cli;

/// <summary>What a command line asked the launcher to do.</summary>
internal enum CliVerb
{
  /// <summary>Open the desktop, on a named workspace or on its launcher.</summary>
  Launch,

  /// <summary>Print how another agent starts the HTTP API and reads its OpenAPI document.</summary>
  ApiInstructions,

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

  /// <summary>The switch that prints the usage.</summary>
  internal const string HelpSwitch = "--help";

  /// <summary>The short spelling of <see cref="HelpSwitch"/>.</summary>
  internal const string ShortHelpSwitch = "-h";

  /// <summary>Parses one command line.
  ///     <para>AT MOST ONE ARGUMENT: a workspace path or one switch. A second argument is a
  ///     named refusal rather than a silently ignored token, because a caller that typed
  ///     something the launcher did not honour must learn that it was not honoured.</para>
  ///     </summary>
  /// <param name="args">The process arguments.</param>
  internal static Result<CliCommand> Parse(string[] args)
  {
    ArgumentNullException.ThrowIfNull(args);

    if (args.Length == 0)
    {
      return Result.Success(new CliCommand(CliVerb.Launch, null));
    }

    if (args.Length > 1)
    {
      return Result.Failure<CliCommand>(new DomainError("TooManyArguments",
          $"expected one workspace path or one switch; got {args.Length} arguments."));
    }

    string argument = args[0];
    if (IsHelp(argument))
    {
      return Result.Success(new CliCommand(CliVerb.Help, null));
    }

    if (string.Equals(argument, ApiSwitch, StringComparison.Ordinal))
    {
      return Result.Success(new CliCommand(CliVerb.ApiInstructions, null));
    }

    if (argument.StartsWith('-', StringComparison.Ordinal))
    {
      return Result.Failure<CliCommand>(new DomainError("UnknownArgument",
          $"unknown argument '{argument}'; the launcher accepts a workspace path, "
          + $"'{ApiSwitch}' or '{HelpSwitch}'."));
    }

    Result<string> workspace = WorkspaceArgument.Resolve(argument);
    return workspace.IsSuccess
        ? Result.Success(new CliCommand(CliVerb.Launch, workspace.Value))
        : Result.Failure<CliCommand>(workspace.Error);
  }

  private static bool IsHelp(string argument)
      => string.Equals(argument, HelpSwitch, StringComparison.Ordinal)
          || string.Equals(argument, ShortHelpSwitch, StringComparison.Ordinal);
}
