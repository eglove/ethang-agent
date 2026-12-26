using eThangAgent.TestSupport;

namespace eThangAgent.Agent.Application.Tests;

/// <summary>The fixture build helper keeps the coverage profiler out of the processes it starts,
///     so a build a test runs never enters the merged coverage report.</summary>
public sealed class FixtureBuildTests
{
  [Fact]
  public void RemoveProfilerVariables_RemovesEveryProfilerVariable_AndKeepsTheRest()
  {
    Dictionary<string, string?> environment = new()
    {
      ["CORECLR_ENABLE_PROFILING"] = "1",
      ["CORECLR_PROFILER"] = "{324F817A-7420-4E6D-B3C1-143FBED6D855}",
      ["COR_PROFILER_PATH_64"] = @"C:\profiler\engine.dll",
      ["CODE_COVERAGE_SESSION_NAME"] = "session",
      ["MicrosoftInstrumentationEngine_ConfigPath64_VanguardInstrumentationProfiler"] = @"C:\profiler\cov.config",
      ["ETHANG_AGENT_KEEP"] = "kept",
    };

    FixtureBuild.RemoveProfilerVariables(environment);

    Assert.DoesNotContain(environment.Keys, FixtureBuild.IsProfilerVariable);
    Assert.Equal("kept", environment["ETHANG_AGENT_KEEP"]);
  }
}
