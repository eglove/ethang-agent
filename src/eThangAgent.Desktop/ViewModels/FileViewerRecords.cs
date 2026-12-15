using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>What the Files view's right-hand panel is showing.</summary>
internal enum FileViewerKind
{
  /// <summary>Nothing is selected yet.</summary>
  None,

  /// <summary>Source text in the read-only editor.</summary>
  Text,

  /// <summary>Markdown rendered as formatted text.</summary>
  Markdown,

  /// <summary>An image, shown inline.</summary>
  Image,

  /// <summary>A PDF page rendered to an image.</summary>
  Pdf,

  /// <summary>A Word document's blocks.</summary>
  Docx,

  /// <summary>A PowerPoint deck's slides and the selected slide's contents.</summary>
  Pptx,

  /// <summary>The file has no viewer, or its viewer is unavailable: the panel says so.</summary>
  Unavailable,
}

/// <summary>Which viewer a file's extension selects. A closed set: every file is shown by one
///     of these, and what a viewer then finds in the file decides whether it can show it.</summary>
internal enum FileViewerChoice
{
  Text,
  Markdown,
  Image,
  Pdf,
  Docx,
  Pptx,
}

/// <summary>The style names the Word viewer draws a block in. A heading carries its level as a
///     suffix (Heading1..Heading6); a table row is one block with its cells joined.</summary>
internal static class DocxBlockStyles
{
  public const string Title = "Title";
  public const string Subtitle = "Subtitle";
  public const string HeadingPrefix = "Heading";
  public const string List = "List";
  public const string TableRow = "TableRow";
  public const string Paragraph = "Paragraph";
}

/// <summary>One rendered PDF page: its 1-based number and the PNG the viewer shows.</summary>
internal sealed record PdfPageViewModel(int Number, byte[] PngBytes);

/// <summary>One block of a Word document as the viewer renders it: the style it is drawn in
///     and its text.</summary>
internal sealed record DocxBlockViewModel(string Style, string Text)
{
  /// <summary>The size the block is drawn at, in device-independent pixels.</summary>
  public double FontSize => Style switch
  {
    DocxBlockStyles.Title => 20,
    DocxBlockStyles.Subtitle => 14,
    "Heading1" => 17,
    "Heading2" => 15.5,
    "Heading3" => 14,
    "Heading4" => 13.5,
    "Heading5" => 13,
    "Heading6" => 12.5,
    DocxBlockStyles.TableRow => 11.5,
    _ => 12.5,
  };

  /// <summary>True when the block is drawn in bold: a title, a subtitle, or any heading.</summary>
  public bool IsBold => Style is DocxBlockStyles.Title or DocxBlockStyles.Subtitle
      || Style.StartsWith(DocxBlockStyles.HeadingPrefix, StringComparison.Ordinal);

  /// <summary>True when the block is drawn in the monospace face: a table row, so its cells
  ///     line up.</summary>
  public bool IsMonospace => Style == DocxBlockStyles.TableRow;
}

/// <summary>One slide in the deck's list: its number, its title line, and its first body line.
///     The selected slide is the one whose contents the viewer shows.</summary>
internal sealed partial class PptxSlideRowViewModel : ObservableObject
{
  /// <summary>Programmer-error guard: slide numbers are 1-based and no text is null.</summary>
  /// <param name="number">The 1-based slide number.</param>
  /// <param name="title">The slide's title, or the empty string.</param>
  /// <param name="firstLine">The first line of the slide's body, or the empty string.</param>
  /// <param name="hidden">Whether the slide is hidden.</param>
  public PptxSlideRowViewModel(int number, string title, string firstLine, bool hidden)
  {
    ArgumentOutOfRangeException.ThrowIfLessThan(number, 1);
    ArgumentNullException.ThrowIfNull(title);
    ArgumentNullException.ThrowIfNull(firstLine);
    Number = number;
    Title = title;
    FirstLine = firstLine;
    IsHidden = hidden;
  }

  /// <summary>The 1-based slide number.</summary>
  public int Number { get; }

  /// <summary>The slide's title, or the empty string.</summary>
  public string Title { get; }

  /// <summary>The first line of the slide's body, or the empty string.</summary>
  public string FirstLine { get; }

  /// <summary>Whether the slide is hidden.</summary>
  public bool IsHidden { get; }

  /// <summary>The row's label: the slide number and its title, or its first line when it has
  ///     no title.</summary>
  public string Label
  {
    get
    {
      string text = Title.Length > 0 ? Title : FirstLine;
      string number = Number.ToString(CultureInfo.InvariantCulture);
      return text.Length > 0 ? $"{number} \u00B7 {text}" : number;
    }
  }

  /// <summary>True while this slide is the one the viewer shows.</summary>
  [ObservableProperty]
  public partial bool IsSelected { get; set; }
}

/// <summary>One shape of the selected slide, as the viewer lists it: what kind of shape it is
///     and what it holds.</summary>
internal sealed record PptxShapeRowViewModel(string Kind, string Text);

/// <summary>A request to reveal one line of the text viewer. The token makes every request a
///     distinct value, so asking twice for the same line still reaches the view.</summary>
internal sealed record TextReveal(int Line, int Token);

/// <summary>One row of the search results: the file it is in, and for a content match the
///     1-based line number and the line's excerpt. A name match carries line 0.</summary>
internal sealed record FileSearchRowViewModel(string FullPath, string DisplayPath, int Line, string Text)
{
  /// <summary>True when the row points at a line inside the file rather than the file itself.</summary>
  public bool IsContentMatch => Line > 0;

  /// <summary>The line number the row shows, or the empty string for a name match.</summary>
  public string LineLabel => Line > 0
      ? Line.ToString(CultureInfo.InvariantCulture)
      : string.Empty;
}
