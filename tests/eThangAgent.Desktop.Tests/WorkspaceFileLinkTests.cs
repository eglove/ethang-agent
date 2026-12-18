using eThangAgent.Desktop.Markdown;
using eThangAgent.TestSupport;

namespace eThangAgent.Desktop.Tests;

/// <summary>Resolving a markdown link target against a workspace root: which targets name a
///     workspace file, which line they name, and which are refused.</summary>
public sealed class WorkspaceFileLinkTests : IDisposable
{
  private readonly string _root =
      Path.Combine(TestTempRoot.Root, "ethang-link-" + Guid.NewGuid().ToString("N"));

  public WorkspaceFileLinkTests()
  {
    _ = Directory.CreateDirectory(Path.Combine(_root, "src", "nested"));
    File.WriteAllText(Path.Combine(_root, "src", "App.cs"), "class App {}");
    File.WriteAllText(Path.Combine(_root, "src", "nested", "Deep.cs"), "class Deep {}");
    File.WriteAllText(Path.Combine(_root, "my file.txt"), "spaces");
  }

  public void Dispose()
  {
    try
    {
      Directory.Delete(_root, true);
    }
    catch (IOException)
    {
      // best-effort temp cleanup
    }
    catch (UnauthorizedAccessException)
    {
      // best-effort temp cleanup
    }

    GC.SuppressFinalize(this);
  }

  private string Full(string relative) => Path.Combine(_root, relative);

  [Fact]
  public void RelativePath_ResolvesToTheFile()
  {
    Assert.True(WorkspaceFileLink.TryParse("src/App.cs", _root, out WorkspaceFileLink link));

    Assert.Equal(Full(Path.Combine("src", "App.cs")), link.FullPath);
    Assert.Null(link.Line);
  }

  [Theory]
  [InlineData("src/App.cs#L12", 12)]
  [InlineData("src/App.cs#l12", 12)]
  [InlineData("src/App.cs#12", 12)]
  public void LineFragment_NamesTheLine(string target, int expected)
  {
    Assert.True(WorkspaceFileLink.TryParse(target, _root, out WorkspaceFileLink link));

    Assert.Equal(expected, link.Line);
  }

  [Theory]
  [InlineData("src/App.cs#section")]
  [InlineData("src/App.cs#L0")]
  [InlineData("src/App.cs#")]
  public void FragmentThatNamesNoLine_LeavesTheLineEmpty(string target)
  {
    Assert.True(WorkspaceFileLink.TryParse(target, _root, out WorkspaceFileLink link));

    Assert.Null(link.Line);
  }

  [Fact]
  public void AbsolutePathInsideTheWorkspace_Resolves()
  {
    string path = Full(Path.Combine("src", "nested", "Deep.cs"));

    Assert.True(WorkspaceFileLink.TryParse(path, _root, out WorkspaceFileLink link));
    Assert.Equal(path, link.FullPath);
  }

  [Fact]
  public void FileUriInsideTheWorkspace_Resolves()
  {
    string path = Full(Path.Combine("src", "App.cs"));

    Assert.True(WorkspaceFileLink.TryParse(new Uri(path).AbsoluteUri, _root, out WorkspaceFileLink link));
    Assert.Equal(path, link.FullPath);
  }

  [Fact]
  public void PercentEncodedPath_Resolves()
  {
    Assert.True(WorkspaceFileLink.TryParse("my%20file.txt", _root, out WorkspaceFileLink link));

    Assert.Equal(Full("my file.txt"), link.FullPath);
  }

  [Theory]
  [InlineData("../outside.cs")]
  [InlineData("src/../../outside.cs")]
  [InlineData("https://example.com/src/App.cs")]
  [InlineData("mailto:someone@example.com")]
  [InlineData("src")]
  [InlineData("src/Missing.cs")]
  [InlineData("")]
  [InlineData("   ")]
  public void TargetThatNamesNoWorkspaceFile_IsRefused(string target)
      => Assert.False(WorkspaceFileLink.TryParse(target, _root, out _));

  [Fact]
  public void AbsolutePathOutsideTheWorkspace_IsRefused()
  {
    string outside = Path.Combine(TestTempRoot.Root, "ethang-outside-" + Guid.NewGuid().ToString("N") + ".cs");
    File.WriteAllText(outside, "class Outside {}");
    try
    {
      Assert.False(WorkspaceFileLink.TryParse(outside, _root, out _));
    }
    finally
    {
      File.Delete(outside);
    }
  }
}
