using System.Globalization;
using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Views;

/// <summary>The diff gutter: the old line number, the new line number, and the change sign, one
///     row per document line.
///     <para>THE NUMBERS ARE THE FILE'S, not the document's: a document line is a row of the
///     patch, so the editor's own line numbers would count context and removed lines as if
///     they were lines of the file.</para></summary>
internal sealed class DiffGutter : AbstractMargin
{
  private const double ColumnWidth = 34;
  private const double SignWidth = 16;
  private const double FontSize = 11;

  private static readonly Typeface GutterTypeface = new("Consolas");
  private static readonly IBrush NumberBrush = new SolidColorBrush(Color.Parse("#6A7385"));
  private static readonly IBrush AddedBrush = new SolidColorBrush(Color.Parse("#5FD18B"));
  private static readonly IBrush RemovedBrush = new SolidColorBrush(Color.Parse("#FF6B6B"));

  private IReadOnlyList<GitPatchLine> _lines = [];

  /// <summary>Sets the patch lines the gutter numbers.</summary>
  /// <param name="lines">One entry per document line.</param>
  public void SetLines(IReadOnlyList<GitPatchLine> lines)
  {
    _lines = lines;
    InvalidateVisual();
  }

  protected override Size MeasureOverride(Size availableSize)
      => new((ColumnWidth * 2) + SignWidth, 0);

  public override void Render(DrawingContext context)
  {
    TextView? textView = TextView;
    if (textView is null || !textView.VisualLinesValid)
    {
      return;
    }

    double scrollY = textView.ScrollOffset.Y;
    foreach (VisualLine visualLine in textView.VisualLines)
    {
      int index = visualLine.FirstDocumentLine.LineNumber - 1;
      if (index < 0 || index >= _lines.Count)
      {
        continue;
      }

      GitPatchLine line = _lines[index];
      if (line.Kind == GitPatchLineKind.Hunk)
      {
        continue;
      }

      double y = visualLine.VisualTop - scrollY;
      Draw(context, line.OldLine == 0 ? string.Empty : line.OldLine.ToString(CultureInfo.InvariantCulture), 0, y, NumberBrush);
      Draw(context, line.NewLine == 0 ? string.Empty : line.NewLine.ToString(CultureInfo.InvariantCulture), ColumnWidth, y, NumberBrush);
      Draw(context, SignOf(line.Kind), ColumnWidth * 2, y, SignBrush(line.Kind));
    }
  }

  private static string SignOf(GitPatchLineKind kind) => kind switch
  {
    GitPatchLineKind.Added => "+",
    GitPatchLineKind.Removed => "\u2212",
    GitPatchLineKind.Context => string.Empty,
    GitPatchLineKind.Hunk => string.Empty,
    _ => string.Empty,
  };

  private static IBrush SignBrush(GitPatchLineKind kind) => kind switch
  {
    GitPatchLineKind.Added => AddedBrush,
    GitPatchLineKind.Removed => RemovedBrush,
    GitPatchLineKind.Context => NumberBrush,
    GitPatchLineKind.Hunk => NumberBrush,
    _ => NumberBrush,
  };

  private static void Draw(DrawingContext context, string text, double columnLeft, double y, IBrush brush)
  {
    if (text.Length == 0)
    {
      return;
    }

    FormattedText formatted = new(
        text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, GutterTypeface, FontSize, brush);
    context.DrawText(formatted, new Point(columnLeft + ColumnWidth - formatted.Width - 6, y));
  }
}
