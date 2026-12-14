using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUiDomain;
using Xunit;

namespace eThangAgent.WorkspaceUi.ACL.Tests;

/// <summary>The workspace's files, as a page reads them.</summary>
public sealed class WorkspaceUiFilesTests
{
  private static readonly WorkspaceUiFiles Files = new();

  /// <summary>A tree reads directories first, then names, so a page draws the order a
  ///     reader expects without deciding it itself.</summary>
  [Fact]
  public void List_OrdersDirectoriesFirstThenNames()
  {
    using TempWorkspace workspace = new();
    _ = workspace.Write("zeta.txt", "z");
    _ = workspace.Write("alpha.txt", "a");
    _ = Directory.CreateDirectory(Path.Combine(workspace.Root, "folder"));

    Result<IReadOnlyList<WorkspaceUiFileEntry>> listed = Files.List(workspace.Root, "");

    Assert.True(listed.IsSuccess);
    Assert.Equal(["folder", "alpha.txt", "zeta.txt"],
        listed.Value.Select(entry => entry.Name));
  }

  /// <summary>Tool state is not the workspace's content, so a tree never offers it.</summary>
  [Fact]
  public void List_OmitsToolDirectories()
  {
    using TempWorkspace workspace = new();
    _ = Directory.CreateDirectory(Path.Combine(workspace.Root, ".git"));
    _ = Directory.CreateDirectory(Path.Combine(workspace.Root, "node_modules"));
    _ = workspace.Write("kept.txt", "k");

    Result<IReadOnlyList<WorkspaceUiFileEntry>> listed = Files.List(workspace.Root, "");

    Assert.True(listed.IsSuccess);
    Assert.Equal(["kept.txt"], listed.Value.Select(entry => entry.Name));
  }

  /// <summary>A page cannot walk out of the workspace.</summary>
  [Theory]
  [InlineData("../outside.txt")]
  [InlineData("..\\outside.txt")]
  [InlineData("folder/../../outside.txt")]
  public void ReadText_WhenThePathEscapes_Refuses(string relativePath)
  {
    using TempWorkspace workspace = new();

    Result<string> read = Files.ReadText(workspace.Root, relativePath);

    Assert.False(read.IsSuccess);
    Assert.Equal("UiPathOutsideWorkspace", read.Error.Code);
  }

  /// <summary>A prefix is not a containment: a sibling directory whose name starts with the
  ///     root's is outside it.</summary>
  [Fact]
  public void ReadText_WhenThePathNamesASiblingWithTheSamePrefix_Refuses()
  {
    using TempWorkspace workspace = new();
    string sibling = workspace.Root + "-sibling";
    _ = Directory.CreateDirectory(sibling);
    try
    {
      File.WriteAllText(Path.Combine(sibling, "outside.txt"), "secret");

      Result<string> read = Files.ReadText(workspace.Root, "../" + Path.GetFileName(sibling)
          + "/outside.txt");

      Assert.False(read.IsSuccess);
      Assert.Equal("UiPathOutsideWorkspace", read.Error.Code);
    }
    finally
    {
      Directory.Delete(sibling, true);
    }
  }

  /// <summary>A file that is not text is refused rather than returned as noise.</summary>
  [Fact]
  public void ReadText_WhenTheFileIsBinary_Refuses()
  {
    using TempWorkspace workspace = new();
    File.WriteAllBytes(Path.Combine(workspace.Root, "image.bin"), [0x89, 0x50, 0x00, 0x4E]);

    Result<string> read = Files.ReadText(workspace.Root, "image.bin");

    Assert.False(read.IsSuccess);
    Assert.Equal("UiFileNotText", read.Error.Code);
  }

  /// <summary>An ordinary file comes back as its text.</summary>
  [Fact]
  public void ReadText_WhenTheFileIsText_ReturnsIt()
  {
    using TempWorkspace workspace = new();
    _ = workspace.Write("notes.md", "# hello");

    Result<string> read = Files.ReadText(workspace.Root, "notes.md");

    Assert.True(read.IsSuccess);
    Assert.Equal("# hello", read.Value);
  }
}
