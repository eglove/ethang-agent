namespace eThangAgent.Cli.Tests;

/// <summary>What a launch runs: the desktop executable beside the launcher, with the resolved
///     workspace as its one argument.</summary>
public sealed class DesktopLauncherTests
{
  private const string Desktop = @"C:\tools\eThangAgent.Desktop.exe";
  private const string Workspace = @"C:\work\alpha";

  /// <summary>A launch that named a workspace hands it to the desktop as the only argument.
  ///     </summary>
  [Fact]
  public void Launch_WithAWorkspace_NamesItAsTheOnlyArgument()
  {
    List<(string Executable, IReadOnlyList<string> Arguments)> starts = [];
    DesktopLauncher launcher = new((executable, arguments) =>
    {
      starts.Add((executable, arguments));
      return Result.Success(4242);
    });

    Result<int> started = launcher.Launch(Desktop, Workspace);

    Assert.True(started.IsSuccess, started.Error?.Message);
    Assert.Equal(4242, started.Value);
    (string executable, IReadOnlyList<string> arguments) = Assert.Single(starts);
    Assert.Equal(Desktop, executable);
    Assert.Equal(Workspace, Assert.Single(arguments));
  }

  /// <summary>A launch that named no workspace passes no argument, so the desktop opens on its
  ///     launcher.</summary>
  [Fact]
  public void Launch_WithNoWorkspace_PassesNoArguments()
  {
    List<IReadOnlyList<string>> starts = [];
    DesktopLauncher launcher = new((_, arguments) =>
    {
      starts.Add(arguments);
      return Result.Success(4242);
    });

    Result<int> started = launcher.Launch(Desktop, null);

    Assert.True(started.IsSuccess, started.Error?.Message);
    Assert.Empty(Assert.Single(starts));
  }

  /// <summary>A path ending in a separator keeps its closing quote: the backslashes before
  ///     that quote are doubled, so the desktop receives the directory rather than a path that
  ///     names nothing.</summary>
  [Fact]
  public void CommandLine_ForAPathEndingInASeparator_DoublesTheBackslashesBeforeTheClosingQuote()
  {
    string commandLine = DesktopLauncher.CommandLine([@"C:\work\alpha\"]);

    Assert.Equal("\"C:\\work\\alpha\\\\\"", commandLine);
  }

  /// <summary>A path with no trailing separator is quoted as it stands, and no argument is no
  ///     command line at all.</summary>
  [Fact]
  public void CommandLine_QuotesEachArgument_AndIsEmptyWithNoArguments()
  {
    Assert.Equal("\"C:\\work\\alpha\"", DesktopLauncher.CommandLine([@"C:\work\alpha"]));
    Assert.Equal(string.Empty, DesktopLauncher.CommandLine([]));
  }

  /// <summary>A start that failed is reported as the launcher's failure, not as a launch.
  ///     </summary>
  [Fact]
  public void Launch_WhenTheDesktopCouldNotStart_ReportsTheFailure()
  {
    DesktopLauncher launcher = new((_, _) => Result.Failure<int>(
        new DomainError("DesktopNotStarted", "the executable is not there.")));

    Result<int> started = launcher.Launch(Desktop, Workspace);

    Assert.False(started.IsSuccess);
    Assert.Equal("DesktopNotStarted", started.Error.Code);
  }
}
