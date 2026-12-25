using System.Diagnostics;
using System.Globalization;
using eThangAgent.Cli;
using eThangAgent.TestSupport;

namespace eThangAgent.Installer.Tests;

/// <summary>The install script end to end, driven through the PowerShell a one-line install
///     uses: a fresh install, a no-op, an update, and the refusals that stop one.</summary>
[Trait("Category", "Process")]
public sealed class InstallScriptTests
{
  /// <summary>The version this build carries: the staged launcher is stamped from it, so
  ///     the fixture reads it instead of restating a release number that moves with every bump.
  ///     </summary>
  private static readonly Version BuildVersion = Version.Parse(ProductVersion.Current);

  /// <summary>The version the installed launcher reports.</summary>
  private static string InstalledVersion => ProductVersion.Current;

  /// <summary>A version above the build's: the next patch.</summary>
  private static string NewerVersion { get; } = Format(new Version(
      BuildVersion.Major, BuildVersion.Minor, Math.Max(BuildVersion.Build, 0) + 1));

  /// <summary>A version below the build's: the patch before it, or the minor before that
  ///     when the build sits on a fresh patch.</summary>
  private static string OlderVersion { get; } = Format(Older(BuildVersion));

  private static string Format(Version version) => string.Create(CultureInfo.InvariantCulture,
      $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}");

  private static Version Older(Version version) => version switch
  {
    { Build: > 0 } => new Version(version.Major, version.Minor, version.Build - 1),
    { Minor: > 0 } => new Version(version.Major, version.Minor - 1, 0),
    { Major: > 0 } => new Version(version.Major - 1, 0, 0),
    _ => throw new InvalidOperationException("no version precedes " + Format(version) + "."),
  };

  /// <summary>An empty directory receives the launcher.</summary>
  [Fact]
  public async Task Install_IntoAnEmptyDirectory_InstallsTheLauncher()
  {
    Harness harness = new();

    ScriptResult result = await harness.InstallAsync(InstalledVersion).ConfigureAwait(true);

    Assert.Equal(0, result.ExitCode);
    Assert.True(File.Exists(Path.Combine(harness.InstallDir, "ethang-agent.exe")), result.Report);
    Assert.Contains("Installed eThang Agent " + InstalledVersion, result.Output, StringComparison.Ordinal);
  }

  /// <summary>The same version again touches nothing: the files are left as they are.</summary>
  [Fact]
  public async Task Install_WhenTheVersionIsAlreadyPresent_LeavesTheFilesAlone()
  {
    Harness harness = new();
    Assert.Equal(0, (await harness.InstallAsync(InstalledVersion).ConfigureAwait(true)).ExitCode);
    string marker = Path.Combine(harness.InstallDir, "marker.txt");
    await File.WriteAllTextAsync(marker, "kept", TestContext.Current.CancellationToken).ConfigureAwait(true);

    ScriptResult result = await harness.InstallAsync(InstalledVersion).ConfigureAwait(true);

    Assert.Equal(0, result.ExitCode);
    Assert.True(File.Exists(marker), result.Report);
    Assert.Contains("is already installed", result.Output, StringComparison.Ordinal);
  }

  /// <summary>A newer version replaces the installed directory wholesale.</summary>
  [Fact]
  public async Task Install_WhenANewerVersionIsRequested_ReplacesTheInstalledDirectory()
  {
    Harness harness = new();
    Assert.Equal(0, (await harness.InstallAsync(InstalledVersion).ConfigureAwait(true)).ExitCode);
    string marker = Path.Combine(harness.InstallDir, "marker.txt");
    await File.WriteAllTextAsync(marker, "stale", TestContext.Current.CancellationToken).ConfigureAwait(true);

    ScriptResult result = await harness.InstallAsync(NewerVersion).ConfigureAwait(true);

    Assert.Equal(0, result.ExitCode);
    Assert.False(File.Exists(marker), "the previous install survived the update: " + result.Report);
    Assert.True(File.Exists(Path.Combine(harness.InstallDir, "ethang-agent.exe")), result.Report);
    Assert.Contains("Updated eThang Agent " + NewerVersion, result.Output, StringComparison.Ordinal);
  }

  /// <summary>An installed version newer than the one asked for is left alone.</summary>
  [Fact]
  public async Task Install_WhenTheInstalledVersionIsNewer_LeavesTheFilesAlone()
  {
    Harness harness = new();
    Assert.Equal(0, (await harness.InstallAsync(InstalledVersion).ConfigureAwait(true)).ExitCode);
    string marker = Path.Combine(harness.InstallDir, "marker.txt");
    await File.WriteAllTextAsync(marker, "kept", TestContext.Current.CancellationToken).ConfigureAwait(true);

    ScriptResult result = await harness.InstallAsync(OlderVersion).ConfigureAwait(true);

    Assert.Equal(0, result.ExitCode);
    Assert.True(File.Exists(marker), result.Report);
    Assert.Contains("is newer than " + OlderVersion, result.Output, StringComparison.Ordinal);
  }

  /// <summary>A local source without the version it carries is refused before anything is
  ///     written.</summary>
  [Fact]
  public async Task Install_WithASourceAndNoVersion_Refuses()
  {
    Harness harness = new();

    ScriptResult result = await Harness.RunAsync(
        "-Source", Harness.Source, "-InstallDir", harness.InstallDir, "-NoPath", "-NoShortcut").ConfigureAwait(true);

    Assert.Equal(1, result.ExitCode);
    Assert.Contains("-Source needs -Version", result.Error, StringComparison.Ordinal);
    Assert.False(Directory.Exists(harness.InstallDir), "a refused install wrote to the install directory");
  }

  /// <summary>A launcher that cannot answer the version switch still reports the version its
  ///     executable carries.</summary>
  [Fact]
  public async Task GetLauncherVersion_WhenTheLauncherCannotAnswer_ReadsTheVersionResource()
  {
    Harness harness = new();
    string directory = Path.Combine(harness.Root, "broken");
    _ = Directory.CreateDirectory(directory);
    File.Copy(Path.Combine(Harness.Source, "ethang-agent.exe"),
        Path.Combine(directory, "ethang-agent.exe"), overwrite: true);

    ScriptResult result = await harness.ProbeAsync(
        "'version: ' + (Get-LauncherVersion -Directory '" + directory + "')").ConfigureAwait(true);

    Assert.Equal(0, result.ExitCode);
    Assert.Contains("version: " + InstalledVersion, result.Output, StringComparison.Ordinal);
  }

  /// <summary>The checksum the installer compares a download against is the SHA-256 of the
  ///     file's bytes.</summary>
  [Fact]
  public async Task GetSha256_OfKnownContent_MatchesTheKnownDigest()
  {
    Harness harness = new();
    string file = Path.Combine(harness.Root, "abc.txt");
    await File.WriteAllTextAsync(file, "abc", TestContext.Current.CancellationToken).ConfigureAwait(true);

    ScriptResult result = await harness.ProbeAsync(
        "'digest: ' + (Get-Sha256 -Path '" + file + "')").ConfigureAwait(true);

    Assert.Equal(0, result.ExitCode);
    Assert.Contains(
        "digest: ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
        result.Output, StringComparison.Ordinal);
  }

  /// <summary>A path entry the user PATH does not carry yet is appended to it.</summary>
  [Fact]
  public async Task MergeUserPath_WhenTheEntryIsAbsent_AppendsIt()
  {
    Harness harness = new();

    ScriptResult result = await harness.ProbeAsync(
        "'result: ' + (Merge-UserPath -Current 'C:\\Windows;C:\\Windows\\System32' -Entry 'C:\\Apps\\eThang')").ConfigureAwait(true);

    Assert.Equal(0, result.ExitCode);
    Assert.Contains("result: C:\\Windows;C:\\Windows\\System32;C:\\Apps\\eThang", result.Output, StringComparison.Ordinal);
  }

  /// <summary>An entry already on the PATH, in any spelling, is not added a second time.</summary>
  [Fact]
  public async Task MergeUserPath_WhenTheEntryIsPresent_ReturnsNothing()
  {
    Harness harness = new();

    ScriptResult result = await harness.ProbeAsync(
        "'result: [' + (Merge-UserPath -Current 'C:\\Windows;c:\\apps\\ethang\\' -Entry 'C:\\Apps\\eThang') + ']'").ConfigureAwait(true);

    Assert.Equal(0, result.ExitCode);
    Assert.Contains("result: []", result.Output, StringComparison.Ordinal);
  }

  /// <summary>The Start Menu shortcut points at the desktop executable and carries its icon.
  ///     </summary>
  [Fact]
  public async Task NewStartMenuShortcut_PointsAtTheDesktopExecutable()
  {
    Harness harness = new();
    string shortcut = Path.Combine(harness.Root, "eThang Agent.lnk");
    string desktop = Path.Combine(Harness.Source, "ethang-agent.exe");

    string probe = "New-StartMenuShortcut -Path '" + shortcut + "' -Target '" + desktop + "' -Icon '" + desktop
        + "' -Description 'eThang Agent'; $shell = New-Object -ComObject WScript.Shell; "
        + "$link = $shell.CreateShortcut('" + shortcut + "'); 'target: ' + $link.TargetPath";
    ScriptResult result = await harness.ProbeAsync(probe).ConfigureAwait(true);

    Assert.Equal(0, result.ExitCode);
    Assert.True(File.Exists(shortcut), result.Report);
    Assert.Contains("target: " + desktop, result.Output, StringComparison.Ordinal);
  }

  /// <summary>One install directory, one staged release, and the script that installs it.
  ///     </summary>
  private sealed class Harness
  {
    private static readonly Lazy<string> StagedSource = new(Stage, LazyThreadSafetyMode.ExecutionAndPublication);

    public Harness()
    {
      Root = TestTempRoot.CreateDirectory("ethang-installer").FullName;
      InstallDir = Path.Combine(Root, "install");
    }

    public string Root { get; }

    public string InstallDir { get; }

    /// <summary>The release the tests install from: this build's own launcher and its
    ///     dependencies, staged once per run.</summary>
    public static string Source => StagedSource.Value;

    public Task<ScriptResult> InstallAsync(string version)
        => RunAsync("-Source", Source, "-Version", version, "-InstallDir", InstallDir,
            "-NoPath", "-NoShortcut");

    /// <summary>Runs the install script with the given arguments.</summary>
    public static Task<ScriptResult> RunAsync(params string[] arguments)
        => RunScriptAsync(ScriptPath(), arguments);

    /// <summary>Dot-sources the install script and runs one probe against its functions.
    ///     </summary>
    public async Task<ScriptResult> ProbeAsync(string probe)
    {
      string file = Path.Combine(Root, "probe-" + Guid.NewGuid().ToString("N") + ".ps1");
      await File.WriteAllTextAsync(file,
          ". '" + ScriptPath() + "'\n" + probe + "\n", TestContext.Current.CancellationToken).ConfigureAwait(true);
      return await RunScriptAsync(file, []).ConfigureAwait(true);
    }

    private static string Stage()
    {
      string source = TestTempRoot.CreateDirectory("ethang-release").FullName;
      foreach (string file in Directory.EnumerateFiles(AppContext.BaseDirectory))
      {
        File.Copy(file, Path.Combine(source, Path.GetFileName(file)), overwrite: true);
      }

      return source;
    }

    private static string ScriptPath()
    {
      DirectoryInfo? directory = new(AppContext.BaseDirectory);
      while (directory is not null)
      {
        string candidate = Path.Combine(directory.FullName, "install.ps1");
        if (File.Exists(candidate))
        {
          return candidate;
        }

        directory = directory.Parent;
      }

      throw new InvalidOperationException("install.ps1 was not found above " + AppContext.BaseDirectory);
    }

    private static async Task<ScriptResult> RunScriptAsync(string script, string[] arguments)
    {
#pragma warning disable ETA0003 // The installer IS a PowerShell script a person runs; this test runs it end to end.
      ProcessStartInfo start = new("powershell.exe")
      {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true,
      };
      foreach (string argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script })
      {
        start.ArgumentList.Add(argument);
      }

      foreach (string argument in arguments)
      {
        start.ArgumentList.Add(argument);
      }
#pragma warning restore ETA0003

      using Process process = new() { StartInfo = start };
      Assert.True(process.Start(), "powershell could not be started");
      Task<string> output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
      Task<string> error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
      await process.WaitForExitAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
      return new ScriptResult(process.ExitCode, await output.ConfigureAwait(true), await error.ConfigureAwait(true));
    }
  }

  /// <summary>What one script run printed and the code it exited with.</summary>
  private sealed record ScriptResult(int ExitCode, string Output, string Error)
  {
    /// <summary>Everything the run wrote, for a failure message.</summary>
    public string Report => string.Create(CultureInfo.InvariantCulture,
        $"exit {ExitCode}\nstdout: {Output}\nstderr: {Error}");
  }
}
