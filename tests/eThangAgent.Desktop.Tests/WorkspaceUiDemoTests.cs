using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUi.ACL;
using eThangAgent.WorkspaceUiDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The demo UI this repository ships in its own <c>.ethang/ui</c>.
///     <para>IT IS THE REFERENCE A WORKSPACE AUTHOR COPIES, so it is compiled here against
///     the assemblies the desktop ships. A seam renamed or a dependency dropped fails this
///     test before a reader ever opens the tab.</para></summary>
public sealed class WorkspaceUiDemoTests
{
  /// <summary>The repository's own UI compiles and loads against the desktop's assemblies.
  ///     </summary>
  [Fact]
  public void DemoUi_CompilesAndLoads()
  {
    string root = RepositoryRoot();
    Result<WorkspaceUiSource?> located = new DirectoryWorkspaceUiLocator().Locate(root);
    Assert.True(located.IsSuccess);
    Assert.NotNull(located.Value);

    Result<WorkspaceUiAssembly> loaded = WorkspaceUiLoader.Load(located.Value,
        TestContext.Current.CancellationToken);
    Assert.True(loaded.IsSuccess, loaded.IsSuccess ? string.Empty : loaded.Error.Message);
    loaded.Value.Dispose();
  }

  /// <summary>The repository root: the nearest ancestor of the test binary that carries the
  ///     demo UI.</summary>
  /// <returns>The absolute directory.</returns>
  private static string RepositoryRoot()
  {
    string? directory = AppContext.BaseDirectory;
    while (directory is not null
        && !File.Exists(Path.Combine(directory, ".ethang", "ui", "Main.cs")))
    {
      directory = Path.GetDirectoryName(directory);
    }

    Assert.NotNull(directory);
    return directory;
  }
}
