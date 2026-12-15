using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Rendering;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Views;

/// <summary>Paints the band behind a changed line: green for an added line, red for a removed
///     one, and the hunk header's blue behind a hunk header.</summary>
internal sealed class DiffLineBackgroundRenderer : IBackgroundRenderer
{
  private static readonly IBrush AddedBrush = new SolidColorBrush(Color.Parse("#265FD18B"));
  private static readonly IBrush RemovedBrush = new SolidColorBrush(Color.Parse("#26FF6B6B"));
  private static readonly IBrush HunkBrush = new SolidColorBrush(Color.Parse("#266F8FC9"));

  private IReadOnlyList<GitPatchLine> _lines = [];

  /// <inheritdoc />
  public KnownLayer Layer => KnownLayer.Background;

  /// <summary>Sets the patch lines the renderer paints.</summary>
  /// <param name="lines">One entry per document line.</param>
  public void SetLines(IReadOnlyList<GitPatchLine> lines) => _lines = lines;

  /// <inheritdoc />
  public void Draw(TextView textView, DrawingContext drawingContext)
  {
    ArgumentNullException.ThrowIfNull(textView);
    ArgumentNullException.ThrowIfNull(drawingContext);
    if (!textView.VisualLinesValid)
    {
      return;
    }

    double scrollY = textView.ScrollOffset.Y;
    double width = textView.Bounds.Width;
    foreach (VisualLine visualLine in textView.VisualLines)
    {
      int index = visualLine.FirstDocumentLine.LineNumber - 1;
      if (index < 0 || index >= _lines.Count)
      {
        continue;
      }

      IBrush? brush = BrushFor(_lines[index].Kind);
      if (brush is null)
      {
        continue;
      }

      drawingContext.FillRectangle(brush, new Rect(0, visualLine.VisualTop - scrollY, width, visualLine.Height));
    }
  }

  private static IBrush? BrushFor(GitPatchLineKind kind) => kind switch
  {
    GitPatchLineKind.Added => AddedBrush,
    GitPatchLineKind.Removed => RemovedBrush,
    GitPatchLineKind.Hunk => HunkBrush,
    GitPatchLineKind.Context => null,
    _ => null,
  };
}
