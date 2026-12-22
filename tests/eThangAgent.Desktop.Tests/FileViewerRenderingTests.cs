using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The Files view's right-hand panel in a real window: the text a file holds reaches the
///     editor, and the editor carries the syntax grammar for the file's extension.</summary>
[Trait("Category", "Process")]
public sealed class FileViewerRenderingTests : IDisposable
{
  private readonly string _root = Path.Combine(TestTempRoot.Root, "ethang-fvr-" + Guid.NewGuid().ToString("N"));

  public FileViewerRenderingTests() => _ = Directory.CreateDirectory(_root);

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

  private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

  /// <summary>Shows one file in a real window and hands back the editor it rendered into.</summary>
  private async Task<(TextEditor Editor, FileViewerViewModel Viewer, Window Window)> ShowAsync(string name, string content)
  {
    string path = Path.Combine(_root, name);
    await File.WriteAllTextAsync(path, content, Ct).ConfigureAwait(true);
    FileViewerViewModel viewer = new(_root, new DiskFiles());
    await viewer.ShowAsync(path).ConfigureAwait(true);

    FileViewerView view = new() { DataContext = viewer };
    Window window = new() { Content = view, Width = 800, Height = 600 };
    window.Show();
    Dispatcher.UIThread.RunJobs();
    TextEditor editor = window.GetVisualDescendants().OfType<TextEditor>().First();
    return (editor, viewer, window);
  }

  [AvaloniaFact]
  public async Task TextFile_RendersInTheEditor()
  {
    (TextEditor editor, FileViewerViewModel viewer, Window window) =
        await ShowAsync("App.cs", "public class App { }\n").ConfigureAwait(true);

    Assert.Equal("public class App { }\n", editor.Text);
    Assert.True(editor.IsEffectivelyVisible, "the editor must render for a text file");
    Assert.Equal(FileViewerKind.Text, viewer.Kind);
    window.Close();
    viewer.Dispose();
  }

  [AvaloniaFact]
  public async Task TextFile_CarriesTheSyntaxHighlightingTransformer()
  {
    (TextEditor editor, FileViewerViewModel viewer, Window window) =
        await ShowAsync("App.cs", "public class App { }\n").ConfigureAwait(true);

    Assert.Contains(editor.TextArea.TextView.LineTransformers,
        transformer => transformer.GetType().Name == "TextMateColoringTransformer");
    window.Close();
    viewer.Dispose();
  }

  /// <summary>THE READER NUMBERS ITS LINES AND INSETS ITS TEXT: the editor sits inside a
  ///     border carrying its own background, so the text does not touch the pane's edges.</summary>
  [AvaloniaFact]
  public async Task TextFile_ShowsLineNumbers_AndInsetsTheText()
  {
    (TextEditor editor, FileViewerViewModel viewer, Window window) =
        await ShowAsync("App.cs", "public class App { }\n").ConfigureAwait(true);

    Assert.True(editor.ShowLineNumbers, "the reader must number the file's lines");
    Border frame = Assert.IsType<Border>(editor.GetVisualParent());
    Assert.True(frame.Padding.Left > 0 && frame.Padding.Top > 0,
        $"the editor must be inset, but its frame padding is {frame.Padding}");
    window.Close();
    viewer.Dispose();
  }

  /// <summary>A LINK IN THE TEXT IS DRAWN IN THE APP'S OWN BRUSH, not the editor control's
  ///     default pure blue, which does not read on the dark editor background.</summary>
  [AvaloniaFact]
  public async Task TextFile_LinksUseTheReadableBrush()
  {
    (TextEditor editor, FileViewerViewModel viewer, Window window) =
        await ShowAsync("schema.json", /*lang=json,strict*/ "{\"$schema\": \"https://example.test/schema.json\"}\n")
            .ConfigureAwait(true);

    Assert.Equal(EditorPresentation.LinkForeground, editor.TextArea.TextView.LinkTextForegroundBrush);
    Assert.NotEqual(Brushes.Blue, editor.TextArea.TextView.LinkTextForegroundBrush);
    window.Close();
    viewer.Dispose();
  }

  /// <summary>THE VIEWER'S PROPERTIES ARE BOUND TO CONTROLS, so a load started from a background
  ///     thread must still land on the UI thread: the panel shows the file rather than the
  ///     calling-thread error.</summary>
  [AvaloniaFact]
  public async Task ShowingAFileFromABackgroundThread_ReachesTheEditor()
  {
    string path = Path.Combine(_root, "Bg.cs");
    await File.WriteAllTextAsync(path, "public class Bg { }\n", Ct).ConfigureAwait(true);
    using FileViewerViewModel viewer = new(
        _root,
        new DiskFiles(),
        marshal: render => Dispatcher.UIThread.Post(render));
    FileViewerView view = new() { DataContext = viewer };
    Window window = new() { Content = view, Width = 800, Height = 600 };
    window.Show();
    Dispatcher.UIThread.RunJobs();

    await Task.Run(async () => await viewer.ShowAsync(path).ConfigureAwait(false), Ct).ConfigureAwait(true);
    Dispatcher.UIThread.RunJobs();

    TextEditor editor = window.GetVisualDescendants().OfType<TextEditor>().First();
    Assert.Null(viewer.Error);
    Assert.Equal(FileViewerKind.Text, viewer.Kind);
    Assert.Equal("public class Bg { }\n", editor.Text);
    window.Close();
  }

  /// <summary>A FILE THAT CHANGED UNDER THE READER IS RELOADED IN PLACE: the editor keeps the
  ///     line the reader was on rather than dropping them back to the top of the file.</summary>
  [AvaloniaFact]
  public async Task ReloadingAChangedFile_KeepsTheReadersPlace()
  {
    string many = string.Join('\n', Enumerable.Range(1, 400).Select(line => $"line {line}"));
    (TextEditor editor, FileViewerViewModel viewer, Window window) =
        await ShowAsync("long.txt", many).ConfigureAwait(true);
    editor.ScrollToLine(300);
    Dispatcher.UIThread.RunJobs();
    double offset = editor.VerticalOffset;
    Assert.True(offset > 0, "the editor must be scrolled before the reload is measured");

    await File.WriteAllTextAsync(Path.Combine(_root, "long.txt"), many + "\nlast line", Ct)
        .ConfigureAwait(true);
    await viewer.ReloadIfChangedAsync().ConfigureAwait(true);
    Dispatcher.UIThread.RunJobs();

    Assert.Contains("last line", editor.Text, StringComparison.Ordinal);
    Assert.Equal(offset, editor.VerticalOffset, precision: 0);
    window.Close();
    viewer.Dispose();
  }

  /// <summary>The grammar set keys on the DOTTED extension: a bare extension finds no grammar,
  ///     which is what left every code file uncoloured.</summary>
  [Fact]
  public void ScopeFor_ResolvesBothExtensionForms()
  {
    Assert.Equal("source.cs", ScriptHighlighting.ScopeFor("cs"));
    Assert.Equal("source.cs", ScriptHighlighting.ScopeFor(".cs"));
    Assert.Equal("source.json", ScriptHighlighting.ScopeFor("json"));
    Assert.Equal("source.sql", ScriptHighlighting.ScopeFor("sql"));
    Assert.Equal(string.Empty, ScriptHighlighting.ScopeFor("nope"));
    Assert.Equal(string.Empty, ScriptHighlighting.ScopeFor(null));
  }
}
