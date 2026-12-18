using eThangAgent.TestSupport;

namespace eThangAgent.Cli.Tests;

/// <summary>The three spellings a workspace path may take, and the refusal for a path that
///     names no directory.</summary>
public sealed class WorkspaceArgumentTests
{
  /// <summary>An absolute path resolves to itself.</summary>
  [Fact]
  public void Resolve_ForAnAbsoluteDirectory_ReturnsIt()
  {
    DirectoryInfo workspace = TestTempRoot.CreateDirectory("ethang-cli-absolute");

    Result<string> resolved = WorkspaceArgument.Resolve(workspace.FullName);

    Assert.True(resolved.IsSuccess, resolved.Error?.Message);
    Assert.Equal(Path.GetFullPath(workspace.FullName), resolved.Value);
  }

  /// <summary>The current directory is a workspace like any other.</summary>
  [Fact]
  public void Resolve_ForTheCurrentDirectory_ReturnsAnAbsolutePath()
  {
    Result<string> resolved = WorkspaceArgument.Resolve(".");

    Assert.True(resolved.IsSuccess, resolved.Error?.Message);
    Assert.Equal(Path.GetFullPath("."), resolved.Value);
    Assert.True(Path.IsPathFullyQualified(resolved.Value));
  }

  /// <summary>A relative path resolves against the directory the launcher was run from.</summary>
  [Fact]
  public void Resolve_ForARelativeDirectory_ReturnsTheAbsolutePath()
  {
    // The probe is created under the current directory, so a relative path to it
    // exists on every machine. The run root is not guaranteed to share a volume
    // with the working directory, and a relative path cannot cross volumes.
    string name = "ethang-cli-relative-" + Guid.NewGuid().ToString("N");
    DirectoryInfo workspace = Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, name));
    try
    {
      Result<string> resolved = WorkspaceArgument.Resolve(name);

      Assert.True(resolved.IsSuccess, resolved.Error?.Message);
      Assert.Equal(Path.GetFullPath(workspace.FullName), resolved.Value);
    }
    finally
    {
      workspace.Delete(recursive: true);
    }
  }

  /// <summary>A trailing separator names the same directory and is not carried into the root
  ///     the desktop is handed.</summary>
  [Fact]
  public void Resolve_ForAPathWithATrailingSeparator_ReturnsTheRootWithoutOne()
  {
    DirectoryInfo workspace = TestTempRoot.CreateDirectory("ethang-cli-trailing");

    Result<string> resolved = WorkspaceArgument.Resolve(workspace.FullName + Path.DirectorySeparatorChar);

    Assert.True(resolved.IsSuccess, resolved.Error?.Message);
    Assert.Equal(Path.GetFullPath(workspace.FullName), resolved.Value);
  }

  /// <summary>A drive root keeps its own separator, because the drive letter without one
  ///     names the drive's current directory rather than the drive.</summary>
  [Fact]
  public void Resolve_ForADriveRoot_KeepsItsSeparator()
  {
    string root = Path.GetPathRoot(TestTempRoot.Root)!;
    Assert.True(Directory.Exists(root), $"'{root}' must exist for this test");

    Result<string> resolved = WorkspaceArgument.Resolve(root);

    Assert.True(resolved.IsSuccess, resolved.Error?.Message);
    Assert.Equal(root, resolved.Value);
  }

  /// <summary>A bare tilde is the user profile directory.</summary>
  [Fact]
  public void Resolve_ForABareTilde_ReturnsTheUserProfile()
  {
    string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    Assert.True(Directory.Exists(profile), "the user profile directory must exist for this test");

    Result<string> resolved = WorkspaceArgument.Resolve("~");

    Assert.True(resolved.IsSuccess, resolved.Error?.Message);
    Assert.Equal(Path.GetFullPath(profile), resolved.Value);
  }

  /// <summary>A tilde-relative path is expanded before the existence check, so the refusal
  ///     names the profile path the caller's spelling resolved to.</summary>
  [Fact]
  public void Resolve_ForATildeRelativePathThatIsNotThere_NamesTheResolvedPath()
  {
    string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    string absent = "~/ethang-cli-absent-" + Guid.NewGuid().ToString("N");

    Result<string> resolved = WorkspaceArgument.Resolve(absent);

    Assert.False(resolved.IsSuccess);
    Assert.Equal("WorkspaceNotFound", resolved.Error.Code);
    Assert.Contains(profile, resolved.Error.Message, StringComparison.Ordinal);
  }

  /// <summary>A path that names no directory is refused, and the refusal names what the
  ///     caller typed.</summary>
  [Fact]
  public void Resolve_ForAPathThatIsNotThere_Refuses()
  {
    string missing = Path.Combine(TestTempRoot.Root, "ethang-cli-missing-" + Guid.NewGuid().ToString("N"));

    Result<string> resolved = WorkspaceArgument.Resolve(missing);

    Assert.False(resolved.IsSuccess);
    Assert.Equal("WorkspaceNotFound", resolved.Error.Code);
    Assert.Contains(missing, resolved.Error.Message, StringComparison.Ordinal);
  }

  /// <summary>A file is not a workspace: the launch opens a directory or nothing.</summary>
  [Fact]
  public void Resolve_ForAFile_Refuses()
  {
    string path = TestTempRoot.FilePath("ethang-cli-file-" + Guid.NewGuid().ToString("N") + ".txt");
    File.WriteAllText(path, "not a workspace");

    Result<string> resolved = WorkspaceArgument.Resolve(path);

    Assert.False(resolved.IsSuccess);
    Assert.Equal("WorkspaceNotFound", resolved.Error.Code);
  }
}
