using eThangAgent.TestSupport;

namespace eThangAgent.Cli.Tests;

/// <summary>What a command line asks for: one workspace path or one switch, and a named
///     refusal for anything else.</summary>
public sealed class CliCommandTests
{
  /// <summary>No argument opens the desktop on its launcher.</summary>
  [Fact]
  public void Parse_WithNoArguments_OpensTheLauncher()
  {
    Result<CliCommand> parsed = CliCommand.Parse([]);

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Equal(CliVerb.Launch, parsed.Value.Verb);
    Assert.Null(parsed.Value.Workspace);
  }

  /// <summary>The instructions switch prints the API description and starts nothing.</summary>
  [Fact]
  public void Parse_WithTheApiSwitch_PrintsTheApiInstructions()
  {
    Result<CliCommand> parsed = CliCommand.Parse([CliCommand.ApiSwitch]);

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Equal(CliVerb.ApiInstructions, parsed.Value.Verb);
    Assert.Null(parsed.Value.Workspace);
  }

  /// <summary>Both spellings of the help switch print the usage.</summary>
  [Theory]
  [InlineData(CliCommand.HelpSwitch)]
  [InlineData(CliCommand.ShortHelpSwitch)]
  public void Parse_WithAHelpSwitch_PrintsTheUsage(string argument)
  {
    Result<CliCommand> parsed = CliCommand.Parse([argument]);

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Equal(CliVerb.Help, parsed.Value.Verb);
  }

  /// <summary>A directory is the workspace the launch opens, as an absolute path.</summary>
  [Fact]
  public void Parse_WithADirectory_LaunchesOnIt()
  {
    DirectoryInfo workspace = TestTempRoot.CreateDirectory("ethang-cli-command");

    Result<CliCommand> parsed = CliCommand.Parse([workspace.FullName]);

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Equal(CliVerb.Launch, parsed.Value.Verb);
    Assert.Equal(Path.GetFullPath(workspace.FullName), parsed.Value.Workspace);
  }

  /// <summary>A path that names no directory is refused rather than opened.</summary>
  [Fact]
  public void Parse_WithAPathThatIsNotADirectory_Refuses()
  {
    string missing = Path.Combine(TestTempRoot.Root, "ethang-cli-absent-" + Guid.NewGuid().ToString("N"));
    Assert.False(Directory.Exists(missing));

    Result<CliCommand> parsed = CliCommand.Parse([missing]);

    Assert.False(parsed.IsSuccess);
    Assert.Equal("WorkspaceNotFound", parsed.Error.Code);
  }

  /// <summary>Two arguments are refused: one path or one switch, never both.</summary>
  [Fact]
  public void Parse_WithTwoArguments_Refuses()
  {
    Result<CliCommand> parsed = CliCommand.Parse([CliCommand.ApiSwitch, "--help"]);

    Assert.False(parsed.IsSuccess);
    Assert.Equal("TooManyArguments", parsed.Error.Code);
  }

  /// <summary>A switch the launcher does not implement is named, not ignored.</summary>
  [Fact]
  public void Parse_WithAnUnknownSwitch_Refuses()
  {
    Result<CliCommand> parsed = CliCommand.Parse(["--serve"]);

    Assert.False(parsed.IsSuccess);
    Assert.Equal("UnknownArgument", parsed.Error.Code);
    Assert.Contains("--serve", parsed.Error.Message, StringComparison.Ordinal);
  }
}
