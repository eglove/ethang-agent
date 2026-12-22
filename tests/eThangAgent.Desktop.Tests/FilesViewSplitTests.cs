using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using eThangAgent.Desktop.Shell;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The Files pane's tree and file viewer are separated by a drag grip: dragging it
///     resizes the tree, and the tree keeps a floor so it cannot be dragged out of reach.
///     <para>PROCESS TIER: the suite drives a real Avalonia UI thread.</para></summary>
[Trait("Category", "Process")]
public sealed class FilesViewSplitTests : IDisposable
{
  private readonly string _root =
      Path.Combine(TestTempRoot.Root, "ethang-files-split-" + Guid.NewGuid().ToString("N"));

  public FilesViewSplitTests()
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

  private sealed class NoShell : IShellLaunch
  {
    public Result<bool> OpenInExplorer(string fullPath) => Result.Success(true);

    public Result<bool> OpenWithDefaultProgram(string fullPath) => Result.Success(true);
  }

  private FilesViewViewModel Build()
  {
    // CA2000: ownership of the viewer transfers to the Files view, which disposes it.
#pragma warning disable CA2000 // Ownership is transferred to the Files view, which disposes the viewer.
    FileViewerViewModel viewer = new(_root, new DiskFiles());
#pragma warning restore CA2000
    return new FilesViewViewModel(_root, viewer, fileSearch: null, contentSearch: null,
        marshal: render => render(), shell: new NoShell(),
        copy: _ => Task.CompletedTask);
  }

  /// <summary>Drags the pane's column grip by a horizontal distance and hands back the tree
  ///     column's width before and after.</summary>
  private static (double Before, double After) Drag(Window window, double dx)
  {
    GridSplitter grip = window.GetVisualDescendants().OfType<GridSplitter>()
        .First(splitter => splitter.ResizeDirection == GridResizeDirection.Columns);
    Grid host = Assert.IsType<Grid>(grip.Parent);
    double before = host.ColumnDefinitions[0].ActualWidth;

    Point topLeft = grip.TranslatePoint(new Point(0, 0), window)!.Value;
    Point bottomRight = grip.TranslatePoint(new Point(grip.Bounds.Width, grip.Bounds.Height), window)!.Value;
    Point start = new((topLeft.X + bottomRight.X) / 2, (topLeft.Y + bottomRight.Y) / 2);

    window.MouseDown(start, MouseButton.Left);
    Dispatcher.UIThread.RunJobs();
    window.MouseMove(new Point(start.X + dx, start.Y), RawInputModifiers.LeftMouseButton);
    Dispatcher.UIThread.RunJobs();
    window.MouseUp(new Point(start.X + dx, start.Y), MouseButton.Left);
    Dispatcher.UIThread.RunJobs();

    return (before, host.ColumnDefinitions[0].ActualWidth);
  }

  [AvaloniaFact]
  public void DraggingTheGrip_ResizesTheTree()
  {
    FilesViewViewModel vm = Build();
    try
    {
      Window window = new() { Width = 1000, Height = 600, Content = new FilesView { DataContext = vm } };
      window.Show();
      Dispatcher.UIThread.RunJobs();

      (double before, double after) = Drag(window, dx: 80);

      Assert.True(after > before + 40,
          $"dragging the grip 80 px right must widen the tree, but it went {before:F0} -> {after:F0}");
      window.Close();
    }
    finally
    {
      vm.Dispose();
    }
  }

  [AvaloniaFact]
  public void DraggingTheGripFarLeft_KeepsTheTreeOnScreen()
  {
    FilesViewViewModel vm = Build();
    try
    {
      Window window = new() { Width = 1000, Height = 600, Content = new FilesView { DataContext = vm } };
      window.Show();
      Dispatcher.UIThread.RunJobs();

      (_, double after) = Drag(window, dx: -600);

      Assert.True(after >= 160,
          $"the tree must keep its floor, but it shrank to {after:F0}");
      window.Close();
    }
    finally
    {
      vm.Dispose();
    }
  }
}
