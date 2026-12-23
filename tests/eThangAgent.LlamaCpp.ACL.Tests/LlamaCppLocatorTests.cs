using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

namespace eThangAgent.LlamaCpp.ACL.Tests;

public sealed class LlamaCppLocatorTests
{
  [Fact]
  public void Locate_PrefersTheConfiguredPathOverEverythingElse()
  {
    DirectoryInfo configured = TestTempRoot.CreateDirectory("configured");
    string configuredServer = Touch(configured, LlamaCppLocator.ServerExecutable);
    DirectoryInfo onPath = TestTempRoot.CreateDirectory("path");
    _ = Touch(onPath, LlamaCppLocator.ServerExecutable);

    LlamaCppLocator locator = new([onPath.FullName], []);
    Result<LlamaCppInstallation> found = locator.Locate(configured.FullName);

    Assert.True(found.IsSuccess);
    Assert.Equal(Path.GetFullPath(configuredServer), found.Value.ServerPath);
  }

  [Fact]
  public void Locate_FindsTheServerOnThePath()
  {
    DirectoryInfo onPath = TestTempRoot.CreateDirectory("path");
    string server = Touch(onPath, LlamaCppLocator.ServerExecutable);

    LlamaCppLocator locator = new([onPath.FullName], []);
    Result<LlamaCppInstallation> found = locator.Locate(null);

    Assert.True(found.IsSuccess);
    Assert.Equal(Path.GetFullPath(server), found.Value.ServerPath);
  }

  [Fact]
  public void Locate_FindsTheServerInAConventionalDirectory()
  {
    DirectoryInfo conventional = TestTempRoot.CreateDirectory("conventional");
    string server = Touch(conventional, LlamaCppLocator.ServerExecutable);

    LlamaCppLocator locator = new([], [conventional.FullName]);
    Result<LlamaCppInstallation> found = locator.Locate(null);

    Assert.True(found.IsSuccess);
    Assert.Equal(Path.GetFullPath(server), found.Value.ServerPath);
  }

  [Fact]
  public void Locate_NamesTheRefusalWhenNoServerIsInstalled()
  {
    LlamaCppLocator locator = new([], []);

    Result<LlamaCppInstallation> found = locator.Locate(null);

    Assert.False(found.IsSuccess);
    Assert.Equal(LlamaCppLocator.NotFoundCode, found.Error.Code);
    Assert.Contains("llama-server.exe", found.Error.Message, StringComparison.Ordinal);
  }

  private static string Touch(DirectoryInfo directory, string name)
  {
    string path = Path.Combine(directory.FullName, name);
    File.WriteAllBytes(path, []);
    return path;
  }
}
