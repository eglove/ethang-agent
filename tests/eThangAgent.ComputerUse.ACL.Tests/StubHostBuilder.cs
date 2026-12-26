using eThangAgent.TestSupport;

namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>Builds the in-repo stub broker host (tests/StubHost) once per test process and
///     returns its exe path. The stub serves authenticate + hello and echoes canned replies;
///     a request whose method is 'crash' makes it exit without replying.</summary>
internal static class StubHostBuilder
{
  private static readonly Lock Gate = new();
  private static string? _hostExe;

  public static string Build()
  {
    lock (Gate)
    {
      if (_hostExe is not null && File.Exists(_hostExe))
      {
        return _hostExe;
      }

      string project = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "StubHost", "stub.csproj");
      string resolved = Path.GetFullPath(project);
      (int exitCode, string output) = FixtureBuild.Run(resolved);
      Assert.True(exitCode == 0, "stub host build failed: " + output);
      _hostExe = Path.Combine(Path.GetDirectoryName(resolved)!, "bin", "Debug", "net11.0", "ethang-cu-stubhost.exe");
      return _hostExe;
    }
  }
}
