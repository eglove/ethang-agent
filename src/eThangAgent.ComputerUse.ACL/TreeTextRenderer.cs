using System.Globalization;
using System.Text;
using System.Text.Json;
using eThangAgent.ToolDomain;

namespace eThangAgent.ComputerUse.ACL;

/// <summary>What one render knows about the raster it describes: the delivered size (null
///     when the caller does not know it and the broker's own is used instead), the region the
///     raster was cropped from, and the size the previous observation of the same window
///     delivered.</summary>
/// <param name="Width">The delivered raster's width, or null for the broker's own.</param>
/// <param name="Height">The delivered raster's height, or null for the broker's own.</param>
/// <param name="Region">The region the raster was cropped from, or null when it was not cropped.</param>
/// <param name="PreviousWidth">The previous observation's delivered width, or null when none is known.</param>
/// <param name="PreviousHeight">The previous observation's delivered height, or null when none is known.</param>
/// <param name="ScreenshotDelivered">Whether this observation delivered a raster of its own. A
///     withheld raster is an image the model never received, so nothing may be stated about how
///     its size compares with an earlier one.</param>
/// <param name="FrameId">The id the delivered raster was registered under, or null when no
///     frame was registered for it.</param>
internal readonly record struct Delivery(
    int? Width,
    int? Height,
    VisionRect? Region,
    int? PreviousWidth,
    int? PreviousHeight,
    bool ScreenshotDelivered,
    string? FrameId = null);

/// <summary>Renders the capture_app element table into the model-facing tree text
///     (spec 3.2): page header, per-element rows on the fixed flag order, the
///     delta/no_change summaries, and the priority trim with sparse indices.
///     Pure functions - no broker, no I/O.</summary>
public static class TreeTextRenderer
{
  private const int DefaultTrimCap = 1500;
  private const int IndentCap = 24;
  private const int MaxValueLength = 60;
  private const int MaxNameLength = 200;
  private const char Ellipsis = '\u2026';

  /// <summary>The display list as one line per display. A result that does not carry the
  ///     expected rows is returned VERBATIM rather than replaced with an empty list: an empty
  ///     list reads as 'no displays', which is a different fact from 'the answer was not
  ///     understood'.</summary>
  internal static string MonitorLines(string result)
  {
    JsonElement root;
    try
    {
      using JsonDocument doc = JsonDocument.Parse(result);
      root = doc.RootElement.Clone();
    }
    catch (JsonException)
    {
      return result;
    }

    if (!root.TryGetProperty("monitors", out JsonElement rows) || rows.ValueKind != JsonValueKind.Array)
    {
      return result;
    }

    List<string> lines = [];
    foreach (JsonElement row in rows.EnumerateArray())
    {
      if (CaptureMonitor.From(row) is not { } monitor)
      {
        return result;
      }

      lines.Add(MonitorLine(monitor));
    }

    return lines.Count == 0 ? "no displays: this session reports none." : string.Join("\n", lines);
  }

  /// <summary>One display as one readable line: its index, device name, size, position, DPI
  ///     scale, and whether it is primary.</summary>
  internal static string MonitorLine(CaptureMonitor monitor)
  {
    ArgumentNullException.ThrowIfNull(monitor);
    return string.Create(CultureInfo.InvariantCulture,
        $"monitor {monitor.Index} {Quote(monitor.Name)} {monitor.Bounds[2]}x{monitor.Bounds[3]} at ({monitor.Bounds[0]},{monitor.Bounds[1]}) scale={monitor.Scale:0.###}{(monitor.Primary ? " primary" : string.Empty)}");
  }

  /// <summary>Renders one window capture as its document text in reading order: the same header
  ///     the tree render carries, then the text fragments assembled into lines. The element rows
  ///     are not rendered, so the caller has not been shown the tree and index targets stay gated
  ///     until a tree observation arrives; role-and-name and handle targets still resolve against
  ///     the observation on record.</summary>
  internal static string RenderDocumentText(CaptureAppResult capture, Delivery delivery)
  {
    ArgumentNullException.ThrowIfNull(capture);
    BoxSpace boxes = BoxSpaceFor(capture, delivery.Width, delivery.Height);
    StringBuilder sb = new();
    AppendHeader(sb, capture, delivery, boxes);
    return sb.Append(DocumentTextBlock(capture.Elements)).ToString();
  }

  /// <summary>The same render for one display capture: the display header, then the document
  ///     text of every window on it in one reading order.</summary>
  internal static string RenderDocumentText(CaptureMonitorResult capture, Delivery delivery)
  {
    ArgumentNullException.ThrowIfNull(capture);
    BoxSpace boxes = BoxSpaceFor(capture, delivery.Width, delivery.Height);
    StringBuilder sb = new();
    AppendMonitorHeader(sb, capture, delivery, boxes);
    return sb.Append(DocumentTextBlock(capture.Elements)).ToString();
  }

  /// <summary>The document text block: the observation's text rows assembled into lines in
  ///     reading order - rows grouped by the line their boxes share, ordered by x within a line
  ///     and by y across lines. A surface whose tree carries no text rows says so instead of
  ///     rendering an empty block.</summary>
  internal static string DocumentTextBlock(IReadOnlyList<CaptureAppElement> elements)
  {
    List<CaptureAppElement> fragments = [.. elements.Where(IsTextFragment)];
    if (fragments.Count == 0)
    {
      return string.Create(CultureInfo.InvariantCulture,
          $"document text: this observation carries no text rows ({elements.Count} rows present), so there is no text to assemble; observe without document_text to see the element rows.\n");
    }

    List<string> lines = [.. ReadingOrderLines(fragments)];
    StringBuilder sb = new();
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"document text ({lines.Count} line(s) assembled from {fragments.Count} text rows in reading order):\n");
    foreach (string line in lines)
    {
      _ = sb.Append(line).Append('\n');
    }

    return sb.ToString();
  }

  /// <summary>True when the row is a text fragment: its role is the text role and its name is
  ///     not empty. A row whose name is a whole document is not a fragment, so the page is not
  ///     stated twice.</summary>
  private static bool IsTextFragment(CaptureAppElement e) =>
    HasText(e.Title) && string.Equals(e.Role, "Text", StringComparison.OrdinalIgnoreCase);

  /// <summary>Groups the fragments into lines by the vertical band their boxes share, orders
  ///     each line by x, and joins the fragments with single spaces: the reading order the
  ///     accessibility tree's per-word fragmentation hides.</summary>
  private static IEnumerable<string> ReadingOrderLines(IReadOnlyList<CaptureAppElement> fragments)
  {
    List<List<CaptureAppElement>> lines = [];
    foreach (CaptureAppElement fragment in fragments.OrderBy(static e => e.Bounds[1]).ThenBy(static e => e.Bounds[0]))
    {
      List<CaptureAppElement>? line = lines.FirstOrDefault(existing => SameLine(existing[0], fragment));
      if (line is null)
      {
        lines.Add([fragment]);
      }
      else
      {
        line.Add(fragment);
      }
    }

    foreach (List<CaptureAppElement> line in lines)
    {
      string joined = string.Join(' ', line.OrderBy(static e => e.Bounds[0]).Select(static e => Flatten(e.Title).Trim()));
      yield return CollapseSpaces(joined);
    }
  }

  /// <summary>True when two fragments sit on one line: their top edges are within half the
  ///     smaller box's height, which keeps a wrapped fragment (a taller box) on its own first
  ///     line while a label centred in a taller control still joins the line it reads on.</summary>
  private static bool SameLine(CaptureAppElement a, CaptureAppElement b) =>
    Math.Abs(a.Bounds[1] - b.Bounds[1]) <= Math.Min(a.Bounds[3], b.Bounds[3]) / 2;

  /// <summary>Runs of whitespace collapse to one space, so a fragment that was only a space
  ///     does not double the gap between the words around it.</summary>
  private static string CollapseSpaces(string text)
  {
    StringBuilder sb = new(text.Length);
    bool lastWasSpace = false;
    foreach (char c in text)
    {
      bool space = char.IsWhiteSpace(c);
      if (space && lastWasSpace)
      {
        continue;
      }

      _ = sb.Append(space ? ' ' : c);
      lastWasSpace = space;
    }

    return sb.ToString().Trim();
  }
  /// <summary>Renders one capture_app result. Delta results (base_state_id present)
  ///     render changed rows only behind the ax_snapshot line; no_change results
  ///     render the single summary sentence; full results render the tree trimmed
  ///     to maxElements. PRODUCTION ALWAYS CALLS WITH THE DEFAULT: 1500 is the
  ///     brief's cap and production code must never pass another value - the
  ///     parameter is a TEST-ONLY knob so fixtures can exercise the trim on
  ///     small tables.</summary>
  public static string Render(CaptureAppResult capture, int maxElements = DefaultTrimCap,
      int? deliveredWidth = null, int? deliveredHeight = null, VisionRect? region = null) =>
    Render(capture,
        new Delivery(deliveredWidth, deliveredHeight, region, null, null, deliveredWidth is not null),
        maxElements);

  /// <summary>The same render, handed every fact it states about the raster: the delivered size,
  ///     the region it was cropped from, whether a raster was delivered at all, and the size the
  ///     previous observation of the same window delivered.</summary>
  /// <param name="capture">The capture being rendered.</param>
  /// <param name="delivery">What this render knows about the raster.</param>
  /// <param name="maxElements">The trim cap; production always passes the default.</param>
  internal static string Render(CaptureAppResult capture, Delivery delivery, int maxElements = DefaultTrimCap)
  {
    ArgumentNullException.ThrowIfNull(capture);
    BoxSpace boxes = BoxSpaceFor(capture, delivery.Width, delivery.Height);
    return RenderBody(
        new TreeBody(capture.StateId, capture.SnapshotMode, capture.BaseStateId, capture.Elements,
            capture.ElementOffset, capture.ElementTotal, capture.ElementTruncated),
        sb => AppendHeader(sb, capture, delivery, boxes), maxElements, boxes);
  }

  /// <summary>Renders one display capture through the SAME body the window path uses: the
  ///     element table, the paging note, and the rows are identical, and only the header
  ///     differs because only the header names the surface.</summary>
  internal static string Render(CaptureMonitorResult capture, Delivery delivery, int maxElements = DefaultTrimCap)
  {
    ArgumentNullException.ThrowIfNull(capture);
    BoxSpace boxes = BoxSpaceFor(capture, delivery.Width, delivery.Height);
    return RenderBody(
        new TreeBody(capture.StateId, capture.SnapshotMode, capture.BaseStateId, capture.Elements,
            capture.ElementOffset, capture.ElementTotal, capture.ElementTruncated),
        sb => AppendMonitorHeader(sb, capture, delivery, boxes), maxElements, boxes);
  }

  /// <summary>The facts the tree body states, whichever surface was observed: the element
  ///     table and the paging window. The header is written by the surface, so one body
  ///     renders a window's tree and a display's identically.</summary>
  private sealed record TreeBody(
      string StateId, string SnapshotMode, string? BaseStateId,
      IReadOnlyList<CaptureAppElement> Elements, int ElementOffset, int ElementTotal,
      bool ElementTruncated);

  private static string RenderBody(TreeBody body, Action<StringBuilder> appendHeader,
      int maxElements, BoxSpace boxes) =>
    body.SnapshotMode switch
    {
      "delta" => RenderDelta(body, appendHeader, boxes),
      "no_change" => RenderNoChange(body, appendHeader),
      "full" => RenderFull(body, appendHeader, maxElements, boxes),
      _ => throw new InvalidOperationException(
          $"unknown snapshot_mode '{body.SnapshotMode}': the capture parse fails closed on modes outside {{full, delta, no_change}}, so this is a programmer error"),
    };

  private static string RenderFull(TreeBody body, Action<StringBuilder> appendHeader,
      int maxElements, BoxSpace boxes)
  {
    int shown;
    IReadOnlyList<int> order;
    (shown, order) = Trim(body.Elements, maxElements);
    StringBuilder sb = new();
    appendHeader(sb);
    _ = sb.Append(CultureInfo.InvariantCulture, $"elements ({shown}):\n");
    foreach (int index in order)
    {
      AppendRow(sb, body.Elements[index], indent: Depth(body.Elements, index), boxes: boxes);
    }

    if (shown < body.Elements.Count)
    {
      _ = sb.Append(CultureInfo.InvariantCulture,
          $"note: {shown} of {body.Elements.Count} elements shown (selected by priority, ancestors kept) - indices are sparse; {body.Elements.Count - shown} hidden.\n");
    }

    AppendPagingNote(sb, body);
    return sb.ToString().TrimEnd('\n');
  }

  /// <summary>The paging disclosure: what this capture showed, what exists beyond it,
  ///     and the offset that reaches the rest. A model that cannot see the whole tree must
  ///     be told the tree continues and how to ask for it - silence here reads as a
  ///     complete picture and produces confident action on a partial one.</summary>
  private static void AppendPagingNote(StringBuilder sb, TreeBody body)
  {
    int total = body.ElementTotal;
    int offset = body.ElementOffset;
    int shown = body.Elements.Count;
    bool more = offset + shown < total;
    if (!body.ElementTruncated && !more && offset == 0)
    {
      return;
    }

    string totalText = body.ElementTruncated
      ? string.Create(CultureInfo.InvariantCulture, $"at least {total}")
      : total.ToString(CultureInfo.InvariantCulture);
    string range = shown == 0
      ? string.Create(CultureInfo.InvariantCulture, $"no elements at offset {offset}")
      : string.Create(CultureInfo.InvariantCulture, $"elements {offset}-{offset + shown - 1} of {totalText}");
    _ = sb.Append(CultureInfo.InvariantCulture, $"paging: showing {range}.");
    if (more)
    {
      _ = sb.Append(CultureInfo.InvariantCulture,
          $" The tree continues: observe again with offset={offset + shown} to see the next page.");
    }

    if (offset > 0)
    {
      _ = sb.Append(CultureInfo.InvariantCulture,
          $" Earlier pages: observe with offset=0.");
    }

    if (body.ElementTruncated)
    {
      _ = sb.Append(" The tree is deeper than the walk's depth cap, so the total is a floor and elements below that depth are not reachable by paging.");
    }

    _ = sb.Append('\n');
  }

  private static string RenderDelta(TreeBody body, Action<StringBuilder> appendHeader, BoxSpace boxes)
  {
    StringBuilder sb = new();
    appendHeader(sb);
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"ax_snapshot: mode=delta base_state_id={body.BaseStateId} elements={body.Elements.Count}\n");
    _ = sb.Append(CultureInfo.InvariantCulture, $"elements ({body.Elements.Count}):\n");
    foreach (CaptureAppElement element in body.Elements)
    {
      AppendRow(sb, element, indent: Depth(body.Elements, element.Index), boxes: boxes, changed: true);
    }

    _ = sb.Append(CultureInfo.InvariantCulture,
        $"Unchanged rows are omitted: no element was added or removed, so element order and every index are identical to {body.BaseStateId} and remain valid under state_id {body.StateId}.");
    return sb.ToString();
  }

  private static string RenderNoChange(TreeBody body, Action<StringBuilder> appendHeader)
  {
    StringBuilder sb = new();
    appendHeader(sb);
    _ = sb.Append("No material accessibility change since ")
        .Append(body.BaseStateId)
        .Append(": the accessibility element list, its order, and every index are identical. ")
        .Append("A page that visibly changed while its accessibility tree did not (a canvas, a cross-origin frame, a dialog that closed without a tree event) looks exactly like this - ")
        .Append("re-observe with force=true to re-scan and get the full tree, or take the next action if the tree is what you needed.");
    return sb.ToString();
  }

  private static void AppendHeader(StringBuilder sb, CaptureAppResult capture, Delivery delivery, BoxSpace boxes)
  {
    _ = sb.Append("state_id ").Append(capture.StateId).Append('\n');
    // The brief pins the app line to aumid|exe only; when neither is known the
    // placeholder '-' stands in rather than leaking the display Name.
    string app = capture.App.Aumid ?? capture.App.Exe ?? "-";
    _ = sb.Append("app: ").Append(app).Append(" pid=")
        .Append(CultureInfo.InvariantCulture, $"{capture.App.Pid} {Quote(capture.App.Name)}\n");
    CaptureAppWindow w = capture.Window;
    _ = sb.Append("window: ").Append(Quote(w.Title)).Append(" id=")
        .Append(CultureInfo.InvariantCulture, $"{w.WindowId} bounds=[{w.Bounds[0]},{w.Bounds[1]},{w.Bounds[2]},{w.Bounds[3]}]\n");
    if (capture.Foreground is { } foreground)
    {
      _ = sb.Append("foreground: ").Append(ForegroundSentence(foreground, w.WindowId)).Append('\n');
    }

    AppendScreenshotScale(sb, capture.Screenshot, w.Bounds, "window", delivery);
    _ = sb.Append(BoxSpaceSentence(boxes)).Append('\n');
    AppendScrollSummary(sb, capture.Elements);
    if (PointerLines(capture.PointerBlock, boxes) is { Length: > 0 } pointer)
    {
      _ = sb.Append(pointer).Append('\n');
    }

    if (w.SurfaceKind != "window" || w.SurfaceLifecycle != "stable")
    {
      _ = sb.Append("surface: kind=").Append(w.SurfaceKind).Append(" lifecycle=").Append(w.SurfaceLifecycle).Append('\n');
    }
  }

  /// <summary>Whether the observed window is the one that holds the foreground, and when it is
  ///     not, which window does: input aimed at a window that is not in front is refused, so the
  ///     caller learns which window it is competing with before it acts.</summary>
  internal static string ForegroundSentence(CaptureAppFocus foreground, int windowId)
  {
    if (foreground.WindowId == windowId)
    {
      return "this window holds the foreground";
    }

    string id = foreground.WindowId is { } handle ? $" id {handle}" : string.Empty;
    return string.Create(CultureInfo.InvariantCulture,
        $"NOT the foreground window - pid {foreground.Pid}{id} {Quote(foreground.Exe ?? "-")} {Quote(foreground.Title)} holds it; input aimed at this window is refused unless it can be brought forward");
  }

  /// <summary>The display header: which display this is, and which window holds focus -
  ///     the two facts a monitor target's input depends on, since nothing is brought forward
  ///     for a display and the caller has to know where its keystrokes will land.</summary>
  private static void AppendMonitorHeader(StringBuilder sb, CaptureMonitorResult capture, Delivery delivery, BoxSpace boxes)
  {
    _ = sb.Append("state_id ").Append(capture.StateId).Append('\n');
    CaptureMonitor m = capture.Monitor;
    _ = sb.Append("monitor: ").Append(CultureInfo.InvariantCulture, $"{m.Index} {Quote(m.Name)} bounds=[{m.Bounds[0]},{m.Bounds[1]},{m.Bounds[2]},{m.Bounds[3]}]")
        .Append(CultureInfo.InvariantCulture, $" scale={m.Scale:0.###}")
        .Append(m.Primary ? " primary\n" : "\n");
    _ = sb.Append("focus: ").Append(capture.Focus is { } focus
        ? string.Create(CultureInfo.InvariantCulture, $"pid={focus.Pid} {Quote(focus.Exe ?? "-")} {Quote(focus.Title)}")
        : "none - no window holds focus, so typed input reaches nothing");
    _ = sb.Append('\n');
    AppendScreenshotScale(sb, capture.Screenshot, m.Bounds, "monitor", delivery);
    _ = sb.Append(BoxSpaceSentence(boxes)).Append('\n');
    AppendScrollSummary(sb, capture.Elements);
    if (PointerLines(capture.PointerBlock, boxes) is { Length: > 0 } pointer)
    {
      _ = sb.Append(pointer).Append('\n');
    }
  }

  /// <summary>The coordinate-space contract, stated whenever a screenshot accompanies the
  ///     observation. A coordinate target is addressed in the DELIVERED raster's pixels -
  ///     the same pixels the model reads off the image - so the header must say so rather
  ///     than hand out a screen-space factor the target does not accept. The scale is
  ///     disclosed for orientation only: it is what the raster shrinks the window by, and
  ///     it is NOT applied to a coordinate target. The factor uses the DELIVERED raster's
  ///     width, never the broker's, because the broker's describes an image the model never
  ///     sees and would report 1 while the delivered image is shrunk.
  ///     <para>A cropped raster is named by the region that was ACTUALLY delivered, which is
  ///     the requested region clamped to the broker raster - the same clamp the crop itself
  ///     and the registered frame use, so the three cannot name different rects.</para>
  ///     <para>Two further sentences follow: the zoom sentence, which states that the pixels
  ///     are this zoomed image's own and that a coordinate target resolves them against the
  ///     region they were cropped from; and the size-changed sentence, which states the
  ///     previous observation's delivered size when it differs, so a coordinate remembered
  ///     from an earlier image is not carried into this one.</para></summary>
  private static void AppendScreenshotScale(StringBuilder sb, CaptureAppScreenshot? screenshot,
      int[] bounds, string noun, Delivery delivery)
  {
    if (screenshot is not { } shot || bounds.Length < 4 || bounds[2] <= 0)
    {
      return;
    }

    int width = delivery.Width ?? shot.Width;
    int height = delivery.Height ?? shot.Height;
    if (width <= 0 || height <= 0)
    {
      return;
    }

    double factor = bounds[2] / (double)width;
    VisionRect? delivered = delivery.Region is { } requested
      ? ScreenshotEncoder.DeliveredRegion(requested, shot.Width, shot.Height)
      : null;
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"screenshot: {width}x{height} pixels for a {bounds[2]}x{bounds[3]} {noun} (the {noun} is {factor:0.###}x this raster){CropNote(delivered)}.\n");
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"coordinates: x and y are DELIVERED-RASTER pixels, 0..{width - 1} across and 0..{height - 1} down - exactly what you read off the image. Do NOT multiply by {factor:0.###}; a coordinate target takes the raster pixel as-is.\n");
    if (delivery.FrameId is { Length: > 0 } frame)
    {
      _ = sb.Append(CultureInfo.InvariantCulture,
          $"frame: {frame} {width}x{height} - name this id as a coordinate target's frame to address a pixel of THIS image, whatever was delivered after it; omitting frame takes the newest delivered image.\n");
    }

    AppendSpaceSentences(sb, delivered, width, height, delivery);
  }

  /// <summary>The parenthetical naming the region a cropped raster shows, or the empty string
  ///     when the raster was not cropped.</summary>
  /// <param name="delivered">The region actually delivered, or null when uncropped.</param>
  private static string CropNote(VisionRect? delivered) =>
    delivered is { } r
      ? string.Create(CultureInfo.InvariantCulture,
          $" (zoomed to region {r.X},{r.Y} {r.Width}x{r.Height} of the full raster, resampled up to fill this one)")
      : string.Empty;

  /// <summary>The two sentences that follow the coordinate contract: the zoom space, and the
  ///     size change since the previous observation of the same window. Each is omitted when it
  ///     has nothing to state.
  ///     <para>The size change is stated only when this observation delivered a raster of its
  ///     own: a withheld raster is an image the model never received, so comparing against it
  ///     would report a change to a picture nobody saw.</para></summary>
  /// <param name="sb">The header being built.</param>
  /// <param name="delivered">The region actually delivered, or null when uncropped.</param>
  /// <param name="width">The delivered raster's width.</param>
  /// <param name="height">The delivered raster's height.</param>
  /// <param name="delivery">What this render knows about the raster.</param>
  private static void AppendSpaceSentences(StringBuilder sb, VisionRect? delivered, int width, int height,
      Delivery delivery)
  {
    if (ZoomSpaceSentence(delivered, width, height) is { Length: > 0 } zoom)
    {
      _ = sb.Append(zoom).Append('\n');
    }

    if (!delivery.ScreenshotDelivered)
    {
      return;
    }

    if (SizeChangedSentence(delivery.PreviousWidth ?? 0, delivery.PreviousHeight ?? 0, width, height) is { } changed)
    {
      _ = sb.Append(changed).Append('\n');
    }
  }

  /// <summary>The zoom sentence: what space a cropped observation's pixels are in. The numbers
  ///     on a zoomed image are that image's own pixels, and a coordinate target resolves them
  ///     against the region the image was cropped from, so the pixel is used as-is. Empty when
  ///     the observation was not cropped, because an uncropped raster needs no second space
  ///     named.</summary>
  /// <param name="region">The region actually delivered, or null when the raster was not cropped.</param>
  /// <param name="deliveredWidth">The delivered raster's width.</param>
  /// <param name="deliveredHeight">The delivered raster's height.</param>
  internal static string ZoomSpaceSentence(VisionRect? region, int deliveredWidth, int deliveredHeight) =>
    region is { } r && deliveredWidth > 0 && deliveredHeight > 0
      ? string.Create(CultureInfo.InvariantCulture,
          $"zoom: x and y are pixels of THIS zoomed image, which shows region {r.X},{r.Y} {r.Width}x{r.Height} of the window's raster resampled up to {deliveredWidth}x{deliveredHeight} - a coordinate target resolves a pixel from this image against that region, so the pixel you read off this image is used as-is.")
      : string.Empty;

  /// <summary>The size-changed sentence: the previous observation of the same window delivered
  ///     a different raster size, so a coordinate read off that earlier image names a different
  ///     pixel here. Null when no previous size is known or when the size is unchanged, because
  ///     a first observation and a repeated size have nothing to warn about.</summary>
  /// <param name="previousWidth">The previous observation's delivered width, or 0 when unknown.</param>
  /// <param name="previousHeight">The previous observation's delivered height, or 0 when unknown.</param>
  /// <param name="deliveredWidth">This observation's delivered width.</param>
  /// <param name="deliveredHeight">This observation's delivered height.</param>
  internal static string? SizeChangedSentence(int previousWidth, int previousHeight,
      int deliveredWidth, int deliveredHeight) =>
    previousWidth <= 0 || previousHeight <= 0 || deliveredWidth <= 0 || deliveredHeight <= 0
      || (previousWidth == deliveredWidth && previousHeight == deliveredHeight)
      ? null
      : string.Create(CultureInfo.InvariantCulture,
          $"size changed: the previous observation of this window delivered {previousWidth}x{previousHeight} pixels and this one delivered {deliveredWidth}x{deliveredHeight} - a coordinate read from that earlier image is not valid for this one; read the coordinate off THIS image.");

  /// <summary>The space every row's box is stated in: the window's screen origin and size,
  ///     plus the delivered raster's size when a screenshot accompanied the observation.
  ///     The raster size is 0 when no raster was delivered, which makes the boxes
  ///     window-relative.</summary>
  /// <param name="capture">The capture being rendered.</param>
  /// <param name="deliveredWidth">The delivered raster's width, or null to take the
  ///     broker's own, matching the screenshot line.</param>
  /// <param name="deliveredHeight">The delivered raster's height, or null to take the
  ///     broker's own, matching the screenshot line.</param>
  internal static BoxSpace BoxSpaceFor(CaptureAppResult capture, int? deliveredWidth,
      int? deliveredHeight)
  {
    ArgumentNullException.ThrowIfNull(capture);
    return capture.Screenshot is { } shot
      ? BoxSpaceFor(capture.Window.Bounds, deliveredWidth ?? shot.Width, deliveredHeight ?? shot.Height)
      : BoxSpaceFor(capture.Window.Bounds, null, null);
  }

  /// <summary>The same space over a display's rect: a display's boxes are stated in the same
  ///     delivered-raster pixels a window's are, so a coordinate read off the display's image
  ///     is used as-is.</summary>
  /// <param name="capture">The display capture being rendered.</param>
  /// <param name="deliveredWidth">The delivered raster's width, or null to take the
  ///     broker's own, matching the screenshot line.</param>
  /// <param name="deliveredHeight">The delivered raster's height, or null to take the
  ///     broker's own, matching the screenshot line.</param>
  internal static BoxSpace BoxSpaceFor(CaptureMonitorResult capture, int? deliveredWidth,
      int? deliveredHeight)
  {
    ArgumentNullException.ThrowIfNull(capture);
    return capture.Screenshot is { } shot
      ? BoxSpaceFor(capture.Monitor.Bounds, deliveredWidth ?? shot.Width, deliveredHeight ?? shot.Height)
      : BoxSpaceFor(capture.Monitor.Bounds, null, null);
  }

  /// <summary>The same space, built from a window rect and a raster size rather than a
  ///     capture: the one construction both the rows and the pointer markers use.</summary>
  /// <param name="bounds">The window's screen bounds as {x,y,w,h}.</param>
  /// <param name="rasterWidth">The raster's width, or null when no raster is in play.</param>
  /// <param name="rasterHeight">The raster's height, or null when no raster is in play.</param>
  internal static BoxSpace BoxSpaceFor(int[] bounds, int? rasterWidth, int? rasterHeight)
  {
    ArgumentNullException.ThrowIfNull(bounds);
    if (bounds.Length < 4)
    {
      return new BoxSpace(0, 0, 0, 0, 0, 0);
    }

    int width = rasterWidth ?? 0;
    int height = rasterHeight ?? 0;
    return width > 0 && height > 0 && bounds[2] > 0 && bounds[3] > 0
      ? new BoxSpace(bounds[0], bounds[1], bounds[2], bounds[3], width, height)
      : new BoxSpace(bounds[0], bounds[1], bounds[2], bounds[3], 0, 0);
  }

  /// <summary>One sentence naming the space this observation's boxes are in.</summary>
  /// <param name="boxes">The space the rows are rendered in.</param>
  internal static string BoxSpaceSentence(BoxSpace boxes) => boxes.RasterWidth > 0
    ? "boxes: every row ends with box=[x,y,w,h] in DELIVERED-RASTER pixels - the same space a coordinate target accepts, so an element's box is usable as-is."
    : "boxes: every row ends with box=[x,y,w,h] in WINDOW-RELATIVE pixels - the window's own top-left corner is 0,0, and no screenshot accompanied this observation.";

  /// <summary>The row's box token in the space <paramref name="boxes"/> names. The origin is
  ///     floored and a width or height is floored to at least 1, so a sub-pixel element still
  ///     renders a box that can be addressed. A zero-area element renders box=[0,0,0,0].
  ///     <para>A box is not clamped to the window: an element hanging off an edge renders its
  ///     real negative or past-the-edge coordinate, because a clamped box would name a
  ///     different element's position.</para></summary>
  /// <param name="screenBounds">The element's screen bounds as {x,y,w,h}.</param>
  /// <param name="boxes">The space the rows are rendered in.</param>
  internal static string BoxToken(int[] screenBounds, BoxSpace boxes)
  {
    ArgumentNullException.ThrowIfNull(screenBounds);
    if (screenBounds.Length < 4 || screenBounds[2] <= 0 || screenBounds[3] <= 0)
    {
      return "box=[0,0,0,0]";
    }

    (int x, int y) = BoxPoint(screenBounds[0], screenBounds[1], boxes);
    int w = BoxLength(screenBounds[2], boxes.RasterWidth, boxes.WindowWidth);
    int h = BoxLength(screenBounds[3], boxes.RasterHeight, boxes.WindowHeight);
    return string.Create(CultureInfo.InvariantCulture, $"box=[{x},{y},{w},{h}]");
  }

  /// <summary>Maps a screen point into the space <paramref name="boxes"/> names.</summary>
  /// <param name="screenX">The point's screen x.</param>
  /// <param name="screenY">The point's screen y.</param>
  /// <param name="boxes">The space the rows are rendered in.</param>
  internal static (int X, int Y) BoxPoint(int screenX, int screenY, BoxSpace boxes)
  {
    int x = screenX - boxes.WindowX;
    int y = screenY - boxes.WindowY;
    return boxes.RasterWidth > 0
      ? (Scale(x, boxes.RasterWidth, boxes.WindowWidth), Scale(y, boxes.RasterHeight, boxes.WindowHeight))
      : (x, y);
  }

  /// <summary>The pointer block as the model reads it: one `pointer:` line naming the
  ///     cursor, then one `at` line per recent event, numbered from 1 and newest last, all in
  ///     the same space the rows' boxes are in. An observation with no events since the
  ///     previous one says so in one line rather than omitting the block.
  ///     <para>Returns the empty string when the capture carried no pointer block at all -
  ///     a broker that reports none has nothing to disclose, and inventing a cursor line
  ///     would be a fabricated fact.</para></summary>
  /// <param name="pointer">The parsed pointer block, or null when the capture carried none.</param>
  /// <param name="boxes">The space the rows are rendered in.</param>
  internal static string PointerLines(CaptureAppPointerBlock? pointer, BoxSpace boxes)
  {
    if (pointer is null)
    {
      return string.Empty;
    }

    StringBuilder sb = new();
    _ = sb.Append("pointer: ");
    if (pointer.CursorX is { } cx && pointer.CursorY is { } cy)
    {
      (int x, int y) = BoxPoint(cx, cy, boxes);
      _ = sb.Append(CultureInfo.InvariantCulture, $"cursor=({x},{y})");
    }
    else
    {
      _ = sb.Append("cursor=(unavailable)");
    }

    if (pointer.Events.Count == 0)
    {
      _ = sb.Append(" - no pointer events since the previous observation.");
      return sb.ToString();
    }

    _ = sb.Append('\n');
    for (int i = 0; i < pointer.Events.Count; i++)
    {
      if (i > 0)
      {
        _ = sb.Append('\n');
      }

      _ = sb.Append(CultureInfo.InvariantCulture, $"at {i + 1}: ").Append(PointerEventText(pointer.Events[i], boxes));
    }

    return sb.ToString();
  }

  /// <summary>One event's text: its kind, the point it landed on, and the button or
  ///     direction it carried. A drag states both endpoints on the one line.</summary>
  /// <param name="pointerEvent">The event to render.</param>
  /// <param name="boxes">The space the rows are rendered in.</param>
  private static string PointerEventText(CaptureAppPointerEvent pointerEvent, BoxSpace boxes)
  {
    (int x, int y) = BoxPoint(pointerEvent.X, pointerEvent.Y, boxes);
    return pointerEvent.Kind switch
    {
      "drag" when pointerEvent.ToX is { } tx && pointerEvent.ToY is { } ty =>
        string.Create(CultureInfo.InvariantCulture,
          $"drag {ButtonOf(pointerEvent)} ({x},{y}) -> {PointText(tx, ty, boxes)}"),
      "scroll" when pointerEvent.Direction is { } direction =>
        string.Create(CultureInfo.InvariantCulture, $"scroll {direction} ({x},{y})"),
      _ => string.Create(CultureInfo.InvariantCulture, $"{pointerEvent.Kind} {ButtonOf(pointerEvent)} ({x},{y})"),
    };
  }

  private static string ButtonOf(CaptureAppPointerEvent pointerEvent) =>
    string.IsNullOrEmpty(pointerEvent.Button) ? "left" : pointerEvent.Button;

  private static string PointText(int screenX, int screenY, BoxSpace boxes)
  {
    (int x, int y) = BoxPoint(screenX, screenY, boxes);
    return string.Create(CultureInfo.InvariantCulture, $"({x},{y})");
  }

  /// <summary>The row's scroll token, or null when the element does not scroll. The
  ///     position is how far down the element is scrolled and the view is how much of its
  ///     content is visible, both as whole percentages. A horizontally scrollable extent is
  ///     stated in the same token, because a table scrolled off to the side is as invisible
  ///     to the caller as one scrolled down.
  ///     <para>Null when the vertical axis reports UIA's no-scroll sentinel: an element that
  ///     cannot scroll has no position to disclose, and rendering 0%/100% for it would state
  ///     a fact about a scrollbar that does not exist.</para></summary>
  /// <param name="verticalPercent">How far down the element is scrolled, or the no-scroll sentinel.</param>
  /// <param name="viewPercent">How much of the content is visible, or the no-scroll sentinel.</param>
  /// <param name="horizontallyScrollable">True when the horizontal axis scrolls.</param>
  /// <param name="horizontalPercent">How far across the element is scrolled, or the no-scroll sentinel.</param>
  internal static string? ScrollToken(double? verticalPercent, double? viewPercent,
      bool horizontallyScrollable, double? horizontalPercent)
  {
    if (verticalPercent is not { } position || position < 0)
    {
      return null;
    }

    string token = string.Create(CultureInfo.InvariantCulture,
      $"scroll={Whole(position)}%/{Whole(viewPercent ?? CaptureAppScroll.NoScroll)}%");
    return horizontallyScrollable
      ? string.Create(CultureInfo.InvariantCulture,
        $"{token} horizontal={Whole(horizontalPercent ?? CaptureAppScroll.NoScroll)}%")
      : token;
  }

  /// <summary>The row's scroll token from the parsed scroll state: the empty string when the
  ///     element does not scroll, so a row appends nothing.</summary>
  /// <param name="scroll">The element's scroll state, or null when it does not scroll.</param>
  private static string ScrollTokenOf(CaptureAppScroll? scroll) => scroll is null
    ? string.Empty
    : ScrollToken(scroll.VerticalPercent, scroll.ViewPercent, scroll.HorizontallyScrollable,
        scroll.HorizontalPercent) ?? string.Empty;

  /// <summary>One percentage as a whole number, rounded: UIA reports fractions of a percent
  ///     and a caller needs the position, not the precision.</summary>
  /// <param name="percent">The percentage to render.</param>
  private static string Whole(double percent) =>
    ((int)Math.Round(percent, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);

  /// <summary>The scroll summary: one `scroll:` line per scrollable element, naming its index,
  ///     its title, and where the region sits - at the top, at the end, or partway down with
  ///     more below. The distinction between the three is the whole point: a caller that has
  ///     scrolled to the end must be able to tell that from a caller that has not.
  ///     <para>Nothing is appended when no element scrolls, so an observation of a surface
  ///     with no scrollable region renders exactly as it did before.</para></summary>
  /// <param name="sb">The header being built.</param>
  /// <param name="elements">The capture's element table.</param>
  private static void AppendScrollSummary(StringBuilder sb, IReadOnlyList<CaptureAppElement> elements)
  {
    foreach (CaptureAppElement element in elements)
    {
      if (ScrollSummary(element.Index, element.Title, element.Scroll) is { } line)
      {
        _ = sb.Append(line).Append('\n');
      }
    }
  }

  /// <summary>One scrollable element's summary line, or null when the element does not
  ///     scroll. The line states the position, the share of the content visible, and which
  ///     of the three states the region is in.</summary>
  /// <param name="index">The element's index in the observation.</param>
  /// <param name="title">The element's title, or null when it has none.</param>
  /// <param name="scroll">The element's scroll state, or null when it does not scroll.</param>
  internal static string? ScrollSummary(int index, string? title, CaptureAppScroll? scroll)
  {
    if (scroll is null || ScrollToken(scroll.VerticalPercent, scroll.ViewPercent,
        scroll.HorizontallyScrollable, scroll.HorizontalPercent) is not { } token)
    {
      return null;
    }

    StringBuilder line = new();
    _ = line.Append(CultureInfo.InvariantCulture, $"scroll: [{index}] {NameToken(title)} ");
    _ = line.Append(ScrollPositionText(scroll.VerticalPercent, scroll.ViewPercent));
    _ = line.Append(CultureInfo.InvariantCulture, $" ({token})");
    return line.ToString();
  }

  /// <summary>Where the region sits, in words: at the top, at the end, or partway down with
  ///     more below. The end is decided by the position plus the visible share reaching 100%,
  ///     which is the only arithmetic that makes the two numbers agree.</summary>
  /// <param name="verticalPercent">How far down the region is scrolled.</param>
  /// <param name="viewPercent">How much of the content is visible.</param>
  internal static string ScrollPositionText(double verticalPercent, double viewPercent) =>
    verticalPercent <= 0 ? "at the top" : EndOrPartway(verticalPercent, viewPercent);

  /// <summary>The wording for a region that has scrolled somewhere: the end when the visible
  ///     share reaches the bottom of the content, and partway down with more below otherwise.
  ///     </summary>
  /// <param name="verticalPercent">How far down the region is scrolled.</param>
  /// <param name="viewPercent">How much of the content is visible.</param>
  private static string EndOrPartway(double verticalPercent, double viewPercent) =>
    verticalPercent + Math.Max(viewPercent, 0) >= 100
      ? "at the end, nothing below"
      : string.Create(CultureInfo.InvariantCulture, $"{Whole(verticalPercent)}% down, more below");

  /// <summary>The raster points the overlay marks, in the delivered raster's pixels: the
  ///     cursor first when it is known, then one entry per event point in the order the `at`
  ///     lines name them - a drag contributes both endpoints. The label is the `at` number; the
  ///     cursor carries <see cref="PointerOverlay.CursorLabel"/>.
  ///     <para>The transform is <see cref="BoxPoint"/> over the delivered raster's space, the
  ///     same one the rows' boxes use, so a marker can never name a pixel the corresponding
  ///     box would not.</para></summary>
  /// <param name="pointer">The parsed pointer block, or null when the capture carried none.</param>
  /// <param name="windowBounds">The window's screen bounds as {x,y,w,h}.</param>
  /// <param name="deliveredWidth">The delivered raster's width.</param>
  /// <param name="deliveredHeight">The delivered raster's height.</param>
  internal static IReadOnlyList<(int X, int Y, int Label)> MarkerPoints(CaptureAppPointerBlock? pointer,
      int[] windowBounds, int deliveredWidth, int deliveredHeight)
  {
    List<(int X, int Y, int Label)> points = [];
    if (pointer is null || deliveredWidth <= 0 || deliveredHeight <= 0)
    {
      return points;
    }

    BoxSpace boxes = BoxSpaceFor(windowBounds, deliveredWidth, deliveredHeight);
    if (boxes.RasterWidth <= 0)
    {
      return points;
    }

    if (pointer.CursorX is { } cx && pointer.CursorY is { } cy)
    {
      (int x, int y) = BoxPoint(cx, cy, boxes);
      points.Add((x, y, PointerOverlay.CursorLabel));
    }

    for (int i = 0; i < pointer.Events.Count; i++)
    {
      CaptureAppPointerEvent pointerEvent = pointer.Events[i];
      (int x, int y) = BoxPoint(pointerEvent.X, pointerEvent.Y, boxes);
      points.Add((x, y, i + 1));
      if (pointerEvent.ToX is { } tx && pointerEvent.ToY is { } ty)
      {
        (int ex, int ey) = BoxPoint(tx, ty, boxes);
        points.Add((ex, ey, i + 1));
      }
    }

    return points;
  }

  /// <summary>The row's handle token, rendered immediately before the role: '#&lt;handle&gt;'
  ///     or an empty string when the row carries no handle. A handle names the control for the
  ///     life of its owning window, so a target that carries it survives the tree being
  ///     renumbered while an index does not.
  ///     <para>A row whose runtime id could not be read carries no handle and renders no
  ///     token, rather than a placeholder that would look addressable and never resolve.</para>
  ///     </summary>
  /// <param name="handle">The row's handle, or null when it has none.</param>
  internal static string HandleTokenOf(string? handle) => handle is { Length: > 0 } ? "#" + handle : "";

  /// <summary>The box length for one axis: the window-relative length when no raster was
  ///     delivered, and otherwise that length in raster pixels, floored to at least 1 so a thin
  ///     element still renders a box that can be addressed.</summary>
  /// <param name="value">The window-relative length.</param>
  /// <param name="target">The raster's length along the same axis, or 0 when no raster was
  ///     delivered.</param>
  /// <param name="source">The window's length along the same axis.</param>
  private static int BoxLength(int value, int target, int source) =>
    target <= 0 || source <= 0 ? value : Math.Max(1, Scale(value, target, source));

  /// <summary>Maps one window-relative length onto the delivered raster, floored.</summary>
  /// <param name="value">The window-relative length.</param>
  /// <param name="target">The raster's length along the same axis.</param>
  /// <param name="source">The window's length along the same axis.</param>
  private static int Scale(int value, int target, int source) =>
    source <= 0 ? value : (int)Math.Floor(value * (double)target / source);
  private static void AppendRow(StringBuilder sb, CaptureAppElement e, int indent, BoxSpace boxes, bool changed = false)
  {
    if (changed)
    {
      _ = sb.Append('~');
    }

    _ = sb.Append(' ', 1 + Math.Min(indent, IndentCap));
    _ = sb.Append('[').Append(e.Index.ToString(CultureInfo.InvariantCulture)).Append("] ");
    if (HandleTokenOf(e.Handle) is { Length: > 0 } handle)
    {
      _ = sb.Append(handle).Append(' ');
    }

    _ = sb.Append(e.Role);
    if (HasText(e.Title))
    {
      _ = sb.Append(' ').Append(NameToken(e.Title));
    }

    if (HasText(e.Value))
    {
      _ = sb.Append(" = ").Append(Quote(Truncate(Flatten(e.Value))));
    }

    List<string> flags = FlagsOf(e);
    if (flags.Count > 0)
    {
      _ = sb.Append(" (").Append(string.Join(" ", flags)).Append(')');
    }

    List<string> actions = [.. e.Actions.Where(a => !IsDefaultAction(a))];
    if (actions.Count > 0)
    {
      _ = sb.Append(" actions=[").Append(string.Join(",", actions)).Append(']');
    }

    _ = sb.Append(' ').Append(BoxToken(e.Bounds, boxes));
    if (ScrollTokenOf(e.Scroll) is { Length: > 0 } scroll)
    {
      _ = sb.Append(' ').Append(scroll);
    }

    _ = sb.Append('\n');
  }

  /// <summary>The row's state flags in the fixed brief order: pressable, editable,
  ///     has_menu, focused, selected, default_action, disabled.</summary>
  private static List<string> FlagsOf(CaptureAppElement e)
  {
    List<string> flags = [];
    if (e.Pressable)
    {
      flags.Add("pressable");
    }

    if (e.Editable)
    {
      flags.Add("editable");
    }

    if (e.HasMenu)
    {
      flags.Add("has_menu");
    }

    if (e.Focused)
    {
      flags.Add("focused");
    }

    if (e.Selected)
    {
      flags.Add("selected");
    }

    if (IsDefaultAction(e))
    {
      flags.Add("default_action");
    }

    if (!e.Enabled)
    {
      flags.Add("disabled");
    }

    return flags;
  }

  /// <summary>Trim to the cap by priority score, re-add ancestors of kept rows,
  ///     then restore index order. Score weights are the brief's ranking.</summary>
  private static (int Shown, IReadOnlyList<int> Order) Trim(IReadOnlyList<CaptureAppElement> elements, int cap)
  {
    if (elements.Count <= cap)
    {
      IReadOnlyList<int> all = [.. Enumerable.Range(0, elements.Count)];
      return (elements.Count, all);
    }

    List<(int Index, int Score)> ranked = [];
    for (int i = 0; i < elements.Count; i++)
    {
      ranked.Add((i, Score(elements[i])));
    }

    List<int> kept = [.. ranked.OrderByDescending(r => r.Score).ThenBy(r => r.Index).Take(cap).Select(r => r.Index)];
    HashSet<int> keep = [.. kept];
    foreach (int ancestor in Ancestors(elements, kept))
    {
      _ = keep.Add(ancestor);
    }

    IReadOnlyList<int> order = [.. keep.OrderBy(i => i)];
    return (order.Count, order);
  }

  /// <summary>Ancestors of the kept rows: for every kept element, every other
  ///     element whose bounds strictly contain it (same peer rule as Depth).</summary>
  private static IEnumerable<int> Ancestors(IReadOnlyList<CaptureAppElement> elements, List<int> kept)
  {
    foreach (int i in kept)
    {
      for (int j = 0; j < elements.Count; j++)
      {
        if (j == i || !Contains(elements[j].Bounds, elements[i].Bounds))
        {
          continue;
        }

        if (Area(elements[j].Bounds) > Area(elements[i].Bounds)
            || (Area(elements[j].Bounds) == Area(elements[i].Bounds) && j < i))
        {
          yield return j;
        }
      }
    }
  }

  /// <summary>The brief's priority ranking, verbatim: focused +220, selected +240,
  ///     default_action +240, pressable+enabled +200, leaf control +100, editable
  ///     +120, has title +60, has_menu +30, has value +20, containers -120,
  ///     zero-area -400. Weights ride the rule table; Score sums the matching rules.
  ///     </summary>
  private static readonly (Func<CaptureAppElement, bool> Matches, int Weight)[] ScoreRules =
  [
    (static e => e.Focused, 220),
    (static e => e.Selected, 240),
    (static e => IsDefaultAction(e), 240),
    (static e => e.Pressable && e.Enabled, 200),
    (static e => IsLeaf(e), 100),
    (static e => e.Editable, 120),
    (static e => HasText(e.Title), 60),
    (static e => e.HasMenu, 30),
    (static e => HasText(e.Value), 20),
    (static e => IsContainer(e), -120),
    (static e => IsZeroArea(e), -400),
  ];

  private static int Score(CaptureAppElement e)
  {
    int score = 0;
    foreach ((Func<CaptureAppElement, bool> matches, int weight) in ScoreRules)
    {
      if (matches(e))
      {
        score += weight;
      }
    }

    return score;
  }

  /// <summary>leaf control: a non-container with no children of its own in the
  ///     delivered table.</summary>
  private static bool IsLeaf(CaptureAppElement e) => !IsContainer(e) && !HasChildren(e);

  private static bool IsContainer(CaptureAppElement e) => e.Kind is "pane" or "group" or "window";


  /// <summary>Depth derivation over a parent-free wire table: one more than the
  ///     number of strictly smaller CONTAINING bounds; equal-area boxes are peers
  ///     (lower index is the ancestor). O(n^2) per render - fine at the 1500 cap.</summary>
  private static int Depth(IReadOnlyList<CaptureAppElement> elements, int target)
  {
    int targetAt = -1;
    for (int i = 0; i < elements.Count; i++)
    {
      if (elements[i].Index == target)
      {
        targetAt = i;
        break;
      }
    }

    if (targetAt < 0)
    {
      return 0;
    }

    CaptureAppElement e = elements[targetAt];
    int depth = 0;
    for (int i = 0; i < elements.Count; i++)
    {
      if (i == targetAt || !Contains(elements[i].Bounds, e.Bounds))
      {
        continue;
      }

      if (Area(elements[i].Bounds) > Area(e.Bounds)
          || (Area(elements[i].Bounds) == Area(e.Bounds) && i < targetAt))
      {
        depth++;
      }
    }

    return depth;
  }

  private static bool Contains(int[] outer, int[] inner) => outer[0] <= inner[0] && outer[1] <= inner[1]
    && outer[0] + outer[2] >= inner[0] + inner[2] && outer[1] + outer[3] >= inner[1] + inner[3];

  private static long Area(int[] b) => (long)b[2] * b[3];

  /// <summary>The element's default press: the ubiquitous press action the broker
  ///     already filtered from actions[]. Recovered as press or invoke.
  ///     </summary>
  private static bool IsDefaultAction(CaptureAppElement e) => e.Actions.Any(IsUbiquitousPress);

  private static bool IsDefaultAction(string action) => IsUbiquitousPress(action);

  private static bool IsUbiquitousPress(string action) =>
    string.Equals(action, "press", StringComparison.OrdinalIgnoreCase)
    || string.Equals(action, "invoke", StringComparison.OrdinalIgnoreCase);

  private static bool HasChildren(CaptureAppElement e) => (e.ChildrenTotal ?? 0) > 0;

  private static bool HasText(string? s) => !string.IsNullOrEmpty(s);

  private static bool IsZeroArea(CaptureAppElement e) => e.Bounds[2] <= 0 || e.Bounds[3] <= 0;

  /// <summary>Newlines flatten to spaces so one element stays one line.</summary>
  private static string Flatten(string? s) => (s ?? string.Empty).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

  /// <summary>A row's name: whole when it fits the cap, otherwise its first characters, an
  ///     ellipsis, and a name_len token carrying the full length. A control's accessible name
  ///     can be an entire document, so an unbounded name costs thousands of characters on one
  ///     row; the token says the name was cut, and the row stays addressable by index or
  ///     handle. A name at or under the cap renders whole with no token.</summary>
  private static string NameToken(string? name)
  {
    string flat = Flatten(name);
    return flat.Length <= MaxNameLength
      ? Quote(flat)
      : string.Create(CultureInfo.InvariantCulture, $"{Quote(flat[..MaxNameLength] + Ellipsis)} name_len={flat.Length}");
  }

  private static string Truncate(string value) => value.Length <= MaxValueLength
    ? value
    : value[..MaxValueLength] + Ellipsis;

  private static string Quote(string? s) => "\"" + (s ?? string.Empty) + "\"";
}
