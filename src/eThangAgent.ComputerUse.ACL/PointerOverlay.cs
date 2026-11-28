using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace eThangAgent.ComputerUse.ACL;

/// <summary>The pointer markers drawn onto a delivered screenshot: the cursor and one
///     marker per point the observation's `at` lines name, numbered to match them.
///     <para>Markers are expressed in the SOURCE raster's pixels - the broker's PNG - and
///     are projected onto whatever raster the delivery ladder settles on, so a shrunk or
///     cropped delivery keeps each marker on the pixel its line names.</para></summary>
public sealed class PointerOverlay
{
  /// <summary>The radius of a marker's disc, in delivered-raster pixels.</summary>
  public const double MarkerRadius = 11;

  /// <summary>The label the cursor marker carries: 0, which no `at` line uses because the
  ///     numbering starts at 1.</summary>
  public const int CursorLabel = 0;

  private static readonly Brush Fill = Frozen(Color.FromArgb(235, 214, 40, 40));
  private static readonly Pen Halo = FrozenPen(Colors.White, 3);
  private static readonly Pen Ring = FrozenPen(Color.FromArgb(235, 214, 40, 40), 2);
  private static readonly Brush LabelBrush = Frozen(Colors.White);
  private static readonly Typeface LabelFace = new("Segoe UI");

  /// <summary>An overlay with nothing to draw: the encode path's default.</summary>
  public static PointerOverlay None { get; } = new([]);

  /// <summary>The markers this overlay draws, in the source raster's pixels.</summary>
  public IReadOnlyList<(int X, int Y, int Label)> Markers { get; }

  /// <summary>Builds an overlay over the given markers, in source-raster pixels.</summary>
  /// <param name="markers">The points to mark, each with the label it carries.</param>
  public PointerOverlay(IReadOnlyList<(int X, int Y, int Label)> markers)
  {
    ArgumentNullException.ThrowIfNull(markers);
    Markers = markers;
  }

  /// <summary>Projects one marker from the source raster onto the delivered one, or null
  ///     when it falls outside the source rect the delivery covers. A marker outside the
  ///     rect is DROPPED rather than clamped, because a clamped marker names a pixel the
  ///     event never landed on.</summary>
  /// <param name="marker">The marker in source-raster pixels.</param>
  /// <param name="sourceOrigin">The source rect's origin (non-zero for a crop).</param>
  /// <param name="sourceWidth">The source rect's width.</param>
  /// <param name="sourceHeight">The source rect's height.</param>
  /// <param name="deliveredWidth">The delivered raster's width.</param>
  /// <param name="deliveredHeight">The delivered raster's height.</param>
  internal static (int X, int Y, int Label)? Project((int X, int Y, int Label) marker,
      Int32Rect sourceOrigin, int sourceWidth, int sourceHeight, int deliveredWidth, int deliveredHeight)
  {
    if (sourceWidth <= 0 || sourceHeight <= 0 || deliveredWidth <= 0 || deliveredHeight <= 0)
    {
      return null;
    }

    int x = marker.X - sourceOrigin.X;
    int y = marker.Y - sourceOrigin.Y;
    return x < 0 || y < 0 || x >= sourceWidth || y >= sourceHeight
      ? null
      : ((int)Math.Floor(x * (double)deliveredWidth / sourceWidth),
        (int)Math.Floor(y * (double)deliveredHeight / sourceHeight), marker.Label);
  }

  /// <summary>Draws every marker that lands inside the delivered raster.</summary>
  /// <param name="dc">The render pass's drawing context.</param>
  /// <param name="sourceOrigin">The source rect's origin (non-zero for a crop).</param>
  /// <param name="sourceWidth">The source rect's width.</param>
  /// <param name="sourceHeight">The source rect's height.</param>
  /// <param name="deliveredWidth">The delivered raster's width.</param>
  /// <param name="deliveredHeight">The delivered raster's height.</param>
  internal void Draw(DrawingContext dc, Int32Rect sourceOrigin, int sourceWidth, int sourceHeight,
      int deliveredWidth, int deliveredHeight)
  {
    ArgumentNullException.ThrowIfNull(dc);
    foreach ((int X, int Y, int Label) marker in Markers)
    {
      if (Project(marker, sourceOrigin, sourceWidth, sourceHeight, deliveredWidth, deliveredHeight) is not { } at)
      {
        continue;
      }

      Point centre = new(at.X, at.Y);
      dc.DrawEllipse(Fill, Halo, centre, MarkerRadius, MarkerRadius);
      dc.DrawEllipse(null, Ring, centre, MarkerRadius, MarkerRadius);
      if (at.Label == CursorLabel)
      {
        DrawCrosshair(dc, centre);
      }
      else
      {
        DrawLabel(dc, centre, at.Label);
      }
    }
  }

  /// <summary>The cursor's mark: a crosshair rather than a number, so it cannot be read as
  ///     one of the numbered events.</summary>
  private static void DrawCrosshair(DrawingContext dc, Point centre)
  {
    double arm = MarkerRadius * 0.6;
    dc.DrawLine(Halo, new Point(centre.X - arm, centre.Y), new Point(centre.X + arm, centre.Y));
    dc.DrawLine(Halo, new Point(centre.X, centre.Y - arm), new Point(centre.X, centre.Y + arm));
  }

  /// <summary>The event number, centred on its marker.</summary>
  private static void DrawLabel(DrawingContext dc, Point centre, int label)
  {
    FormattedText text = new(
      label.ToString(CultureInfo.InvariantCulture),
      CultureInfo.InvariantCulture,
      FlowDirection.LeftToRight,
      LabelFace,
      MarkerRadius,
      LabelBrush,
      1.0);
    dc.DrawText(text, new Point(centre.X - (text.Width / 2), centre.Y - (text.Height / 2)));
  }

  private static SolidColorBrush Frozen(Color colour)
  {
    SolidColorBrush brush = new(colour);
    brush.Freeze();
    return brush;
  }

  private static Pen FrozenPen(Color colour, double thickness)
  {
    Pen pen = new(Frozen(colour), thickness);
    pen.Freeze();
    return pen;
  }
}
