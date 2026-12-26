using eThangAgent.TestSupport;

namespace eThangAgent.Mcp.ACL.Tests;

/// <summary>Builds the in-repo stub MCP server (tests/StubServer) once per test
///     process and returns its exe path. The stub is a REAL MCP stdio server with
///     echo / dump_env / chatty / crash tools (see StubServer/Program.cs).</summary>
internal static class StubServerBuilder
{
  private static readonly Lock Gate = new();
  private static string? _serverExe;

  public static string Build()
  {
    lock (Gate)
    {
      if (_serverExe is not null && File.Exists(_serverExe))
      {
        return _serverExe;
      }

      string project = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "StubServer", "stub.csproj");
      string resolved = Path.GetFullPath(project);
      (int exitCode, string output) = FixtureBuild.Run(resolved);
      Assert.True(exitCode == 0, "stub MCP server build failed: " + output);
      _serverExe = Path.Combine(Path.GetDirectoryName(resolved)!, "bin", "Debug", "net11.0", "ethang-mcp-stubserver.exe");
      return _serverExe;
    }
  }
}
