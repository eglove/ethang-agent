using eThangAgent.Desktop.Shell;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The Files view opening a file by path, and the four context-menu actions: a link, a
///     git heading, and a right-click all end in the same view.</summary>
public sealed class FilesViewFileLinkTests : IDisposable
{
  private readonly string _root =
      Path.Combine(TestTempRoot.Root, "ethang-files-link-" + Guid.NewGuid().ToString("N"));

  public FilesViewFileLinkTests()
  {
    _ = Directory.CreateDirectory(Path.Combine(_root, "src", "nested"));
    File.WriteAllText(Path.Combine(_root, "src", "nested", "Deep.cs"), "one\ntwo\nthree");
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

  private string Deep => Path.Combine(_root, "src", "nested", "Deep.cs");

  private sealed class DiskFiles : IFileSystemAccess
  {
    public Task<Result<FileRead>> ReadLinesAsync(
        string path, int startLine, int endLine, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<FileRead>(new DomainError("Unsupported", "lines are not read here")));

    public async Task<Result<byte[]>> ReadBytesAsync(string path, CancellationToken ct = default)
        => File.Exists(path)
            ? Result.Success(await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false))
            : Result.Failure<byte[]>(new DomainError("FileNotFound", $"File not found: {path}"));
  }

  private sealed class FakeShell : IShellLaunch
  {
    public List<string> Calls { get; } = [];

    public Result<bool> Answer { get; set; } = Result.Success(true);

    public Result<bool> OpenInExplorer(string fullPath)
    {
      Calls.Add("explorer:" + fullPath);
      return Answer;
    }

    public Result<bool> OpenWithDefaultProgram(string fullPath)
    {
      Calls.Add("default:" + fullPath);
      return Answer;
    }
  }

  private FilesViewViewModel Build(IShellLaunch? shell = null, Func<string, Task>? copy = null)
  {
    // CA2000: ownership of the viewer transfers to the Files view, which disposes it.
#pragma warning disable CA2000 // Ownership is transferred to the Files view, which disposes the viewer.
    FileViewerViewModel viewer = new(_root, new DiskFiles());
#pragma warning restore CA2000
    return new FilesViewViewModel(_root, viewer, fileSearch: null, contentSearch: null,
        marshal: render => render(), shell: shell, copy: copy);
  }

  [Fact]
  public async Task OpenFile_ExpandsTheTreeToTheFile_SelectsIt_AndShowsIt()
  {
    using FilesViewViewModel vm = Build();

    bool opened = await vm.OpenFileAsync(Deep, line: null);

    Assert.True(opened);
    Assert.Equal(Deep, vm.SelectedPath);
    Assert.Equal(Deep, vm.Viewer.CurrentPath);
    Assert.Equal(FileViewerKind.Text, vm.Viewer.Kind);
    Assert.Equal("one\ntwo\nthree", vm.Viewer.Text);
    FileTreeRowViewModel row = Assert.Single(vm.Rows, candidate => candidate.FullPath == Deep);
    Assert.True(row.IsSelected);
    Assert.Contains(vm.Rows, candidate => candidate.Name == "src" && candidate.IsExpanded);
    Assert.Contains(vm.Rows, candidate => candidate.Name == "nested" && candidate.IsExpanded);
  }

  [Fact]
  public async Task OpenFile_WithALine_RevealsIt()
  {
    using FilesViewViewModel vm = Build();

    _ = await vm.OpenFileAsync(Deep, line: 3);

    Assert.Equal(3, vm.Viewer.Reveal?.Line);
  }

  [Fact]
  public async Task OpenFile_OutsideTheWorkspace_IsRefused()
  {
    string outside = Path.Combine(TestTempRoot.Root, "ethang-outside-" + Guid.NewGuid().ToString("N") + ".cs");
    await File.WriteAllTextAsync(outside, "class Outside {}", TestContext.Current.CancellationToken);
    try
    {
      using FilesViewViewModel vm = Build();

      Assert.False(await vm.OpenFileAsync(outside, line: null));
      Assert.Null(vm.SelectedPath);
      Assert.Null(vm.Viewer.CurrentPath);
    }
    finally
    {
      File.Delete(outside);
    }
  }

  [Fact]
  public async Task OpenFile_ThatIsNotThere_IsRefused()
  {
    using FilesViewViewModel vm = Build();

    Assert.False(await vm.OpenFileAsync(Path.Combine(_root, "src", "Missing.cs"), line: null));
    Assert.Null(vm.SelectedPath);
  }

  [Fact]
  public async Task CopyRelativePath_WritesTheLinkForm()
  {
    List<string> copied = [];
    using FilesViewViewModel vm = Build(copy: text =>
    {
      copied.Add(text);
      return Task.CompletedTask;
    });

    await vm.CopyRelativePathAsync(Deep);

    Assert.Equal(["src/nested/Deep.cs"], copied);
  }

  [Fact]
  public async Task CopyFullPath_WritesTheAbsolutePath()
  {
    List<string> copied = [];
    using FilesViewViewModel vm = Build(copy: text =>
    {
      copied.Add(text);
      return Task.CompletedTask;
    });

    await vm.CopyFullPathAsync(Deep);

    Assert.Equal([Deep], copied);
  }

  [Fact]
  public void OpenInExplorer_AsksTheShellForTheFile()
  {
    FakeShell shell = new();
    using FilesViewViewModel vm = Build(shell);

    Result<bool> result = vm.OpenInExplorer(Deep);

    Assert.True(result.IsSuccess);
    Assert.Equal(["explorer:" + Deep], shell.Calls);
    Assert.Null(vm.Notice);
  }

  [Fact]
  public void OpenWithDefaultProgram_AsksTheShellForTheFile()
  {
    FakeShell shell = new();
    using FilesViewViewModel vm = Build(shell);

    Result<bool> result = vm.OpenWithDefaultProgram(Deep);

    Assert.True(result.IsSuccess);
    Assert.Equal(["default:" + Deep], shell.Calls);
  }

  [Fact]
  public void ARefusedShellAct_SaysWhyInTheView()
  {
    FakeShell shell = new()
    {
      Answer = Result.Failure<bool>(new DomainError("ShellLaunchFailed", "no explorer here")),
    };
    using FilesViewViewModel vm = Build(shell);

    Result<bool> result = vm.OpenInExplorer(Deep);

    Assert.False(result.IsSuccess);
    Assert.Equal("no explorer here", vm.Notice);
    Assert.True(vm.HasNotice);
  }

  [Fact]
  public void NoShellWired_RefusesAndSaysSo()
  {
    using FilesViewViewModel vm = Build();

    Result<bool> result = vm.OpenWithDefaultProgram(Deep);

    Assert.False(result.IsSuccess);
    Assert.Equal("ShellUnavailable", result.Error.Code);
    Assert.True(vm.HasNotice);
  }
}
