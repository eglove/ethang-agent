using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.Desktop;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.WorkflowDomain;
using eThangAgent.WorkspaceUi.ACL;
using eThangAgent.WorkspaceUiDomain;

namespace eThangAgent.Demos;

/// <summary>Renders the harness's own window on a materialized demo workspace, at twice the
///     prose width, so the docs site shows what the application actually looks like.
///     <para>NOTHING IS DRAWN IN PLACE OF THE APP. The window is the desktop's own
///     WorkspaceViewsView over a real WorkbenchViewModel: the tab strip is the strip the
///     window builds, the workflow graph is the run's journal, and a workspace UI is that
///     workspace's own compiled source handed the workspace's real seams.</para>
///     <para>EVERY STEP RUNS ON THE UI THREAD. Avalonia's controls are thread-affine, and a
///     continuation after an await resumes on the pool, so the wait for the views' own
///     asynchronous reads is a pump of the dispatcher rather than a task delay.</para></summary>
internal static class Shots
{
  /// <summary>The prose measure the site renders a figure at.</summary>
  private const int Width = 840;

  /// <summary>The window height the harness is rendered at.</summary>
  private const int Height = 560;

  /// <summary>Renders one view of the harness on <paramref name="root"/> into
  ///     <paramref name="output"/>.</summary>
  /// <param name="root">The materialized demo workspace.</param>
  /// <param name="output">The PNG to write.</param>
  /// <param name="view">The tab to open: ui, agents, workflows, ledger, git, files, database.</param>
  internal static void Run(string root, string output, string view)
  {
    string workspace = Path.GetFullPath(root);
    string? directory = Path.GetDirectoryName(Path.GetFullPath(output));
    if (directory is not null)
    {
      _ = Directory.CreateDirectory(directory);
    }

    _ = AppBuilder.Configure<App>()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .UseSkia()
        .SetupWithoutStarting();

    AgentSettings settings = new(
        new OpenRouterSettings("sk-or-demo", new UriBuilder(Uri.UriSchemeHttp, "127.0.0.1", 1).Uri),
        new AgentRunOptions(null, 2));
    AppDatabase database = new();
    WorkspaceUiHost host = new(
        (_, _) => Task.FromResult(Result.Failure<AgentId>(
            new DomainError("Unavailable", "the screenshot host launches nothing."))),
        (_, _) => Task.FromResult(Result.Failure<WorkspaceUiAgentOutcome>(
            new DomainError("Unavailable", "the screenshot host runs no turn."))),
        _ => Task.FromResult(Result.Failure<IWorkflowGraphRunner>(
            new DomainError("Unavailable", "the screenshot host drives no run."))),
        (_, _, _) => Task.FromResult(Result.Failure<bool>(
            new DomainError("Unavailable", "the screenshot host opens no file."))));

    Result<WorkspaceUiContext> context = WorkspaceUiContextFactory.Create(
        settings, workspace, database, host);
    if (!context.IsSuccess)
    {
      throw new InvalidOperationException("context: " + context.Error.Message);
    }

    WorkspaceUiContext seams = context.Value;
    // The workbench owns every view-model it is handed and disposes them with itself.
#pragma warning disable CA2000 // ownership transfers to the workbench
    WorkbenchViewModel workbench = new(
        new WorkflowsViewViewModel(seams.Workflows, signal: null, render => render()),
        new GitViewViewModel(workspace, seams.Git, render => render()),
        new FilesViewViewModel(workspace, new FileViewerViewModel(workspace, seams.Files),
            marshal: render => render()),
        ledgers: null,
        ui: new WorkspaceUiViewModel(workspace, () => context, render => render()),
        database: null);
#pragma warning restore CA2000

    workbench.Select(View(view));
    Render(workbench, output);
    workbench.Dispose();
    seams.DisposeAsync().AsTask().GetAwaiter().GetResult();
  }

  /// <summary>The tab the name asks for; an unknown name is refused rather than guessed.
  ///     </summary>
  private static WorkspaceView View(string name) => name.ToUpperInvariant() switch
  {
    "UI" => WorkspaceView.Ui,
    "AGENTS" => WorkspaceView.Agents,
    "WORKFLOWS" => WorkspaceView.Workflows,
    "LEDGER" => WorkspaceView.Ledger,
    "GIT" => WorkspaceView.Git,
    "FILES" => WorkspaceView.Files,
    "DATABASE" => WorkspaceView.Database,
    _ => throw new ArgumentException($"unknown view '{name}'.", nameof(name)),
  };

  /// <summary>Shows the harness window and writes it at twice the pixel density.</summary>
  private static void Render(WorkbenchViewModel workbench, string path)
  {
    Window window = new()
    {
      Width = Width,
      Height = Height,
      Content = new WorkspaceViewsView { DataContext = workbench },
    };
    window.Show();

    // The views read their seams asynchronously; pumping the dispatcher lets those
    // continuations run and the window lay itself out.
    for (int pass = 0; pass < 60; pass++)
    {
      Dispatcher.UIThread.RunJobs();
      Thread.Sleep(50);
    }

    Dispatcher.UIThread.RunJobs();

    using RenderTargetBitmap bitmap = new(
        new PixelSize(Width * 2, Height * 2), new Vector(192, 192));
    bitmap.Render(window);
    using (FileStream stream = File.Create(path))
    {
      bitmap.Save(stream, new PngBitmapEncoderOptions());
    }

    window.Close();
    Console.WriteLine("wrote " + path);
  }
}
