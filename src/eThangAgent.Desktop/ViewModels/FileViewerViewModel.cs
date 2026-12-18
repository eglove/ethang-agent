using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>The Files view's right-hand panel: the selected file shown by whichever viewer its
///     type calls for, and the sentence that stands in when there is none.
///     <para>READ-ONLY. Nothing here writes a file. Each selection cancels the load the
///     previous one started, so a slow document cannot land on top of the one the reader
///     clicked next.</para></summary>
internal sealed partial class FileViewerViewModel : ObservableObject, IDisposable
{
  /// <summary>The largest text file the editor shows.</summary>
  internal const long MaxTextBytes = 2 * 1024 * 1024;

  /// <summary>The most lines the editor shows of one text file.</summary>
  internal const int MaxTextLines = 5000;

  /// <summary>The largest image the viewer decodes.</summary>
  internal const long MaxImageBytes = 25 * 1024 * 1024;

  /// <summary>How many blocks of a Word document one read carries.</summary>
  internal const int DocxBlocksPerPage = 200;

  /// <summary>The DPI a PDF page is rendered at for the screen.</summary>
  internal const int PdfRenderDpi = 120;

  private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp"];

  private static readonly string[] MarkdownExtensions = [".md", ".markdown"];

  private readonly string _root;
  private readonly IFileSystemAccess? _files;
  private readonly IDocxAccess? _docx;
  private readonly IPdfAccess? _pdf;
  private readonly IPptxAccess? _pptx;
  private readonly Action<Action> _marshal;
  private CancellationTokenSource? _inFlight;
  private (DateTime LastWriteUtc, long Length)? _loadedStamp;
  private int _pdfPageCount;
  private int _pptxSlideCount;
  private int _revealToken;
  private bool _disposed;

  /// <summary>Builds the panel over a workspace root and the seams it reads through. Every seam
  ///     is optional: a missing one renders its unavailable state rather than a blank pane.
  ///     </summary>
  /// <param name="workspaceRoot">The workspace the panel is bound to.</param>
  /// <param name="files">The file-reading seam.</param>
  /// <param name="docx">The Word document seam.</param>
  /// <param name="pdf">The PDF seam.</param>
  /// <param name="pptx">The PowerPoint seam.</param>
  /// <param name="marshal">Runs a load on the UI thread; inline when omitted.</param>
  public FileViewerViewModel(
      string workspaceRoot,
      IFileSystemAccess? files,
      IDocxAccess? docx = null,
      IPdfAccess? pdf = null,
      IPptxAccess? pptx = null,
      Action<Action>? marshal = null)
  {
    ArgumentNullException.ThrowIfNull(workspaceRoot);
    _root = workspaceRoot;
    _files = files;
    _docx = docx;
    _pdf = pdf;
    _pptx = pptx;
    _marshal = marshal ?? (render => render());
  }

  /// <summary>The absolute path of the file on screen, or null when nothing is.</summary>
  [ObservableProperty]
  public partial string? CurrentPath { get; private set; }

  /// <summary>Which viewer the panel is showing.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(IsText))]
  [NotifyPropertyChangedFor(nameof(IsMarkdown))]
  [NotifyPropertyChangedFor(nameof(IsImage))]
  [NotifyPropertyChangedFor(nameof(IsPdf))]
  [NotifyPropertyChangedFor(nameof(IsDocx))]
  [NotifyPropertyChangedFor(nameof(IsPptx))]
  [NotifyPropertyChangedFor(nameof(IsUnavailable))]
  [NotifyPropertyChangedFor(nameof(IsEmpty))]
  [NotifyPropertyChangedFor(nameof(CanGoPreviousPage))]
  [NotifyPropertyChangedFor(nameof(CanGoNextPage))]
  public partial FileViewerKind Kind { get; private set; }

  /// <summary>True while the text editor is the panel's viewer.</summary>
  public bool IsText => Kind == FileViewerKind.Text;

  /// <summary>True while the rendered-markdown viewer is the panel's viewer.</summary>
  public bool IsMarkdown => Kind == FileViewerKind.Markdown;

  /// <summary>True while the image viewer is the panel's viewer.</summary>
  public bool IsImage => Kind == FileViewerKind.Image;

  /// <summary>True while the PDF viewer is the panel's viewer.</summary>
  public bool IsPdf => Kind == FileViewerKind.Pdf;

  /// <summary>True while the Word viewer is the panel's viewer.</summary>
  public bool IsDocx => Kind == FileViewerKind.Docx;

  /// <summary>True while the PowerPoint viewer is the panel's viewer.</summary>
  public bool IsPptx => Kind == FileViewerKind.Pptx;

  /// <summary>True while the panel is showing a sentence instead of a file's contents.</summary>
  public bool IsUnavailable => Kind == FileViewerKind.Unavailable;

  /// <summary>True before anything has been selected, and not while a selected file is still
  ///     being read: the panel says it is loading rather than asking for a selection it already
  ///     has.</summary>
  public bool IsEmpty => Kind == FileViewerKind.None && !IsLoading;

  /// <summary>True while a selected file is being read.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(IsEmpty))]
  public partial bool IsLoading { get; private set; }

  /// <summary>The selected file's workspace-relative path, over the panel.</summary>
  [ObservableProperty]
  public partial string Heading { get; private set; } = string.Empty;

  /// <summary>The file's size, and for a paged document its page or slide count.</summary>
  [ObservableProperty]
  public partial string Detail { get; private set; } = string.Empty;

  /// <summary>Non-null when the file is shown only in part, or not at all: why.</summary>
  [ObservableProperty]
  public partial string? Notice { get; private set; }

  /// <summary>Non-null when the read failed.</summary>
  [ObservableProperty]
  public partial string? Error { get; private set; }

  /// <summary>The text the editor shows.</summary>
  [ObservableProperty]
  public partial string Text { get; private set; } = string.Empty;

  /// <summary>The file extension the syntax grammar is chosen by, without the dot.</summary>
  [ObservableProperty]
  public partial string? LanguageExtension { get; private set; }

  /// <summary>The markdown the rendered viewer shows.</summary>
  [ObservableProperty]
  public partial string Markdown { get; private set; } = string.Empty;

  /// <summary>The image's bytes, or null when none is shown.</summary>
  [ObservableProperty]
  public partial byte[]? ImageBytes { get; private set; }

  /// <summary>The rendered PDF page, or an empty list when none is shown.</summary>
  [ObservableProperty]
  public partial IReadOnlyList<PdfPageViewModel> PdfPages { get; private set; } = [];

  /// <summary>The 1-based number of the PDF page on screen.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(CanGoPreviousPage))]
  [NotifyPropertyChangedFor(nameof(CanGoNextPage))]
  public partial int PdfPageNumber { get; private set; }

  /// <summary>True when the open PDF has a page before the one on screen.</summary>
  public bool CanGoPreviousPage => IsPdf && PdfPageNumber > 1;

  /// <summary>True when the open PDF has a page after the one on screen.</summary>
  public bool CanGoNextPage => IsPdf && PdfPageNumber >= 1 && PdfPageNumber < _pdfPageCount;

  /// <summary>The page line: 'Page 3 of 12'.</summary>
  [ObservableProperty]
  public partial string PdfPageLabel { get; private set; } = string.Empty;

  /// <summary>The Word document's blocks, in document order.</summary>
  [ObservableProperty]
  public partial IReadOnlyList<DocxBlockViewModel> DocxBlocks { get; private set; } = [];

  /// <summary>The deck's slides, in presentation order.</summary>
  [ObservableProperty]
  public partial IReadOnlyList<PptxSlideRowViewModel> PptxSlides { get; private set; } = [];

  /// <summary>The selected slide's shapes, in document order.</summary>
  [ObservableProperty]
  public partial IReadOnlyList<PptxShapeRowViewModel> PptxShapes { get; private set; } = [];

  /// <summary>The selected slide's speaker notes, or the empty string when it has none.</summary>
  [ObservableProperty]
  public partial string PptxNotes { get; private set; } = string.Empty;

  /// <summary>The slide line: 'Slide 2 of 8'.</summary>
  [ObservableProperty]
  public partial string PptxSlideLabel { get; private set; } = string.Empty;

  /// <summary>A request to scroll the text editor to one line, or null when there is none.
  ///     Every request is a new value, so asking twice for the same line still reaches the
  ///     view.</summary>
  [ObservableProperty]
  public partial TextReveal? Reveal { get; private set; }

  /// <summary>Shows one file, by the viewer its type calls for. A line number scrolls the
  ///     text editor to that line once the text is in.
  ///     <para>THE LOAD RUNS ON THE UI THREAD: the properties it writes are bound to controls, so
  ///     a load started from a background thread would fail on the first one it set.</para>
  ///     </summary>
  /// <param name="fullPath">The absolute path of the file to show.</param>
  /// <param name="line">The 1-based line to reveal, or null to show the top.</param>
  public Task ShowAsync(string fullPath, int? line = null)
  {
    ArgumentException.ThrowIfNullOrEmpty(fullPath);
    return _disposed ? Task.CompletedTask : Marshal(() => ShowCoreAsync(fullPath, line));
  }

  /// <summary>Re-reads the open file when it changed on disk since it was read, and does
  ///     nothing when it did not.
  ///     <para>THE STAMP IS THE FILE'S SIZE AND LAST WRITE, so a change anywhere else in the
  ///     workspace - which the Files view's watch sees - leaves the open file alone rather than
  ///     re-showing it and dropping the reader back to the top.</para>
  ///     <para>A RELOAD KEEPS WHAT IS ON SCREEN while it reads: the panel is not returned to its
  ///     empty state, so a file that is being edited does not blank and reload under the reader.
  ///     </para></summary>
  public Task ReloadIfChangedAsync() =>
      _disposed || CurrentPath is not { } path || !File.Exists(path) || StampOf(path) == _loadedStamp
          ? Task.CompletedTask
          : Marshal(() => ReloadCoreAsync(path));

  /// <summary>Re-reads the open file in place, keeping the panel's heading and its contents
  ///     until the new read lands.</summary>
  /// <param name="fullPath">The absolute path of the file on screen.</param>
  private async Task ReloadCoreAsync(string fullPath)
  {
    CancellationToken token = BeginLoad();
    long size = SizeOf(fullPath);
    Detail = DescribeSize(size);
    try
    {
      await LoadAsync(fullPath, size, Path.GetExtension(fullPath), token).ConfigureAwait(true);
      if (!token.IsCancellationRequested)
      {
        _loadedStamp = StampOf(fullPath);
      }
    }
    catch (OperationCanceledException)
    {
      // A newer selection replaced this one; its own load owns the panel now.
    }
#pragma warning disable CA1031 // Named decision: a viewer that cannot read a file says so; a fault escaping here would leave the panel blank with nothing to act on.
    catch (Exception ex)
    {
      if (!token.IsCancellationRequested)
      {
        Fail(ex.Message);
      }
    }
#pragma warning restore CA1031
  }

  /// <summary>A file's size and last write, or null when it cannot be read.</summary>
  /// <param name="path">The absolute path of the file.</param>
  private static (DateTime LastWriteUtc, long Length)? StampOf(string path)
  {
    try
    {
      FileInfo info = new(path);
      return info.Exists ? (info.LastWriteTimeUtc, info.Length) : null;
    }
    catch (IOException)
    {
      return null;
    }
    catch (UnauthorizedAccessException)
    {
      return null;
    }
  }

  /// <summary>Runs a load on the UI thread and completes when it has finished.</summary>
  /// <param name="load">The load to run.</param>
  private Task Marshal(Func<Task> load)
  {
    TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    _marshal(() => _ = RunAsync(load, completion));
    return completion.Task;
  }

  /// <summary>Awaits a marshalled load and completes the caller's task whatever happens: a load
  ///     reports its own failures, and nothing may escape a callback the dispatcher posted.
  ///     </summary>
  /// <param name="load">The load to run.</param>
  /// <param name="completion">The task the caller awaits.</param>
  private static async Task RunAsync(Func<Task> load, TaskCompletionSource completion)
  {
    try
    {
      await load().ConfigureAwait(true);
    }
#pragma warning disable CA1031 // Named decision: the load reports its own failures; this only guarantees the caller's task completes.
    catch (Exception)
    {
      // A load that threw has already rendered its own error.
    }
#pragma warning restore CA1031
    finally
    {
      _ = completion.TrySetResult();
    }
  }

  /// <summary>Runs one file's load on the UI thread.</summary>
  /// <param name="fullPath">The absolute path of the file to show.</param>
  /// <param name="line">The 1-based line to reveal, or null to show the top.</param>
  private async Task ShowCoreAsync(string fullPath, int? line)
  {
    CancellationToken token = BeginLoad();
    CurrentPath = fullPath;
    Reset();
    Heading = Relative(fullPath);
    long size = SizeOf(fullPath);
    Detail = DescribeSize(size);
    string extension = Path.GetExtension(fullPath);
    IsLoading = true;

    try
    {
      await LoadAsync(fullPath, size, extension, token);
      if (!token.IsCancellationRequested)
      {
        _loadedStamp = StampOf(fullPath);
      }

      RevealIfAsked(line, token);
    }
    catch (OperationCanceledException)
    {
      // A newer selection replaced this one; its own load owns the panel now.
    }
#pragma warning disable CA1031 // Named decision: a viewer that cannot read a file says so; a fault escaping here would leave the panel blank with nothing to act on.
    catch (Exception ex)
    {
      if (!token.IsCancellationRequested)
      {
        Fail(ex.Message);
      }
    }
#pragma warning restore CA1031
    finally
    {
      if (!token.IsCancellationRequested)
      {
        IsLoading = false;
      }
    }
  }

  /// <summary>Runs the viewer the file's type calls for.</summary>
  /// <param name="fullPath">The absolute path of the file to show.</param>
  /// <param name="size">The file's size in bytes.</param>
  /// <param name="extension">The file's extension, with its dot.</param>
  /// <param name="ct">Cancels the load.</param>
  private Task LoadAsync(string fullPath, long size, string extension, CancellationToken ct) =>
      ChoiceOf(extension) switch
      {
        FileViewerChoice.Image => ShowImageAsync(fullPath, size, ct),
        FileViewerChoice.Pdf => ShowPdfAsync(fullPath, ct),
        FileViewerChoice.Docx => ShowDocxAsync(fullPath, ct),
        FileViewerChoice.Pptx => ShowPptxAsync(fullPath, ct),
        FileViewerChoice.Markdown => ShowTextAsync(fullPath, size, markdown: true, ct),
        FileViewerChoice.Text => ShowTextAsync(fullPath, size, markdown: false, ct),
        _ => ShowTextAsync(fullPath, size, markdown: false, ct),
      };

  /// <summary>The viewer a file's extension calls for. Everything that is not an image or a
  ///     document is read as text, and the read itself decides whether the file is text at all.
  ///     </summary>
  /// <param name="extension">The file's extension, with its dot.</param>
  internal static FileViewerChoice ChoiceOf(string extension) => extension switch
  {
    _ when Matches(extension, ImageExtensions) => FileViewerChoice.Image,
    _ when extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) => FileViewerChoice.Pdf,
    _ when extension.Equals(".docx", StringComparison.OrdinalIgnoreCase) => FileViewerChoice.Docx,
    _ when extension.Equals(".pptx", StringComparison.OrdinalIgnoreCase) => FileViewerChoice.Pptx,
    _ when Matches(extension, MarkdownExtensions) => FileViewerChoice.Markdown,
    _ => FileViewerChoice.Text,
  };

  /// <summary>Scrolls the text editor to the line a search result named, once the text is in.
  ///     A file that is not text on screen has no line to reveal.</summary>
  /// <param name="line">The 1-based line the caller asked for, or null.</param>
  /// <param name="token">The load's token.</param>
  private void RevealIfAsked(int? line, CancellationToken token)
  {
    if (token.IsCancellationRequested || line is not { } target || !IsText)
    {
      return;
    }

    Reveal = new TextReveal(target, ++_revealToken);
  }

  /// <summary>Shows one page of the open PDF.</summary>
  /// <param name="page">The 1-based page number.</param>
  public Task ShowPdfPageAsync(int page) =>
      _disposed || _pdf is null || CurrentPath is not { } path
          || _pdfPageCount < 1 || page < 1 || page > _pdfPageCount
          ? Task.CompletedTask
          : Marshal(() => ShowPdfPageCoreAsync(path, page));

  /// <summary>Renders one page of the open PDF on the UI thread.</summary>
  /// <param name="path">The open PDF's path.</param>
  /// <param name="page">The 1-based page number.</param>
  private async Task ShowPdfPageCoreAsync(string path, int page)
  {
    CancellationToken token = BeginLoad();
    try
    {
      await LoadPdfPageAsync(path, page, token);
    }
    catch (OperationCanceledException)
    {
      // A newer selection replaced this one.
    }
  }

  /// <summary>Shows one slide of the open deck.</summary>
  /// <param name="slide">The 1-based slide number.</param>
  public Task ShowSlideAsync(int slide) =>
      _disposed || _pptx is null || CurrentPath is not { } path
          || _pptxSlideCount < 1 || slide < 1 || slide > _pptxSlideCount
          ? Task.CompletedTask
          : Marshal(() => ShowSlideCoreAsync(path, slide));

  /// <summary>Reads one slide of the open deck on the UI thread.</summary>
  /// <param name="path">The open deck's path.</param>
  /// <param name="slide">The 1-based slide number.</param>
  private async Task ShowSlideCoreAsync(string path, int slide)
  {
    CancellationToken token = BeginLoad();
    try
    {
      await LoadSlideAsync(path, slide, token);
    }
    catch (OperationCanceledException)
    {
      // A newer selection replaced this one.
    }
  }

  /// <summary>Returns the panel to its empty state.</summary>
  public void Clear()
  {
    _ = BeginLoad();
    CurrentPath = null;
    Reset();
    Heading = string.Empty;
    Detail = string.Empty;
  }

  /// <summary>Cancels the load in flight and starts a new one for the caller to pass around.
  ///     The previous source is disposed only after its cancel has been requested, so a
  ///     continuation that is already running sees a cancelled token rather than a disposed
  ///     one.</summary>
  private CancellationToken BeginLoad()
  {
    CancellationTokenSource? previous = _inFlight;
    CancellationTokenSource current = new();
    _inFlight = current;
    if (previous is not null)
    {
      previous.Cancel();
      previous.Dispose();
    }

    return current.Token;
  }

  /// <summary>Clears every viewer's state back to what a fresh selection starts from.</summary>
  private void Reset()
  {
    IsLoading = false;
    _loadedStamp = null;
    Kind = FileViewerKind.None;
    Notice = null;
    Error = null;
    Text = string.Empty;
    LanguageExtension = null;
    Markdown = string.Empty;
    ImageBytes = null;
    PdfPages = [];
    PdfPageNumber = 0;
    PdfPageLabel = string.Empty;
    DocxBlocks = [];
    PptxSlides = [];
    PptxShapes = [];
    PptxNotes = string.Empty;
    PptxSlideLabel = string.Empty;
    Reveal = null;
    _pdfPageCount = 0;
    _pptxSlideCount = 0;
  }

  /// <summary>Shows a text or markdown file in the editor, or says why it cannot be shown.</summary>
  private async Task ShowTextAsync(string path, long size, bool markdown, CancellationToken ct)
  {
    if (_files is null)
    {
      Unavailable("File reading is unavailable in this session.");
      return;
    }

    if (size > MaxTextBytes)
    {
      Unavailable($"This file is {DescribeSize(size)} \u2014 larger than the {DescribeSize(MaxTextBytes)} the viewer shows.");
      return;
    }

    Result<byte[]> read = await _files.ReadBytesAsync(path, ct);
    if (ct.IsCancellationRequested)
    {
      return;
    }

    if (!read.IsSuccess)
    {
      Fail(read.Error.Message);
      return;
    }

    if (TextBytes.Detect(read.Value) is not { } encoding)
    {
      Unavailable("This file is not text \u2014 there is no viewer for its type.");
      return;
    }

    string text = Decode(encoding, read.Value);
    (string shown, bool cut) = TakeLines(text, MaxTextLines);
    if (cut)
    {
      Notice = $"Showing the first {MaxTextLines.ToString("N0", CultureInfo.InvariantCulture)} lines of this file.";
    }

    if (markdown)
    {
      Markdown = shown;
      Kind = FileViewerKind.Markdown;
    }
    else
    {
      Text = shown;
      LanguageExtension = ExtensionOf(path);
      Kind = FileViewerKind.Text;
    }
  }

  /// <summary>Shows an image inline, or says why it cannot be shown.</summary>
  private async Task ShowImageAsync(string path, long size, CancellationToken ct)
  {
    if (_files is null)
    {
      Unavailable("File reading is unavailable in this session.");
      return;
    }

    if (size > MaxImageBytes)
    {
      Unavailable($"This image is {DescribeSize(size)} \u2014 larger than the {DescribeSize(MaxImageBytes)} the viewer shows.");
      return;
    }

    Result<byte[]> read = await _files.ReadBytesAsync(path, ct);
    if (ct.IsCancellationRequested)
    {
      return;
    }

    if (!read.IsSuccess)
    {
      Fail(read.Error.Message);
      return;
    }

    ImageBytes = read.Value;
    Kind = FileViewerKind.Image;
  }

  /// <summary>Reads a PDF's page count and renders its first page.</summary>
  private async Task ShowPdfAsync(string path, CancellationToken ct)
  {
    if (_pdf is null)
    {
      Unavailable("PDF viewing is unavailable in this session.");
      return;
    }

    Result<PdfSnapshot> snapshot = await _pdf.ReadAsync(path, 0, 1, ct);
    if (ct.IsCancellationRequested)
    {
      return;
    }

    if (!snapshot.IsSuccess)
    {
      Fail(snapshot.Error.Message);
      return;
    }

    _pdfPageCount = snapshot.Value.TotalPages;
    if (_pdfPageCount < 1)
    {
      Unavailable("This PDF has no pages.");
      return;
    }

    Detail = $"{Pages(_pdfPageCount)} \u00B7 {Detail}";
    await LoadPdfPageAsync(path, 1, ct);
  }

  /// <summary>Renders one page of the open PDF and shows it.</summary>
  private async Task LoadPdfPageAsync(string path, int page, CancellationToken ct)
  {
    if (_pdf is null)
    {
      return;
    }

    Result<PdfRenderOutcome> outcome = await _pdf.RenderAsync(path, [page], PdfRenderDpi, ct);
    if (ct.IsCancellationRequested)
    {
      return;
    }

    if (!outcome.IsSuccess)
    {
      Fail(outcome.Error.Message);
      return;
    }

    if (outcome.Value.Images.Count == 0)
    {
      Fail($"Page {page.ToString(CultureInfo.InvariantCulture)} rendered nothing.");
      return;
    }

    PdfPageImage image = outcome.Value.Images[0];
    PdfPages = [new PdfPageViewModel(image.PageNumber, image.PngBytes)];
    PdfPageNumber = page;
    PdfPageLabel = $"Page {page.ToString(CultureInfo.InvariantCulture)} of {_pdfPageCount.ToString(CultureInfo.InvariantCulture)}";
    Error = null;
    Kind = FileViewerKind.Pdf;
  }

  /// <summary>Reads a Word document's first page of blocks.</summary>
  private async Task ShowDocxAsync(string path, CancellationToken ct)
  {
    if (_docx is null)
    {
      Unavailable("Word document viewing is unavailable in this session.");
      return;
    }

    Result<DocxSnapshot> snapshot = await _docx.ReadAsync(path, 0, DocxBlocksPerPage, ct);
    if (ct.IsCancellationRequested)
    {
      return;
    }

    if (!snapshot.IsSuccess)
    {
      Fail(snapshot.Error.Message);
      return;
    }

    DocxSnapshot document = snapshot.Value;
    DocxBlocks = [.. document.Blocks.SelectMany(ToDisplayBlocks)];
    if (document.TotalBlocks > document.Blocks.Count)
    {
      Notice = $"Showing the first {document.Blocks.Count.ToString(CultureInfo.InvariantCulture)} of {document.TotalBlocks.ToString(CultureInfo.InvariantCulture)} blocks.";
    }

    Kind = FileViewerKind.Docx;
  }

  /// <summary>Reads a deck's outline and shows its first slide.</summary>
  private async Task ShowPptxAsync(string path, CancellationToken ct)
  {
    if (_pptx is null)
    {
      Unavailable("PowerPoint viewing is unavailable in this session.");
      return;
    }

    Result<PptxOutline> outline = await _pptx.ReadOutlineAsync(path, ct);
    if (ct.IsCancellationRequested)
    {
      return;
    }

    if (!outline.IsSuccess)
    {
      Fail(outline.Error.Message);
      return;
    }

    _pptxSlideCount = outline.Value.SlideCount;
    if (_pptxSlideCount < 1)
    {
      Unavailable("This presentation has no slides.");
      return;
    }

    Detail = $"{Slides(_pptxSlideCount)} \u00B7 {Detail}";
    PptxSlides =
    [
      .. outline.Value.Slides.Select(slide =>
          new PptxSlideRowViewModel(slide.Number, slide.Title, slide.FirstLine, slide.Hidden)),
    ];
    await LoadSlideAsync(path, 1, ct);
  }

  /// <summary>Reads one slide and shows its shapes and notes.</summary>
  private async Task LoadSlideAsync(string path, int slide, CancellationToken ct)
  {
    if (_pptx is null)
    {
      return;
    }

    Result<PptxSlideSnapshot> snapshot = await _pptx.ReadSlideAsync(path, slide, ct);
    if (ct.IsCancellationRequested)
    {
      return;
    }

    if (!snapshot.IsSuccess)
    {
      Fail(snapshot.Error.Message);
      return;
    }

    foreach (PptxSlideRowViewModel row in PptxSlides)
    {
      row.IsSelected = row.Number == slide;
    }

    PptxShapes = [.. snapshot.Value.Shapes.Select(ToShapeRow)];
    PptxNotes = snapshot.Value.Notes;
    PptxSlideLabel = $"Slide {slide.ToString(CultureInfo.InvariantCulture)} of {_pptxSlideCount.ToString(CultureInfo.InvariantCulture)}";
    Error = null;
    Kind = FileViewerKind.Pptx;
  }

  /// <summary>Renders the panel as a sentence instead of contents.</summary>
  private void Unavailable(string message)
  {
    Notice = message;
    Kind = FileViewerKind.Unavailable;
  }

  /// <summary>Renders a read failure.</summary>
  private void Fail(string message)
  {
    Error = message;
    Kind = FileViewerKind.Unavailable;
  }

  /// <summary>One Word block as the viewer draws it: a paragraph is one block, a table is one
  ///     block per row with its cells joined.</summary>
  private static IEnumerable<DocxBlockViewModel> ToDisplayBlocks(DocxBlock block) => block switch
  {
    DocxParagraphBlock paragraph => [new DocxBlockViewModel(StyleOf(paragraph.Style), paragraph.Text)],
    DocxTableBlock table => table.Cells
        .GroupBy(cell => cell.Row)
        .OrderBy(row => row.Key)
        .Select(row => new DocxBlockViewModel(
            DocxBlockStyles.TableRow,
            string.Join("  \u2502  ", row.OrderBy(cell => cell.Col).Select(cell => cell.Text)))),
    _ => [],
  };

  /// <summary>The style a paragraph's Word style name maps to. Word's own names carry spaces
  ///     and vary in case, so the comparison is normalized.</summary>
  internal static string StyleOf(string styleName)
  {
    string normalized = styleName.Replace(" ", string.Empty, StringComparison.Ordinal);
    return normalized switch
    {
      _ when normalized.Equals("title", StringComparison.OrdinalIgnoreCase) => DocxBlockStyles.Title,
      _ when normalized.Equals("subtitle", StringComparison.OrdinalIgnoreCase) => DocxBlockStyles.Subtitle,
      _ when normalized.StartsWith("heading", StringComparison.OrdinalIgnoreCase)
          && int.TryParse(normalized.AsSpan("heading".Length), NumberStyles.None, CultureInfo.InvariantCulture, out int level)
          && level is >= 1 and <= 6 => $"Heading{level.ToString(CultureInfo.InvariantCulture)}",
      _ when normalized.StartsWith("list", StringComparison.OrdinalIgnoreCase) => DocxBlockStyles.List,
      _ => DocxBlockStyles.Paragraph,
    };
  }

  /// <summary>One slide shape as the viewer lists it.</summary>
  private static PptxShapeRowViewModel ToShapeRow(PptxShapeInfo shape) => shape switch
  {
    PptxTextBoxShape text => new PptxShapeRowViewModel(
        text.IsTitle ? "title" : "text",
        text.Text),
    PptxPictureShape picture => new PptxShapeRowViewModel("picture", picture.MediaName),
    PptxTableShape table => new PptxShapeRowViewModel(
        "table",
        string.Join(
            "\n",
            table.Cells
                .GroupBy(cell => cell.Row)
                .OrderBy(row => row.Key)
                .Select(row => string.Join("  \u2502  ", row.OrderBy(cell => cell.Col).Select(cell => cell.Text))))),
    PptxChartShape chart => new PptxShapeRowViewModel(
        "chart",
        $"{chart.ChartType}: {string.Join(", ", chart.SeriesNames)}"),
    PptxGroupShape group => new PptxShapeRowViewModel(
        "group",
        $"{group.Children.Count.ToString(CultureInfo.InvariantCulture)} shapes"),
    _ => new PptxShapeRowViewModel(shape.Kind, shape.Address),
  };

  /// <summary>Decodes a file's bytes, dropping a byte-order mark so it never lands in the
  ///     editor as a stray character.</summary>
  private static string Decode(System.Text.Encoding encoding, byte[] bytes)
  {
    string text = encoding.GetString(bytes);
    return text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
  }

  /// <summary>The first <paramref name="maxLines"/> lines of a text, and whether anything was
  ///     cut off.</summary>
  internal static (string Text, bool Cut) TakeLines(string text, int maxLines)
  {
    int index = -1;
    for (int line = 0; line < maxLines; line++)
    {
      index = text.IndexOf('\n', index + 1, StringComparison.Ordinal);
      if (index < 0)
      {
        return (text, false);
      }
    }

    return (text[..index], true);
  }

  /// <summary>A byte count in the shortest unit that keeps it readable.</summary>
  internal static string DescribeSize(long bytes) => bytes switch
  {
    < 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes} B"),
    < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.#} KB"),
    _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):0.#} MB"),
  };

  /// <summary>True when the extension is one of the listed ones, ignoring case.</summary>
  private static bool Matches(string extension, string[] extensions) =>
      extensions.Any(candidate => candidate.Equals(extension, StringComparison.OrdinalIgnoreCase));

  /// <summary>The file's extension without the dot, or null when it has none.</summary>
  internal static string? ExtensionOf(string path)
  {
    string extension = Path.GetExtension(path);
    return extension.Length > 1 ? extension[1..] : null;
  }

  /// <summary>The file's size in bytes, or zero when it cannot be read.</summary>
  private static long SizeOf(string path)
  {
    try
    {
      FileInfo info = new(path);
      return info.Exists ? info.Length : 0;
    }
    catch (IOException)
    {
      return 0;
    }
    catch (UnauthorizedAccessException)
    {
      return 0;
    }
  }

  /// <summary>The file's path relative to the workspace root, with '/' separators.</summary>
  private string Relative(string fullPath) =>
      Path.GetRelativePath(_root, fullPath).Replace('\\', '/');

  private static string Pages(int count) =>
      count == 1 ? "1 page" : string.Create(CultureInfo.InvariantCulture, $"{count} pages");

  private static string Slides(int count) =>
      count == 1 ? "1 slide" : string.Create(CultureInfo.InvariantCulture, $"{count} slides");

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _inFlight?.Cancel();
    _inFlight?.Dispose();
    _inFlight = null;
  }
}
