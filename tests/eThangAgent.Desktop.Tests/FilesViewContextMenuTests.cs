using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using eThangAgent.Desktop.Shell;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The Files tab's right-click menu, asserted against the rendered tree: a file row
///     and the open file both offer the four actions, and each one reaches the shell or the
///     clipboard with the file's own path.
///     <para>PROCESS TIER: the suite drives a real Avalonia UI thread.</para></summary>
[Trait("Category", "Process")]
public sealed class FilesViewContextMenuTests : IDisposable
{
  private readonly string _root =
      Path.Combine(TestTempRoot.Root, "ethang-files-menu-" + Guid.NewGuid().ToString("N"));

  public FilesViewContextMenuTests()
  {
    _ = Directory.CreateDirectory(Path.Combine(_root, "src"));
    File.WriteAllText(Path.Combine(_root, "src", "App.cs"), "class App {}");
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

  private string AppPath => Path.Combine(_root, "src", "App.cs");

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

    public Result<bool> OpenInExplorer(string fullPath)
    {
      Calls.Add("explorer:" + fullPath);
      return Result.Success(true);
    }

    public Result<bool> OpenWithDefaultProgram(string fullPath)
    {
      Calls.Add("default:" + fullPath);
      return Result.Success(true);
    }
  }

  private static readonly string[] ExpectedHeaders =
  [
    "Copy relative path",
    "Copy full path",
    "Open in Explorer",
    "Open with default program",
  ];

  private FilesViewViewModel Build(FakeShell shell, List<string> copied)
  {
    // CA2000: ownership of the viewer transfers to the Files view, which disposes it.
#pragma warning disable CA2000 // Ownership is transferred to the Files view, which disposes the viewer.
    FileViewerViewModel viewer = new(_root, new DiskFiles());
#pragma warning restore CA2000
    return new FilesViewViewModel(_root, viewer, fileSearch: null, contentSearch: null,
        marshal: render => render(), shell: shell, copy: text =>
        {
          copied.Add(text);
          return Task.CompletedTask;
        });
  }

  [AvaloniaFact]
  public async Task AFileRow_OffersTheFourActions_AndEachReachesTheShell()
  {
    FakeShell shell = new();
    List<string> copied = [];
    FilesViewViewModel vm = Build(shell, copied);
    try
    {
      _ = await vm.OpenFileAsync(AppPath, line: null).ConfigureAwait(true);
      Window window = new() { Width = 1000, Height = 600, Content = new FilesView { DataContext = vm } };
      window.Show();
      Dispatcher.UIThread.RunJobs();

      Button row = window.GetVisualDescendants().OfType<Button>()
          .First(button => button.Tag is FileTreeRowViewModel file && !file.IsDirectory);
      ContextMenu menu = Assert.IsType<ContextMenu>(row.ContextMenu);
      menu.Open(row);
      Dispatcher.UIThread.RunJobs();

      MenuItem[] items = [.. menu.Items.OfType<MenuItem>()];
      Assert.Equal(ExpectedHeaders, items.Select(item => item.Header));

      items[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
      items[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
      items[2].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
      items[3].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
      Dispatcher.UIThread.RunJobs();

      Assert.Equal(["src/App.cs", AppPath], copied);
      Assert.Equal(["explorer:" + AppPath, "default:" + AppPath], shell.Calls);
      window.Close();
    }
    finally
    {
      vm.Dispose();
    }
  }

  [AvaloniaFact]
  public async Task TheOpenFile_OffersTheSameFourActions()
  {
    FakeShell shell = new();
    List<string> copied = [];
    FilesViewViewModel vm = Build(shell, copied);
    try
    {
      await vm.RefreshAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
      Window window = new() { Width = 1000, Height = 600, Content = new FilesView { DataContext = vm } };
      window.Show();
      Dispatcher.UIThread.RunJobs();

      _ = await vm.OpenFileAsync(AppPath, line: null).ConfigureAwait(true);
      Dispatcher.UIThread.RunJobs();

      Border panel = window.GetVisualDescendants().OfType<Border>()
          .First(border => border.ContextMenu is not null);
      ContextMenu menu = Assert.IsType<ContextMenu>(panel.ContextMenu);
      menu.Open(panel);
      Dispatcher.UIThread.RunJobs();

      MenuItem[] items = [.. menu.Items.OfType<MenuItem>()];
      Assert.Equal(ExpectedHeaders, items.Select(item => item.Header));

      items[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
      items[2].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
      Dispatcher.UIThread.RunJobs();

      Assert.Equal(["src/App.cs"], copied);
      Assert.Equal(["explorer:" + AppPath], shell.Calls);
      window.Close();
    }
    finally
    {
      vm.Dispose();
    }
  }
}
