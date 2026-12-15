using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Views;

/// <summary>Colours a hunk header the muted blue the diff uses, so the line that separates two
///     hunks does not read as code the grammar failed to recognise.</summary>
internal sealed class DiffHunkColorizer : DocumentColorizingTransformer
{
  private static readonly IBrush HunkBrush = new SolidColorBrush(Color.Parse("#6F8FC9"));

  private IReadOnlyList<GitPatchLine> _lines = [];

  /// <summary>Sets the patch lines the colorizer reads.</summary>
  /// <param name="lines">One entry per document line.</param>
  public void SetLines(IReadOnlyList<GitPatchLine> lines) => _lines = lines;

  protected override void ColorizeLine(DocumentLine line)
  {
    int index = line.LineNumber - 1;
    if (index < 0 || index >= _lines.Count || _lines[index].Kind != GitPatchLineKind.Hunk)
    {
      return;
    }

    ChangeLinePart(line.Offset, line.EndOffset, element => element.TextRunProperties.SetForegroundBrush(HunkBrush));
  }
}
