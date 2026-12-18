using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.Desktop.Markdown;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using MarkView.Avalonia;
using MarkView.Avalonia.Rendering;

namespace eThangAgent.Desktop.Tests;

/// <summary>A rendered markdown link in a window bound to a workspace: a target that names a
///     workspace file opens it in the Files tab, and nothing else reaches the OS launcher.
///     <para>PROCESS TIER: the suite drives a real Avalonia UI thread.</para></summary>
[Trait("Category", "Process")]
public sealed class MarkdownLinkRoutingTests : IDisposable
{
  private readonly string _root =
      Path.Combine(TestTempRoot.Root, "ethang-md-link-" + Guid.NewGuid().ToString("N"));

  public MarkdownLinkRoutingTests()
  {
    _ = Directory.CreateDirectory(Path.Combine(_root, "src"));
    File.WriteAllText(Path.Combine(_root, "src", "App.cs"), "one\ntwo\nthree");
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

  /// <summary>A shell bound to this test's workspace, over the workspace's own services so a
  ///     file's text actually loads.</summary>
  private (MainViewModel Shell, WorkspaceServices Services, TestAppDatabase Database) Shell()
  {
    TestAppDatabase database = TestAppDatabase.Create();
    WorkspaceServices services = WorkspaceComposition.CreateWorkspace(
        new AgentSettings(
            new OpenRouterSettings(null, new Uri("https://openrouter.test")),
            new AgentRunOptions(null, 2)),
        _root,
        database.Database);
    MainViewModel shell = new(
        (_, _) => Task.FromResult(Result.Failure<AgentSession>(
            new DomainError("Unused", "a test opens no session."))),
        new MainViewModelOptions
        {
          WorkspaceRoot = _root,
          UiMarshal = action => action(),
          WorkspaceServicesFactory = _ => services,
        });
    return (shell, services, database);
  }

  private static (Window Window, AgentMarkdownBlock Block) Show(MainViewModel shell)
  {
    Window window = new() { Width = 400, Height = 300, DataContext = shell };
    AgentMarkdownBlock block = new() { MarkdownText = "see [App](src/App.cs)", IsOpen = false };
    window.Content = block;
    window.Show();
    Dispatcher.UIThread.RunJobs();
    return (window, block);
  }

  private static void Click(AgentMarkdownBlock block, string url)
  {
    MarkdownViewer viewer = Assert.IsType<MarkdownViewer>(block.Content);
    viewer.RaiseEvent(new LinkClickedEventArgs(url) { RoutedEvent = MarkdownViewer.LinkClickedEvent });
    Dispatcher.UIThread.RunJobs();
  }

  [AvaloniaFact]
  public async Task AnInternalLink_OpensTheFileInTheFilesTab()
  {
    (MainViewModel shell, WorkspaceServices services, TestAppDatabase database) = Shell();
    (Window window, AgentMarkdownBlock block) = Show(shell);
    try
    {
      Click(block, "src/App.cs");
      await WaitAsync(() => shell.Workbench?.Files.SelectedPath == AppPath).ConfigureAwait(true);
      await WaitAsync(() => shell.Workbench?.Files.Viewer.Text == "one\ntwo\nthree").ConfigureAwait(true);

      Assert.Equal(WorkspaceView.Files, shell.Workbench!.SelectedView);
      Assert.Equal(AppPath, shell.Workbench.Files.Viewer.CurrentPath);
    }
    finally
    {
      window.Close();
      await services.DisposeAsync().ConfigureAwait(true);
      database.Dispose();
    }
  }

  [AvaloniaFact]
  public async Task ALineFragment_LandsOnThatLine()
  {
    (MainViewModel shell, WorkspaceServices services, TestAppDatabase database) = Shell();
    (Window window, AgentMarkdownBlock block) = Show(shell);
    try
    {
      Click(block, "src/App.cs#L2");
      await WaitAsync(() => shell.Workbench?.Files.Viewer.Reveal is not null).ConfigureAwait(true);

      Assert.Equal(2, shell.Workbench!.Files.Viewer.Reveal?.Line);
    }
    finally
    {
      window.Close();
      await services.DisposeAsync().ConfigureAwait(true);
      database.Dispose();
    }
  }

  [AvaloniaFact]
  public async Task ALinkOutsideTheWorkspace_NeverReachesTheOs()
  {
    string? launched = null;
    MarkdownLinkLauncher.Override = url =>
    {
      launched = url;
      return true;
    };
    (MainViewModel shell, WorkspaceServices services, TestAppDatabase database) = Shell();
    (Window window, AgentMarkdownBlock block) = Show(shell);
    try
    {
      Click(block, "file:///C:/Windows/win.ini");
      Click(block, "../outside.cs");

      Assert.Null(launched);
      Assert.NotEqual(WorkspaceView.Files, shell.Workbench!.SelectedView);
    }
    finally
    {
      MarkdownLinkLauncher.Override = null;
      window.Close();
      await services.DisposeAsync().ConfigureAwait(true);
      database.Dispose();
    }
  }

  /// <summary>A file the workspace does not hold is refused, and the view stays where it
  ///     was: a link names a file to open, never a reason to leave the reader's tab.</summary>
  [Fact]
  public async Task OpenFile_ForAFileThatIsNotThere_IsRefused()
  {
    (MainViewModel shell, WorkspaceServices services, TestAppDatabase database) = Shell();
    try
    {
      Result<bool> opened = await shell.OpenFileAsync("src/Missing.cs").ConfigureAwait(true);

      Assert.False(opened.IsSuccess);
      Assert.Equal("FileNotFound", opened.Error.Code);
      Assert.NotEqual(WorkspaceView.Files, shell.Workbench!.SelectedView);
    }
    finally
    {
      await services.DisposeAsync().ConfigureAwait(true);
      database.Dispose();
    }
  }

  private static async Task WaitAsync(Func<bool> condition)
  {
    DateTimeOffset deadline = DateTimeOffset.UtcNow + TestCeiling.Value;
    while (DateTimeOffset.UtcNow < deadline)
    {
      if (condition())
      {
        return;
      }

      Dispatcher.UIThread.RunJobs();
      await Task.Delay(20, TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    Assert.Fail("the condition never became true within the ceiling.");
  }
}
