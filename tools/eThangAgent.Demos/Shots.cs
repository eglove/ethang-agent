using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
///     <para>A VIEW IS DRIVEN THE WAY A READER DRIVES IT. The Workflows tab opens on a
///     selected workflow and run, and the Files tab opens a file in its viewer - an empty
///     selection would photograph the application's empty state rather than its use.</para>
///     <para>EVERY STEP RUNS ON THE UI THREAD. Avalonia's controls are thread-affine, so
///     the wait for a view's asynchronous reads is a pump of the dispatcher rather than a
///     task delay.</para></summary>
internal static class Shots
{
  /// <summary>The prose measure the site renders a figure at.</summary>
  private const int Width = 840;

  /// <summary>The window height a view is rendered at when the caller names none.</summary>
  private const int DefaultHeight = 560;

  /// <summary>Renders one view of the harness on <paramref name="root"/> into
  ///     <paramref name="output"/>.</summary>
  /// <param name="root">The materialized demo workspace.</param>
  /// <param name="output">The PNG to write.</param>
  /// <param name="view">The tab to open: ui, agents, workflows, ledger, git, files, database.</param>
  /// <param name="height">The window height, or 0 for the default.</param>
  /// <param name="open">A workspace-relative file to open in the Files viewer, or null.
  ///     </param>
  internal static void Run(string root, string output, string view, int height, string? open)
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

    WorkspaceView selected = View(view);
    workbench.Select(selected);
    Select(workbench, selected, workspace, seams.Workflows, open);
    Render(workbench, output, height > 0 ? height : DefaultHeight);
    workbench.Dispose();
    seams.DisposeAsync().AsTask().GetAwaiter().GetResult();
  }

  /// <summary>Drives the selected view to the state a reader would open it in.</summary>
  private static void Select(WorkbenchViewModel workbench, WorkspaceView view, string workspace,
      IWorkflowStore store, string? open)
  {
    if (view == WorkspaceView.Workflows)
    {
      SelectNewestRun(workbench, store);
    }

    if (view == WorkspaceView.Files && open is not null)
    {
      Pump(workbench.Files.OpenFileAsync(Path.Combine(workspace, open)));
    }
  }

  /// <summary>Opens the workspace's newest workflow and its newest run, so the graph has the
  ///     journal it draws from.</summary>
  private static void SelectNewestRun(WorkbenchViewModel workbench, IWorkflowStore store)
  {
    Result<WorkflowCatalog> catalog = store.ListAsync(null).GetAwaiter().GetResult();
    if (!catalog.IsSuccess || catalog.Value.Workflows.Count == 0)
    {
      return;
    }

    WorkflowDefinition workflow = catalog.Value.Workflows.OrderByDescending(item => item.Id).First();
    Pump(workbench.Workflows.SelectAsync(workflow.Id, CancellationToken.None));
    Result<IReadOnlyList<WorkflowRun>> runs = store.ListRunsAsync(workflow.Id)
        .GetAwaiter().GetResult();
    if (runs.IsSuccess && runs.Value.Count > 0)
    {
      Pump(workbench.Workflows.SelectRunAsync(
          runs.Value.OrderByDescending(run => run.Id).First().Id, CancellationToken.None));
    }
  }

  /// <summary>Runs a task to completion while pumping the dispatcher its continuations need.
  ///     </summary>
  private static void Pump(Task task)
  {
    DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(15);
    while (!task.IsCompleted && DateTimeOffset.UtcNow < deadline)
    {
      Dispatcher.UIThread.RunJobs();
      Thread.Sleep(20);
    }

    Dispatcher.UIThread.RunJobs();
    task.GetAwaiter().GetResult();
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
  private static void Render(WorkbenchViewModel workbench, string path, int height)
  {
    Window window = new()
    {
      Width = Width,
      Height = height,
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

    int nodes = window.GetVisualDescendants()
        .OfType<Border>()
        .Count(border => border.Name == "WorkflowNodeBox");
    Console.WriteLine("graph nodes drawn: " + nodes);

    using RenderTargetBitmap bitmap = new(
        new PixelSize(Width * 2, height * 2), new Vector(192, 192));
    bitmap.Render(window);
    using (FileStream stream = File.Create(path))
    {
      bitmap.Save(stream, new PngBitmapEncoderOptions());
    }

    window.Close();
    Console.WriteLine("wrote " + path);
  }
}
