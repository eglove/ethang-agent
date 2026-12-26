using System.Diagnostics;

namespace eThangAgent.TestSupport;

/// <summary>Compiles a fixture project in a process the coverage session does not instrument.
///     <para>A build is not code under test. The compiler loads the repository's analyzers and
///     the build resolves the assemblies the fixture references, so an instrumented build
///     reports them under the line numbering of the configuration it built: a Debug build's
///     sequence points differ from the Release build the tests run against, the merged report
///     counts both, and the file's denominator grows with lines no test ever ran.</para>
///     <para>dotnet-coverage configures its profiler through environment variables that every
///     child process inherits, so the build is started with them removed.</para></summary>
public static class FixtureBuild
{
  private static readonly string[] ProfilerPrefixes =
      ["CORECLR_", "COR_", "CODE_COVERAGE_", "MicrosoftInstrumentationEngine_"];

  /// <summary>Compiles <paramref name="projectPath"/> outside the coverage session and returns
  ///     the build's exit code and console output.</summary>
  public static (int ExitCode, string Output) Run(string projectPath)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
    // -nodeReuse:false keeps the build off the MSBuild nodes the concurrently-running test
    // modules are using: a shared node another module tears down fails this build, and the
    // failure lands on whichever test happened to ask first.
    ProcessStartInfo build = WithoutCoverage(new ProcessStartInfo(
        "dotnet", ["build", projectPath, "-v", "q", "--nologo", "-nodeReuse:false"])
    {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    });
    using Process process = Process.Start(build)!;
    Task<string> output = process.StandardOutput.ReadToEndAsync();
    Task<string> error = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    return (process.ExitCode, output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult());
  }

  /// <summary>Removes the coverage profiler's configuration from <paramref name="startInfo"/>'s
  ///     environment and returns it, so the process it starts runs uninstrumented.</summary>
  public static ProcessStartInfo WithoutCoverage(ProcessStartInfo startInfo)
  {
    ArgumentNullException.ThrowIfNull(startInfo);
    RemoveProfilerVariables(startInfo.Environment);
    return startInfo;
  }

  /// <summary>Removes every variable that configures the coverage profiler from
  ///     <paramref name="environment"/>.</summary>
  public static void RemoveProfilerVariables(IDictionary<string, string?> environment)
  {
    ArgumentNullException.ThrowIfNull(environment);
    foreach (string name in environment.Keys.Where(IsProfilerVariable).ToList())
    {
      _ = environment.Remove(name);
    }
  }

  /// <summary>Whether <paramref name="name"/> configures the coverage profiler: the CLR's
  ///     profiler hooks, the instrumentation engine's configuration, and the session's own
  ///     channel.</summary>
  public static bool IsProfilerVariable(string name) =>
      ProfilerPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
}
