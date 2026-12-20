using eThangAgent.TestSupport;

namespace eThangAgent.Cli.Tests;

/// <summary>What each command line does end to end: what it prints, what it starts, and the
///     exit code it returns.</summary>
public sealed class ProgramTests
{
  /// <summary>The instructions switch prints the API description and starts nothing.</summary>
  [Fact]
  public void Run_WithTheApiSwitch_PrintsTheInstructions_AndStartsNothing()
  {
    Harness harness = new();

    int exit = harness.Run(["--api"]);

    Assert.Equal(Program.SuccessExitCode, exit);
    Assert.Empty(harness.Starts);
    Assert.Equal(string.Empty, harness.Error.ToString());
    string printed = harness.Output.ToString();
    Assert.Contains(harness.Layout.ApiExecutable, printed, StringComparison.Ordinal);
    Assert.Contains(ApiInstructions.OpenApiPath, printed, StringComparison.Ordinal);
    Assert.Contains("8787", printed, StringComparison.Ordinal);
  }

  /// <summary>The help switch prints the usage and starts nothing.</summary>
  [Fact]
  public void Run_WithTheHelpSwitch_PrintsTheUsage()
  {
    Harness harness = new();

    int exit = harness.Run(["--help"]);

    Assert.Equal(Program.SuccessExitCode, exit);
    Assert.Empty(harness.Starts);
    Assert.Contains("--api", harness.Output.ToString(), StringComparison.Ordinal);
  }

  /// <summary>The version switch prints the version this deployment carries, on one line,
  ///     and starts nothing.</summary>
  [Fact]
  public void Run_WithTheVersionSwitch_PrintsTheVersion_AndStartsNothing()
  {
    Harness harness = new();

    int exit = harness.Run(["--version"]);

    Assert.Equal(Program.SuccessExitCode, exit);
    Assert.Empty(harness.Starts);
    Assert.Equal(string.Empty, harness.Error.ToString());
    string printed = harness.Output.ToString().Trim();
    Assert.Equal(ProductVersion.Current, printed);
    Assert.DoesNotContain("+", printed, StringComparison.Ordinal);
    Assert.Matches(@"^\d+\.\d+\.\d+", printed);
  }

  /// <summary>A directory starts the desktop on it, and nothing is printed on success.
  ///     </summary>
  [Fact]
  public void Run_WithADirectory_StartsTheDesktopOnIt()
  {
    Harness harness = new();
    DirectoryInfo workspace = TestTempRoot.CreateDirectory("ethang-cli-run");

    int exit = harness.Run([workspace.FullName]);

    Assert.Equal(Program.SuccessExitCode, exit);
    (string executable, IReadOnlyList<string> arguments) = Assert.Single(harness.Starts);
    Assert.Equal(harness.Layout.DesktopExecutable, executable);
    Assert.Equal(Path.GetFullPath(workspace.FullName), Assert.Single(arguments));
    Assert.Equal(string.Empty, harness.Output.ToString());
    Assert.Equal(string.Empty, harness.Error.ToString());
  }

  /// <summary>No argument starts the desktop on its launcher.</summary>
  [Fact]
  public void Run_WithNoArgument_StartsTheDesktopOnItsLauncher()
  {
    Harness harness = new();

    int exit = harness.Run([]);

    Assert.Equal(Program.SuccessExitCode, exit);
    (_, IReadOnlyList<string> arguments) = Assert.Single(harness.Starts);
    Assert.Empty(arguments);
  }

  /// <summary>A path that names no directory is refused on stderr, with the usage, and nothing
  ///     is started.</summary>
  [Fact]
  public void Run_WithAPathThatIsNotADirectory_Refuses()
  {
    Harness harness = new();
    string missing = Path.Combine(TestTempRoot.Root, "ethang-cli-run-absent-" + Guid.NewGuid().ToString("N"));

    int exit = harness.Run([missing]);

    Assert.Equal(Program.RefusedExitCode, exit);
    Assert.Empty(harness.Starts);
    Assert.Contains("[WorkspaceNotFound]", harness.Error.ToString(), StringComparison.Ordinal);
    Assert.Equal(string.Empty, harness.Output.ToString());
  }

  /// <summary>A desktop that could not be started is reported, and the exit code says the
  ///     launch failed rather than that the command line was refused.</summary>
  [Fact]
  public void Run_WhenTheDesktopCouldNotStart_ReportsTheFailure()
  {
    Harness harness = new(new DesktopLauncher((_, _) => Result.Failure<int>(
        new DomainError("DesktopNotFound", "the executable is not beside this launcher."))));

    int exit = harness.Run([]);

    Assert.Equal(Program.LaunchFailedExitCode, exit);
    Assert.Contains("[DesktopNotFound]", harness.Error.ToString(), StringComparison.Ordinal);
  }

  /// <summary>The launcher under test: one deployment, one start seam, and the two streams.
  ///     </summary>
  private sealed class Harness
  {
    public Harness()
        : this(null)
    {
    }

    public Harness(DesktopLauncher? launcher)
    {
      Launcher = launcher ?? new DesktopLauncher((executable, arguments) =>
      {
        Starts.Add((executable, arguments));
        return Result.Success(4242);
      });
      Layout = DeploymentLayout.For(TestTempRoot.Root);
    }

    public DeploymentLayout Layout { get; }

    public DesktopLauncher Launcher { get; }

    public StringWriter Output { get; } = new();

    public StringWriter Error { get; } = new();

    /// <summary>Every start the launcher performed, in order.</summary>
    public List<(string Executable, IReadOnlyList<string> Arguments)> Starts { get; } = [];

    public int Run(string[] args) => Program.Run(args, Output, Error, Layout, Launcher);
  }
}
