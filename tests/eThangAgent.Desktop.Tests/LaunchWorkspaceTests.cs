using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The workspace a launch named on its command line: the three spellings a caller may
///     type resolve to one absolute root, and a path that names no directory resolves to
///     nothing.</summary>
public sealed class LaunchWorkspaceTests
{
  /// <summary>An absolute directory is the root, normalized.</summary>
  [Fact]
  public void Resolve_ForAnAbsoluteDirectory_ReturnsTheNormalizedRoot()
  {
    DirectoryInfo workspace = TestTempRoot.CreateDirectory("ethang-launch-workspace");

    string? root = LaunchWorkspace.Resolve(workspace.FullName);

    Assert.Equal(WorkspaceIdentity.Normalize(workspace.FullName), root);
  }

  /// <summary>The current directory is a workspace like any other, and it resolves to an
  ///     absolute root rather than to the dot the caller typed.</summary>
  [Fact]
  public void Resolve_ForTheCurrentDirectory_ReturnsAnAbsoluteRoot()
  {
    string? root = LaunchWorkspace.Resolve(".");

    Assert.NotNull(root);
    Assert.True(Path.IsPathFullyQualified(root), $"'{root}' must be an absolute path");
    Assert.Equal(WorkspaceIdentity.Normalize(Path.GetFullPath(".")), root);
  }

  /// <summary>A relative path resolves against the directory the process was started in.
  ///     </summary>
  [Fact]
  public void Resolve_ForARelativeDirectory_ReturnsTheAbsoluteRoot()
  {
    // The probe is created under the current directory, so a relative path to it
    // exists on every machine. The run root is not guaranteed to share a volume
    // with the working directory, and a relative path cannot cross volumes.
    string name = "ethang-launch-relative-" + Guid.NewGuid().ToString("N");
    DirectoryInfo workspace = Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, name));
    try
    {
      string? root = LaunchWorkspace.Resolve(name);

      Assert.Equal(WorkspaceIdentity.Normalize(workspace.FullName), root);
    }
    finally
    {
      workspace.Delete(recursive: true);
    }
  }

  /// <summary>Another spelling of one directory is the same root, so a trailing separator
  ///     never mints a second workspace.</summary>
  [Fact]
  public void Resolve_ForAnotherSpellingOfOneDirectory_ReturnsTheSameRoot()
  {
    DirectoryInfo workspace = TestTempRoot.CreateDirectory("ethang-launch-spelling");

    string? root = LaunchWorkspace.Resolve(workspace.FullName + Path.DirectorySeparatorChar);

    Assert.Equal(WorkspaceIdentity.Normalize(workspace.FullName), root);
  }

  /// <summary>A launch that named no workspace resolves to nothing, which is the launcher.
  ///     </summary>
  [Fact]
  public void Resolve_WithNoArgument_ReturnsNothing()
  {
    Assert.Null(LaunchWorkspace.Resolve(null));
    Assert.Null(LaunchWorkspace.Resolve("  "));
  }

  /// <summary>A path that names no directory has no workspace behind it.</summary>
  [Fact]
  public void Resolve_ForAPathThatIsNotThere_ReturnsNothing()
  {
    string missing = Path.Combine(TestTempRoot.Root, "ethang-launch-absent-" + Guid.NewGuid().ToString("N"));
    Assert.False(Directory.Exists(missing));

    Assert.Null(LaunchWorkspace.Resolve(missing));
  }
}
