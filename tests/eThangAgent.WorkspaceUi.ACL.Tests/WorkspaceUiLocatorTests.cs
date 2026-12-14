using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUiDomain;
using Xunit;

namespace eThangAgent.WorkspaceUi.ACL.Tests;

/// <summary>Finding a workspace's UI, and finding nothing when it has none.</summary>
public sealed class WorkspaceUiLocatorTests
{
  /// <summary>The entry module is the whole declaration.</summary>
  [Fact]
  public void Locate_WhenTheEntryExists_ReturnsItsSource()
  {
    using TempWorkspace workspace = new();
    string entry = workspace.WriteUi("export const x = 1");

    Result<WorkspaceUiSource?> located = new DirectoryWorkspaceUiLocator().Locate(workspace.Root);

    Assert.True(located.IsSuccess);
    WorkspaceUiSource source = Assert.IsType<WorkspaceUiSource>(located.Value);
    Assert.Equal(entry, source.Entry);
    Assert.Equal(Path.Combine(workspace.Root, ".ethang", "ui"), source.Directory);
  }

  /// <summary>A workspace that never authored a UI is a success holding nothing, not a
  ///     failure: having no UI is an ordinary state.</summary>
  [Fact]
  public void Locate_WhenThereIsNoUi_ReturnsNothing()
  {
    using TempWorkspace workspace = new();

    Result<WorkspaceUiSource?> located = new DirectoryWorkspaceUiLocator().Locate(workspace.Root);

    Assert.True(located.IsSuccess);
    Assert.Null(located.Value);
  }

  /// <summary>A directory without the entry module is not a UI.</summary>
  [Fact]
  public void Locate_WhenTheDirectoryHoldsNoEntry_ReturnsNothing()
  {
    using TempWorkspace workspace = new();
    _ = workspace.Write(".ethang/ui/other.ts", "export const x = 1");

    Result<WorkspaceUiSource?> located = new DirectoryWorkspaceUiLocator().Locate(workspace.Root);

    Assert.True(located.IsSuccess);
    Assert.Null(located.Value);
  }

  /// <summary>A relative root cannot be resolved, so it is refused rather than guessed at.
  ///     </summary>
  [Fact]
  public void Locate_WhenTheRootIsRelative_Refuses()
  {
    Result<WorkspaceUiSource?> located = new DirectoryWorkspaceUiLocator().Locate("relative/path");

    Assert.False(located.IsSuccess);
    Assert.Equal("WorkspaceNotAbsolute", located.Error.Code);
  }
}
