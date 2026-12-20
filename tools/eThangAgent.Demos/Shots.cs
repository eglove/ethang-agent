using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.Desktop;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.WorkflowDomain;
using eThangAgent.WorkspaceUi.ACL;
using eThangAgent.WorkspaceUiDomain;

namespace eThangAgent.Demos;

/// <summary>Renders a demo workspace's own UI tab to a PNG at twice the prose width, so the
///     docs site shows the real control the desktop builds rather than a drawing of one.
///     <para>THE CONTROL IS THE WORKSPACE'S OWN SOURCE, compiled by the harness's own
///     compiler and handed the workspace's real seams. Nothing here fakes the panel: the
///     branch, the changed files and the journal rows are read from the materialized
///     workspace and the app database.</para>
///     <para>EVERY STEP RUNS ON THE UI THREAD. Avalonia's controls are thread-affine, and a
///     continuation after an await resumes on the pool, so the wait for the panel's own
///     asynchronous reads is a pump of the dispatcher rather than a task delay.</para></summary>
internal static class Shots
{
  /// <summary>The prose measure the site renders a figure at.</summary>
  private const int Width = 840;

  /// <summary>The window height the panel is rendered in.</summary>
  private const int Height = 340;

  /// <summary>Renders the workspace UI tab of <paramref name="root"/> into
  ///     <paramref name="output"/>.</summary>
  /// <param name="root">The materialized demo workspace.</param>
  /// <param name="output">The directory the PNG is written to.</param>
  internal static void Run(string root, string output)
  {
    string workspace = Path.GetFullPath(root);
    _ = Directory.CreateDirectory(output);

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

    Result<WorkspaceUiAssembly> assembly = WorkspaceUiLoader.Load(
        new WorkspaceUiSource(workspace, Path.Combine(workspace, ".ethang", "ui"),
            "WorkspaceUi"));
    if (!assembly.IsSuccess)
    {
      throw new InvalidOperationException("ui: " + assembly.Error.Message);
    }

    using (assembly.Value)
    {
      Control control = assembly.Value.Create(context.Value);
      Render(control, Path.Combine(output, Path.GetFileName(workspace) + ".png"));
    }

    context.Value.DisposeAsync().AsTask().GetAwaiter().GetResult();
  }

  /// <summary>Shows one control in a window at the prose width and writes it at twice the
  ///     pixel density.</summary>
  private static void Render(Control control, string path)
  {
    Window window = new()
    {
      Width = Width,
      Height = Height,
      Content = control,
    };
    window.Show();

    // The panel reads its seams asynchronously; pumping the dispatcher lets those
    // continuations run and the panel lay itself out.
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
