using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The Files view's right-hand panel: each viewer is chosen by the file's type, reads
///     through its seam, and says why when it cannot show the file.</summary>
public sealed class FileViewerViewModelTests : IDisposable
{
  private readonly string _root = Path.Combine(TestTempRoot.Root, "ethang-viewer-" + Guid.NewGuid().ToString("N"));

  public FileViewerViewModelTests() => _ = Directory.CreateDirectory(_root);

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

  private static readonly FileVersion Version = new(1, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

  /// <summary>Reads real files from disk, so a test writes the bytes it wants shown.</summary>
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

  private sealed class FakePdf : IPdfAccess
  {
    public int Pages { get; set; } = 3;

    public List<int> Rendered { get; } = [];

    public int LastDpi { get; private set; }

    public Task<Result<PdfSnapshot>> ReadAsync(
        string path, int offset, int maxPages, CancellationToken ct = default)
        => Task.FromResult(Result.Success(new PdfSnapshot(Version, Pages, offset, [], "Title", "Author")));

    public Task<Result<PdfRenderOutcome>> RenderAsync(
        string path, IReadOnlyList<int> pages, int dpi, CancellationToken ct = default)
    {
      Rendered.AddRange(pages);
      LastDpi = dpi;
      IReadOnlyList<PdfPageImage> images = [.. pages.Select(page => new PdfPageImage(page, [1, 2, 3], 10, 10))];
      return Task.FromResult(Result.Success(new PdfRenderOutcome(images, pages)));
    }

    public Task<Result<PdfFormSnapshot>> ReadFormAsync(string path, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<PdfFormSnapshot>(new DomainError("Unsupported", "not used")));

    public Task<Result<PdfSaveOutcome>> CreateAsync(string path, string markdown, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<PdfSaveOutcome>(new DomainError("Unsupported", "not used")));

    public Task<Result<PdfEditOutcome>> ManipulateAsync(
        string path, FileVersion expectedVersion, IReadOnlyList<PdfOperation> operations, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<PdfEditOutcome>(new DomainError("Unsupported", "not used")));
  }

  private sealed class FakeDocx : IDocxAccess
  {
    public Result<DocxSnapshot> Snapshot { get; set; } = Result.Success(new DocxSnapshot(
        Version, 0, 0, [], 1, 0, 0, [], []));

    public Task<Result<DocxSnapshot>> ReadAsync(
        string path, int offset, int maxBlocks, CancellationToken ct = default)
        => Task.FromResult(Snapshot);

    public Task<Result<DocxEditOutcome>> EditAsync(
        string path, FileVersion expectedVersion, IReadOnlyList<DocxOperation> operations, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<DocxEditOutcome>(new DomainError("Unsupported", "not used")));

    public Task<Result<DocxSaveOutcome>> CreateAsync(string path, string markdown, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<DocxSaveOutcome>(new DomainError("Unsupported", "not used")));

    public Task<Result<IReadOnlyList<DocxCommentInfo>>> ListCommentsAsync(string path, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<IReadOnlyList<DocxCommentInfo>>(new DomainError("Unsupported", "not used")));

    public Task<Result<DocxSaveOutcome>> AddCommentAsync(
        string path, FileVersion expectedVersion, string address, string author, string text, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<DocxSaveOutcome>(new DomainError("Unsupported", "not used")));

    public Task<Result<DocxSaveOutcome>> DeleteCommentAsync(
        string path, FileVersion expectedVersion, int commentId, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<DocxSaveOutcome>(new DomainError("Unsupported", "not used")));

    public Task<Result<IReadOnlyList<DocxRevisionInfo>>> ListRevisionsAsync(string path, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<IReadOnlyList<DocxRevisionInfo>>(new DomainError("Unsupported", "not used")));

    public Task<Result<DocxSaveOutcome>> ResolveRevisionsAsync(
        string path, FileVersion expectedVersion, bool accept, DocxRevisionScope scope, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<DocxSaveOutcome>(new DomainError("Unsupported", "not used")));

    public Task<Result<IReadOnlyList<ToolResultImage>>> ExtractImagesAsync(
        string path, IReadOnlyList<string>? names, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<IReadOnlyList<ToolResultImage>>(new DomainError("Unsupported", "not used")));
  }

  private sealed class FakePptx : IPptxAccess
  {
    public List<int> SlidesRead { get; } = [];

    public Task<Result<PptxOutline>> ReadOutlineAsync(string path, CancellationToken ct = default)
        => Task.FromResult(Result.Success(new PptxOutline(
            Version,
            2,
            [
              new PptxSlideSummary(1, "Opening", "first body line", false, "Title Slide"),
              new PptxSlideSummary(2, string.Empty, "second body line", true, "Title and Content"),
            ],
            [],
            ["Title Slide"])));

    public Task<Result<PptxSlideSnapshot>> ReadSlideAsync(string path, int slide, CancellationToken ct = default)
    {
      SlidesRead.Add(slide);
      return Task.FromResult(Result.Success(new PptxSlideSnapshot(
          Version,
          new PptxSlideContent(
              slide,
              "Title Slide",
              false,
              [
                new PptxTextBoxShape(1, "s1.sh1", $"Slide {slide} title", true, true),
                new PptxPictureShape(2, "s1.sh2", "image1.png"),
              ]),
          $"notes for {slide}",
          [],
          [],
          [])));
    }

    public Task<Result<PptxEditOutcome>> EditAsync(
        string path, FileVersion expectedVersion, IReadOnlyList<PptxOperation> operations, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<PptxEditOutcome>(new DomainError("Unsupported", "not used")));

    public Task<Result<PptxSaveOutcome>> CreateAsync(string path, string markdown, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<PptxSaveOutcome>(new DomainError("Unsupported", "not used")));

    public Task<Result<IReadOnlyList<PptxCommentInfo>>> ListCommentsAsync(string path, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<IReadOnlyList<PptxCommentInfo>>(new DomainError("Unsupported", "not used")));

    public Task<Result<PptxSaveOutcome>> AddCommentAsync(
        string path, FileVersion expectedVersion, string address, string author, string text, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<PptxSaveOutcome>(new DomainError("Unsupported", "not used")));

    public Task<Result<PptxSaveOutcome>> DeleteCommentAsync(
        string path, FileVersion expectedVersion, int commentId, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<PptxSaveOutcome>(new DomainError("Unsupported", "not used")));

    public Task<Result<IReadOnlyList<ToolResultImage>>> ExtractImagesAsync(
        string path, IReadOnlyList<string>? names, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<IReadOnlyList<ToolResultImage>>(new DomainError("Unsupported", "not used")));
  }

  /// <summary>A seam whose read never completes until the test completes it, so the panel's
  ///     in-flight state is observable.</summary>
  private sealed class SlowFiles : IFileSystemAccess
  {
    public TaskCompletionSource<Result<byte[]>> Pending { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<Result<FileRead>> ReadLinesAsync(
        string path, int startLine, int endLine, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<FileRead>(new DomainError("Unsupported", "lines are not read here")));

    public Task<Result<byte[]>> ReadBytesAsync(string path, CancellationToken ct = default) => Pending.Task;
  }

  /// <summary>A seam that throws instead of returning a failure: the viewer must say so rather
  ///     than leaving the panel blank.</summary>
  private sealed class ThrowingFiles : IFileSystemAccess
  {
    public Task<Result<FileRead>> ReadLinesAsync(
        string path, int startLine, int endLine, CancellationToken ct = default)
        => throw new InvalidOperationException("boom");

    public Task<Result<byte[]>> ReadBytesAsync(string path, CancellationToken ct = default)
        => throw new InvalidOperationException("boom");
  }

  private FileViewerViewModel Build(
      IFileSystemAccess? files = null,
      IDocxAccess? docx = null,
      IPdfAccess? pdf = null,
      IPptxAccess? pptx = null)
      => new(_root, files, docx, pdf, pptx);

  private string Write(string name, string content)
  {
    string path = Path.Combine(_root, name);
    _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, content);
    return path;
  }

  [Fact]
  public async Task TextFile_ShowsInTheEditor_WithItsGrammar()
  {
    string path = Write("src/App.cs", "var x = 1;\n");
    using FileViewerViewModel vm = Build(new DiskFiles());

    await vm.ShowAsync(path);

    Assert.Equal(FileViewerKind.Text, vm.Kind);
    Assert.True(vm.IsText);
    Assert.Equal("var x = 1;\n", vm.Text);
    Assert.Equal("cs", vm.LanguageExtension);
    Assert.Equal("src/App.cs", vm.Heading);
    Assert.Null(vm.Error);
  }

  [Fact]
  public async Task MarkdownFile_RendersAsMarkdown()
  {
    string path = Write("README.md", "# Title\n");
    using FileViewerViewModel vm = Build(new DiskFiles());

    await vm.ShowAsync(path);

    Assert.Equal(FileViewerKind.Markdown, vm.Kind);
    Assert.Equal("# Title\n", vm.Markdown);
  }

  [Fact]
  public async Task BinaryFile_SaysThereIsNoViewer()
  {
    string path = Path.Combine(_root, "blob.dat");
    await File.WriteAllBytesAsync(path, [0x00, 0x01, 0x02], TestContext.Current.CancellationToken);
    using FileViewerViewModel vm = Build(new DiskFiles());

    await vm.ShowAsync(path);

    Assert.Equal(FileViewerKind.Unavailable, vm.Kind);
    Assert.Contains("not text", vm.Notice, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public async Task ImageFile_ShowsItsBytes()
  {
    string path = Path.Combine(_root, "shot.png");
    await File.WriteAllBytesAsync(path, [0x89, 0x50, 0x4E, 0x47], TestContext.Current.CancellationToken);
    using FileViewerViewModel vm = Build(new DiskFiles());

    await vm.ShowAsync(path);

    Assert.Equal(FileViewerKind.Image, vm.Kind);
    Assert.Equal([0x89, 0x50, 0x4E, 0x47], vm.ImageBytes);
  }

  [Fact]
  public async Task MissingSeam_SaysTheViewerIsUnavailable()
  {
    string path = Write("notes.txt", "hello");
    using FileViewerViewModel vm = Build();

    await vm.ShowAsync(path);

    Assert.Equal(FileViewerKind.Unavailable, vm.Kind);
    Assert.Contains("unavailable", vm.Notice, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public async Task WhileAFileIsLoading_ThePanelSaysSo_InsteadOfAskingForASelection()
  {
    string path = Write("big.txt", "hello");
    SlowFiles files = new();
    using FileViewerViewModel vm = Build(files);

    Task showing = vm.ShowAsync(path);

    Assert.True(vm.IsLoading);
    Assert.False(vm.IsEmpty);
    files.Pending.SetResult(Result.Success("hello"u8.ToArray()));
    await showing.ConfigureAwait(true);

    Assert.False(vm.IsLoading);
    Assert.Equal(FileViewerKind.Text, vm.Kind);
  }

  [Fact]
  public async Task AViewerFault_IsReported_NotLeftBlank()
  {
    string path = Write("notes.txt", "hello");
    using FileViewerViewModel vm = Build(new ThrowingFiles());

    await vm.ShowAsync(path);

    Assert.Equal(FileViewerKind.Unavailable, vm.Kind);
    Assert.Equal("boom", vm.Error);
    Assert.False(vm.IsLoading);
    Assert.False(vm.IsEmpty);
  }

  [Fact]
  public async Task Pdf_ShowsTheFirstPage_AndPagesThroughIt()
  {
    string path = Write("doc.pdf", "%PDF-1.7");
    FakePdf pdf = new();
    using FileViewerViewModel vm = Build(new DiskFiles(), pdf: pdf);

    await vm.ShowAsync(path);

    Assert.Equal(FileViewerKind.Pdf, vm.Kind);
    Assert.Equal("Page 1 of 3", vm.PdfPageLabel);
    Assert.Equal(1, Assert.Single(vm.PdfPages).Number);
    Assert.False(vm.CanGoPreviousPage);
    Assert.True(vm.CanGoNextPage);
    Assert.Equal(FileViewerViewModel.PdfRenderDpi, pdf.LastDpi);

    await vm.ShowPdfPageAsync(3);

    Assert.Equal("Page 3 of 3", vm.PdfPageLabel);
    Assert.True(vm.CanGoPreviousPage);
    Assert.False(vm.CanGoNextPage);
    Assert.Equal([1, 3], pdf.Rendered);
  }

  [Fact]
  public async Task Pdf_PageOutOfRange_IsIgnored()
  {
    string path = Write("doc.pdf", "%PDF-1.7");
    FakePdf pdf = new();
    using FileViewerViewModel vm = Build(new DiskFiles(), pdf: pdf);

    await vm.ShowAsync(path);
    await vm.ShowPdfPageAsync(9);

    Assert.Equal("Page 1 of 3", vm.PdfPageLabel);
    Assert.Equal([1], pdf.Rendered);
  }

  [Fact]
  public async Task Docx_RendersBlocks_WithHeadingStylesAndTableRows()
  {
    string path = Write("report.docx", "not a real docx");
    FakeDocx docx = new()
    {
      Snapshot = Result.Success(new DocxSnapshot(
          Version,
          3,
          0,
          [
            new DocxParagraphBlock(0, "Heading 1", "Introduction"),
            new DocxParagraphBlock(1, string.Empty, "Body text."),
            new DocxTableBlock(2, 1, 2, [new DocxCellText(1, 1, "A"), new DocxCellText(1, 2, "B")]),
          ],
          1,
          0,
          0,
          [],
          [])),
    };
    using FileViewerViewModel vm = Build(new DiskFiles(), docx: docx);

    await vm.ShowAsync(path);

    Assert.Equal(FileViewerKind.Docx, vm.Kind);
    Assert.Equal(3, vm.DocxBlocks.Count);
    Assert.Equal("Heading1", vm.DocxBlocks[0].Style);
    Assert.True(vm.DocxBlocks[0].IsBold);
    Assert.Equal("Paragraph", vm.DocxBlocks[1].Style);
    Assert.Equal(DocxBlockStyles.TableRow, vm.DocxBlocks[2].Style);
    Assert.Equal("A  \u2502  B", vm.DocxBlocks[2].Text);
    Assert.Null(vm.Notice);
  }

  [Fact]
  public async Task Docx_LongDocument_SaysOnlyTheFirstPageIsShown()
  {
    string path = Write("long.docx", "not a real docx");
    FakeDocx docx = new()
    {
      Snapshot = Result.Success(new DocxSnapshot(
          Version,
          900,
          0,
          [new DocxParagraphBlock(0, string.Empty, "one")],
          1,
          0,
          0,
          [],
          [])),
    };
    using FileViewerViewModel vm = Build(new DiskFiles(), docx: docx);

    await vm.ShowAsync(path);

    Assert.Contains("first 1 of 900", vm.Notice, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Pptx_ListsSlides_AndShowsTheSelectedSlidesShapesAndNotes()
  {
    string path = Write("deck.pptx", "not a real pptx");
    FakePptx pptx = new();
    using FileViewerViewModel vm = Build(new DiskFiles(), pptx: pptx);

    await vm.ShowAsync(path);

    Assert.Equal(FileViewerKind.Pptx, vm.Kind);
    Assert.Equal(2, vm.PptxSlides.Count);
    Assert.Equal("1 \u00B7 Opening", vm.PptxSlides[0].Label);
    Assert.Equal("2 \u00B7 second body line", vm.PptxSlides[1].Label);
    Assert.True(vm.PptxSlides[0].IsSelected);
    Assert.Equal("Slide 1 of 2", vm.PptxSlideLabel);
    Assert.Equal("notes for 1", vm.PptxNotes);
    Assert.Equal(2, vm.PptxShapes.Count);
    Assert.Equal("title", vm.PptxShapes[0].Kind);
    Assert.Equal("picture", vm.PptxShapes[1].Kind);

    await vm.ShowSlideAsync(2);

    Assert.Equal("Slide 2 of 2", vm.PptxSlideLabel);
    Assert.False(vm.PptxSlides[0].IsSelected);
    Assert.True(vm.PptxSlides[1].IsSelected);
    Assert.Equal("notes for 2", vm.PptxNotes);
    Assert.Equal([1, 2], pptx.SlidesRead);
  }

  [Fact]
  public async Task Reveal_IsSetWhenALineIsNamed()
  {
    string path = Write("notes.txt", "one\ntwo\nthree\n");
    using FileViewerViewModel vm = Build(new DiskFiles());

    await vm.ShowAsync(path, line: 2);

    Assert.NotNull(vm.Reveal);
    Assert.Equal(2, vm.Reveal.Line);
  }

  [Fact]
  public async Task Reveal_IsNotSetForANonTextFile()
  {
    string path = Write("doc.pdf", "%PDF-1.7");
    using FileViewerViewModel vm = Build(new DiskFiles(), pdf: new FakePdf());

    await vm.ShowAsync(path, line: 4);

    Assert.Null(vm.Reveal);
  }

  [Fact]
  public async Task Clear_ReturnsThePanelToItsEmptyState()
  {
    string path = Write("notes.txt", "hello");
    using FileViewerViewModel vm = Build(new DiskFiles());
    await vm.ShowAsync(path);

    vm.Clear();

    Assert.Equal(FileViewerKind.None, vm.Kind);
    Assert.True(vm.IsEmpty);
    Assert.Null(vm.CurrentPath);
    Assert.Equal(string.Empty, vm.Heading);
  }

  [Fact]
  public void TakeLines_CutsAfterTheCap_AndReportsIt()
  {
    (string text, bool cut) = FileViewerViewModel.TakeLines("a\nb\nc\n", 2);

    Assert.True(cut);
    Assert.Equal("a\nb", text);
  }

  [Fact]
  public void TakeLines_KeepsAShortTextWhole()
  {
    (string text, bool cut) = FileViewerViewModel.TakeLines("a\nb\n", 5);

    Assert.False(cut);
    Assert.Equal("a\nb\n", text);
  }

  [Fact]
  public void DescribeSize_UsesTheShortestReadableUnit()
  {
    Assert.Equal("512 B", FileViewerViewModel.DescribeSize(512));
    Assert.Equal("1.5 KB", FileViewerViewModel.DescribeSize(1536));
    Assert.Equal("2 MB", FileViewerViewModel.DescribeSize(2 * 1024 * 1024));
  }

  [Fact]
  public void StyleOf_MapsWordsOwnStyleNames()
  {
    Assert.Equal(DocxBlockStyles.Title, FileViewerViewModel.StyleOf("Title"));
    Assert.Equal("Heading2", FileViewerViewModel.StyleOf("Heading 2"));
    Assert.Equal("Heading3", FileViewerViewModel.StyleOf("heading3"));
    Assert.Equal(DocxBlockStyles.List, FileViewerViewModel.StyleOf("List Paragraph"));
    Assert.Equal(DocxBlockStyles.Paragraph, FileViewerViewModel.StyleOf(string.Empty));
    Assert.Equal(DocxBlockStyles.Paragraph, FileViewerViewModel.StyleOf("Heading 12"));
  }
}
