using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.FileSystem.ACL.Tests;

/// <summary>Path-kind mistakes teach the right tool: reading a directory says read reads one
///     file, and searching a file says the search takes the directory that contains it.</summary>
public sealed class PathGuidanceTests
{
  private readonly string _dir = TestTempRoot.CreateDirectory("ethang-guidance").FullName;

  [Fact]
  public async Task ReadLines_OnADirectory_NamesTheDirectoryMistake()
  {
    using DirectFileSystemAccess access = new(TextConventionStub.For(LineEnding.Lf));

    Result<FileRead> result = await access.ReadLinesAsync(_dir, 1, 10,
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.False(result.IsSuccess);
    Assert.Equal("PathIsDirectory", result.Error.Code);
    Assert.Contains("find_files or grep", result.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public async Task FindFiles_OnAFile_NamesTheDirectoryToPass()
  {
    string file = Path.Combine(_dir, "note.txt");
    await File.WriteAllTextAsync(file, "hello", TestContext.Current.CancellationToken).ConfigureAwait(true);
    DirectFileSearchAccess access = new();

    Result<IReadOnlyList<string>> result = await access.EnumerateFilesAsync(file, "*", false,
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.False(result.IsSuccess);
    Assert.Equal("PathIsNotDirectory", result.Error.Code);
    Assert.Contains(_dir, result.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ReadLines_OnAMissingPath_StillSaysFileNotFound()
  {
    using DirectFileSystemAccess access = new(TextConventionStub.For(LineEnding.Lf));
    string missing = Path.Combine(_dir, "missing.txt");

    Result<FileRead> result = await access.ReadLinesAsync(missing, 1, 10,
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.False(result.IsSuccess);
    Assert.Equal("FileNotFound", result.Error.Code);
  }
}
