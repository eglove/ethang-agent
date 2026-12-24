using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace eThangAgent.ComputerUse.ACL;

/// <summary>Wire frame records (spec 7): requests <c>{id, method, params}</c>, replies
///     <c>{id, result}</c> or <c>{id, error:{code, message, details}}</c>. Ids are monotonic
///     from 1 for requests; the authenticate frame carries the fixed id 0. Parsing is
///     strict: a reply frame without an id, or with neither result nor error, is a
///     protocol violation the caller reports as a transport failure.</summary>
public static class BrokerProtocolConstants
{
  /// <summary>The NDJSON frame ceiling: frames above it are rejected and the connection
  ///     is closed (the wire carries observations and screenshots, never unbounded payloads).</summary>
  public const int MaxFrameBytes = 64 * 1024 * 1024;
}

/// <summary>One outgoing request frame.</summary>
public sealed record BrokerRequest(int Id, string Method, JsonElement? Params)
{
  /// <summary>The authenticate frame: always id 0, per the handshake contract.</summary>
  public static BrokerRequest Authenticate(string token) => new(0, "authenticate",
      JsonSerializer.SerializeToElement(new AuthenticateParams(token), WireOptions));

  /// <summary>A normal request frame with the next monotonic id.</summary>
  public static BrokerRequest Create(int id, string method, JsonElement? parameters) => new(id, method, parameters);

  internal static readonly JsonSerializerOptions WireOptions = BrokerWire.Options;

  public string ToJson() => Params is { } p
      ? JsonSerializer.Serialize(new BrokerRequestWire(Id, Method, p), WireOptions)
      : JsonSerializer.Serialize(new BrokerRequestNoParams(Id, Method), WireOptions);

  private sealed record BrokerRequestWire(int Id, string Method, JsonElement Params);
  private sealed record BrokerRequestNoParams(int Id, string Method);
}

/// <summary>authenticate params: the per-spawn shared token.</summary>
public sealed record AuthenticateParams(string Token);

/// <summary>hello params: the protocol version this client speaks.</summary>
public sealed record HelloParams(int ProtocolVersion, string Platform);

/// <summary>One incoming reply frame, parsed to its discriminated shape. A reply carries
///     exactly one of Result or Error; Error is non-null with a wire code and message.</summary>
public sealed record BrokerReply(int Id, JsonElement? Result, BrokerWireError? Error)
{
  /// <summary>Parses one reply frame; null when the frame is not a well-formed reply
  ///     (missing id, or neither result nor error present).</summary>
  public static BrokerReply? Parse(string json) => TryParseDocument(json) is not { } el ? null : TryBuildReply(el);

  /// <summary>Parses the JSON document; only a JSON object qualifies as a frame root.</summary>
  private static JsonElement? TryParseDocument(string json)
  {
    try
    {
      using JsonDocument doc = JsonDocument.Parse(json);
      JsonElement root = doc.RootElement.Clone();
      return root.ValueKind == JsonValueKind.Object ? root : null;
    }
    catch (JsonException)
    {
      return null;
    }
  }

  /// <summary>Assembles the reply from a parsed frame object: the id is mandatory, the
  ///     payload slices are read independently, a frame carrying neither slice is
  ///     not a reply, and a PRESENT-but-malformed error object invalidates the whole
  ///     frame (the parse is fail-closed, never a guessed reply).</summary>
  private static BrokerReply? TryBuildReply(JsonElement el)
  {
    if (!TryReadId(el, out int id) || !TryReadError(el, out BrokerWireError? error))
    {
      return null;
    }

    JsonElement? result = ReadResult(el);
    return result is null && error is null ? null : new BrokerReply(id, result, error);
  }

  /// <summary>Reads the mandatory numeric id; false when absent or not a JSON number.</summary>
  private static bool TryReadId(JsonElement el, out int id)
  {
    id = 0;
    if (!el.TryGetProperty("id", out JsonElement idEl) || idEl.ValueKind != JsonValueKind.Number
        || !idEl.TryGetInt32(out int parsed))
    {
      return false;
    }

    id = parsed;
    return true;
  }

  /// <summary>Reads the optional result slice; absent when the key is missing.</summary>
  private static JsonElement? ReadResult(JsonElement el) =>
    el.TryGetProperty("result", out JsonElement r) ? r : null;

  /// <summary>Reads the optional error slice: true means the slice was consumed (error
  ///     null when it parsed to no error), false means the frame is malformed. A present
  ///     error OBJECT without a string code is malformed and invalidates the frame.</summary>
  private static bool TryReadError(JsonElement el, out BrokerWireError? error)
  {
    error = null;
    if (!el.TryGetProperty("error", out JsonElement e) || e.ValueKind != JsonValueKind.Object)
    {
      return true; // no error slice: consumed, no error
    }

    string? code = Wire.Str(e, "code");
    if (code is null)
    {
      return false; // present but malformed: the whole frame is invalid
    }

    error = new BrokerWireError(code, Wire.StrOr(e, "message") ?? "", Wire.StrOr(e, "details"));
    return true;
  }
}

/// <summary>Wire JSON options: camelCase names, relaxed string escaping so multi-byte
///     UTF-8 (window titles, values) travels as real UTF-8 bytes, not escape sequences.
///     The NDJSON frame decode must therefore be true UTF-8, never per-byte chars.</summary>
public static class BrokerWire
{
  public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
  {
    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
  };
}

/// <summary>The error object of a failed reply: the wire code, a human message, and an
///     optional details payload.</summary>
public sealed record BrokerWireError(string Code, string Message, string? Details);


// ---- Typed result records (spec 7): capture_app results and action receipts ----
// ---- Display captures: a monitor is a surface with no app and no window ----

/// <summary>One display as the wire states it: the index a target names it by, the device
///     name, whether it is primary, its bounds in physical pixels, and its DPI scale.</summary>
#pragma warning disable CA1819 // Named decision: bounds is a wire row cell (int[4] x,y,w,h) copied verbatim into rendering; a copy per read allocates for nothing.
public sealed record CaptureMonitor(int Index, string Name, bool Primary, int[] Bounds, double Scale)
#pragma warning restore CA1819
{
  internal static CaptureMonitor? From(JsonElement el) =>
    el.ValueKind == JsonValueKind.Object
    && Wire.Int(el, "index") is { } index
    && Wire.Str(el, "name") is { } name
    && Wire.Bounds(el) is { Length: >= 4 } bounds
      ? new CaptureMonitor(index, name, Wire.Bool(el, "primary"), bounds, Wire.Double(el, "scale") ?? 1.0)
      : null;
}

/// <summary>The window that holds focus when a display was observed: what input aimed at the
///     display will reach, since a display is not focused and nothing is brought forward for
///     it.</summary>
public sealed record CaptureAppFocus(int Pid, string? Title, string? Exe)
{
  /// <summary>The window handle of the window that holds the foreground, when the broker named
  ///     one: it is what tells two windows of one process apart.</summary>
  public int? WindowId { get; init; }

  internal static CaptureAppFocus? From(JsonElement el) =>
    el.ValueKind == JsonValueKind.Object && Wire.Int(el, "pid") is { } pid
      ? new CaptureAppFocus(pid, Wire.Str(el, "title"), Wire.Str(el, "exe")) { WindowId = Wire.Int(el, "window_id") }
      : null;
}

/// <summary>A display capture: the same element table and pointer block a window capture
///     carries, over the display's own rect, plus the display and the window holding focus.
///     There is no app and no window member because a display is neither.</summary>
public sealed record CaptureMonitorResult(
  string StateId,
  string SnapshotMode,
  string? BaseStateId,
  CaptureMonitor Monitor,
  CaptureAppFocus? Focus,
  IReadOnlyList<CaptureAppElement> Elements,
  CaptureAppScreenshot? Screenshot,
  string? EffectEvidence)
{
  /// <summary>The first element index this capture carries.</summary>
  public int ElementOffset { get; init; }

  /// <summary>How many elements the walk collected in total, across every page.</summary>
  public int ElementTotal { get; init; }

  /// <summary>True when the depth cap cut the tree short, so <see cref="ElementTotal"/> is
  ///     a floor rather than a count.</summary>
  public bool ElementTruncated { get; init; }

  /// <summary>The pointer block: where the cursor is and what pointer input landed since
  ///     the previous observation. Null when the broker sent none.</summary>
  public CaptureAppPointerBlock? PointerBlock { get; init; }

  /// <summary>Parses the reply's result as a display capture; null when the result is
  ///     absent, not an object, or missing required keys of the wrong kinds.</summary>
  public static CaptureMonitorResult? From(BrokerReply reply)
  {
    ArgumentNullException.ThrowIfNull(reply);
    return reply.Error is null && reply.Result is { } root && root.ValueKind == JsonValueKind.Object
      && TryParseHeader(root, out string? stateId, out string? snapshotMode, out CaptureMonitor? monitor)
      && TryParseElements(root, out List<CaptureAppElement>? elements)
      && TryParseScreenshot(root, out CaptureAppScreenshot? screenshot)
        ? new CaptureMonitorResult(stateId, snapshotMode, Wire.StrOr(root, "base_state_id"),
            monitor, FocusOf(root), elements, screenshot, Wire.StrOr(root, "effect_evidence"))
        {
          ElementOffset = Wire.Int(root, "element_offset") ?? 0,
          ElementTotal = Wire.Int(root, "element_total") ?? elements.Count,
          ElementTruncated = Wire.Bool(root, "element_truncated"),
          PointerBlock = CaptureAppPointerBlock.FromRoot(root),
        }
        : null;
  }

  /// <summary>Reads the mandatory header keys: state_id, a known snapshot_mode, and the
  ///     monitor object. Any miss fails the parse.</summary>
  private static bool TryParseHeader(JsonElement root,
      [NotNullWhen(true)] out string? stateId, [NotNullWhen(true)] out string? snapshotMode,
      [NotNullWhen(true)] out CaptureMonitor? monitor)
  {
    stateId = Wire.Str(root, "state_id");
    snapshotMode = Wire.Str(root, "snapshot_mode");
    monitor = root.TryGetProperty("monitor", out JsonElement monitorEl) ? CaptureMonitor.From(monitorEl) : null;
    return stateId is not null && snapshotMode is "full" or "delta" or "no_change" && monitor is not null;
  }

  /// <summary>Reads the optional focus object: absent or malformed reads as no window
  ///     holding focus, which the renderer states rather than hides.</summary>
  private static CaptureAppFocus? FocusOf(JsonElement root) =>
    root.TryGetProperty("focus", out JsonElement focusEl) ? CaptureAppFocus.From(focusEl) : null;

  /// <summary>Reads the element table: an absent or non-array 'elements' key yields an
  ///     empty table; a row that fails its typed parse fails the whole capture.</summary>
  private static bool TryParseElements(JsonElement root, [NotNullWhen(true)] out List<CaptureAppElement>? elements)
  {
    elements = [];
    if (!root.TryGetProperty("elements", out JsonElement elementsEl)
        || elementsEl.ValueKind != JsonValueKind.Array)
    {
      return true;
    }

    foreach (JsonElement el in elementsEl.EnumerateArray())
    {
      if (CaptureAppElement.From(el) is not { } element)
      {
        return false;
      }

      elements.Add(element);
    }

    return true;
  }

  /// <summary>Reads the optional screenshot: absent or non-object yields none; a present
  ///     object that fails its typed parse fails the whole capture.</summary>
  private static bool TryParseScreenshot(JsonElement root, out CaptureAppScreenshot? screenshot)
  {
    screenshot = null;
    if (!root.TryGetProperty("screenshot", out JsonElement shotEl) || shotEl.ValueKind != JsonValueKind.Object)
    {
      return true;
    }

    screenshot = CaptureAppScreenshot.From(shotEl);
    return screenshot is not null;
  }
}

/// <summary>The surface one capture observed: one window of one app, or one display. The two
///     shapes are distinct records because a display has no app and no window, and a caller
///     that had to check for nulls could not tell which of the two it was holding.</summary>
#pragma warning disable CA1034 // Named decision: the surface cases ARE the contract; public nested cases keep the case names as declared.
public abstract record ObservedSurface
{
  /// <summary>One window of one app.</summary>
  public sealed record AppWindow(CaptureAppResult Capture) : ObservedSurface;

  /// <summary>One display.</summary>
  public sealed record Monitor(CaptureMonitorResult Capture) : ObservedSurface;
#pragma warning restore CA1034

  /// <summary>Parses a capture_app reply into the surface it observed; null when the reply
  ///     carries an error or a shape neither case accepts.</summary>
  public static ObservedSurface? From(BrokerReply reply)
  {
    ArgumentNullException.ThrowIfNull(reply);
    return reply.Error is not null ? null : SurfaceOf(reply);
  }

  /// <summary>The surface a successful reply carries: a display when its result states one,
  ///     otherwise the window capture the result must then be.</summary>
  private static ObservedSurface? SurfaceOf(BrokerReply reply) =>
    CaptureMonitorResult.From(reply) switch
    {
      { } monitor => new Monitor(monitor),
      null => CaptureAppResult.From(reply) is { } window ? new AppWindow(window) : null,
    };
}

/// <summary>capture_app result (spec 7): the observation ledger row the broker returns.
///     All field names mirror the wire keys exactly. From(BrokerReply) parses the reply's
///     result object; a wrong-shape result returns null (fail-closed), never a guess.</summary>
public sealed record CaptureAppResult(
  string StateId,
  string SnapshotMode,
  string? BaseStateId,
  CaptureAppApp App,
  CaptureAppWindow Window,
  IReadOnlyList<CaptureAppElement> Elements,
  CaptureAppScreenshot? Screenshot,
  string? EffectEvidence)
{
  /// <summary>The first element index this capture carries.</summary>
  public int ElementOffset { get; init; }

  /// <summary>How many elements the walk collected in total, across every page.</summary>
  public int ElementTotal { get; init; }

  /// <summary>True when the depth cap cut the tree short, so <see cref="ElementTotal"/> is
  ///     a floor rather than a count.</summary>
  public bool ElementTruncated { get; init; }

  /// <summary>The pointer block: where the cursor is and what pointer input landed since
  ///     the previous observation. Null when the broker sent none.</summary>
  public CaptureAppPointerBlock? PointerBlock { get; init; }

  /// <summary>The window that holds the foreground when the capture was taken, or null when the
  ///     broker sent none. A window observation states whether THIS window is the one that
  ///     holds it, because input aimed at a window that is not in front is refused.</summary>
  public CaptureAppFocus? Foreground { get; init; }

  /// <summary>The coarse grid of colours the broker sampled from the window's raster, or null
  ///     when the capture was not asked for one.</summary>
  public RasterSample? RasterSample { get; init; }

  /// <summary>Parses the reply's result as a capture_app result; null when the result is
  ///     absent, not an object, or missing required keys of the wrong kinds.</summary>
  public static CaptureAppResult? From(BrokerReply reply)
  {
    ArgumentNullException.ThrowIfNull(reply);
    return reply.Error is not null || reply.Result is not { } root || root.ValueKind != JsonValueKind.Object
      ? null
      : TryBuildFromRoot(root);
  }

  /// <summary>Builds the typed capture from a valid result object: header first, then
  ///     the element table, then the optional screenshot - one parse phase per slice.</summary>
  private static CaptureAppResult? TryBuildFromRoot(JsonElement root) => TryParseHeader(
        root, out string? stateId, out string? snapshotMode, out CaptureAppApp? app, out CaptureAppWindow? window)
    && TryParseElements(root, out List<CaptureAppElement>? elements)
    && TryParseScreenshot(root, out CaptureAppScreenshot? screenshot)
    && TryParseRasterSample(root, out RasterSample? rasterSample)
      ? new CaptureAppResult(stateId, snapshotMode, Wire.StrOr(root, "base_state_id"), app, window,
          elements, screenshot, Wire.StrOr(root, "effect_evidence"))
      {
        ElementOffset = Wire.Int(root, "element_offset") ?? 0,
        ElementTotal = Wire.Int(root, "element_total") ?? elements.Count,
        ElementTruncated = Wire.Bool(root, "element_truncated"),
        PointerBlock = CaptureAppPointerBlock.FromRoot(root),
        Foreground = ForegroundOf(root),
        RasterSample = rasterSample,
      }
      : null;

  /// <summary>Reads the optional foreground object: absent or malformed reads as no window
  ///     holding the foreground, which the renderer states rather than hides.</summary>
  private static CaptureAppFocus? ForegroundOf(JsonElement root) =>
    root.TryGetProperty("foreground", out JsonElement foreground) ? CaptureAppFocus.From(foreground) : null;

  /// <summary>Reads the mandatory header keys: state_id, a known snapshot_mode, and the
  ///     app/window objects parsed through their typed records. Any miss fails the parse.</summary>
  private static bool TryParseHeader(JsonElement root,
      [NotNullWhen(true)] out string? stateId, [NotNullWhen(true)] out string? snapshotMode,
      [NotNullWhen(true)] out CaptureAppApp? app, [NotNullWhen(true)] out CaptureAppWindow? window)
  {
    stateId = Wire.Str(root, "state_id");
    snapshotMode = Wire.Str(root, "snapshot_mode");
    app = null;
    window = null;
    if (stateId is null || snapshotMode is not ("full" or "delta" or "no_change")
        || !root.TryGetProperty("app", out JsonElement appEl) || appEl.ValueKind != JsonValueKind.Object
        || !root.TryGetProperty("window", out JsonElement windowEl) || windowEl.ValueKind != JsonValueKind.Object)
    {
      return false;
    }

    app = CaptureAppApp.From(appEl);
    window = CaptureAppWindow.From(windowEl);
    return app is not null && window is not null;
  }

  /// <summary>Reads the element table: an absent or non-array 'elements' key yields an
  ///     empty table; a row that fails its typed parse fails the whole capture.</summary>
  private static bool TryParseElements(JsonElement root, [NotNullWhen(true)] out List<CaptureAppElement>? elements)
  {
    elements = [];
    if (!root.TryGetProperty("elements", out JsonElement elementsEl)
        || elementsEl.ValueKind != JsonValueKind.Array)
    {
      return true;
    }

    foreach (JsonElement el in elementsEl.EnumerateArray())
    {
      CaptureAppElement? element = CaptureAppElement.From(el);
      if (element is null)
      {
        return false;
      }

      elements.Add(element);
    }

    return true;
  }

  /// <summary>Reads the optional screenshot: absent or non-object yields none; a present
  ///     object that fails its typed parse fails the whole capture.</summary>
  private static bool TryParseScreenshot(JsonElement root, out CaptureAppScreenshot? screenshot)
  {
    screenshot = null;
    if (!root.TryGetProperty("screenshot", out JsonElement shotEl) || shotEl.ValueKind != JsonValueKind.Object)
    {
      return true;
    }

    screenshot = CaptureAppScreenshot.From(shotEl);
    return screenshot is not null;
  }

  /// <summary>Reads the optional raster sample: absent or non-object yields none; a present
  ///     object that fails its typed parse fails the whole capture.</summary>
  private static bool TryParseRasterSample(JsonElement root, out RasterSample? sample)
  {
    sample = null;
    if (!root.TryGetProperty("raster_sample", out JsonElement sampleEl) || sampleEl.ValueKind != JsonValueKind.Object)
    {
      return true;
    }

    sample = RasterSample.From(sampleEl);
    return sample is not null;
  }
}

/// <summary>capture_app app identity: pid plus the optional display names.</summary>
public sealed record CaptureAppApp(int Pid, string? Name, string? Aumid, string? Exe)
{
  internal static CaptureAppApp? From(JsonElement el) => Wire.Int(el, "pid") is not { } pid
    ? null
    : new CaptureAppApp(pid, Wire.StrOr(el, "name"), Wire.StrOr(el, "aumid"), Wire.StrOr(el, "exe"));
}

/// <summary>capture_app window: title, broker window id, pixel bounds, and the modal
///     surface classification (kind: window|attached_dialog|open_panel|save_panel|popover).</summary>
#pragma warning disable CA1819 // Named decision: bounds is a wire row cell (int[4] x,y,w,h) copied verbatim into rendering; a copy per element allocates for nothing.
public sealed record CaptureAppWindow(string Title, int WindowId, int[] Bounds, string SurfaceKind, string SurfaceLifecycle)
#pragma warning restore CA1819
{
#pragma warning restore CA1819
  internal static CaptureAppWindow? From(JsonElement el)
  {
    string? title = Wire.Str(el, "title");
    int? windowId = Wire.Int(el, "window_id");
    int[]? bounds = Wire.Bounds(el);
    string? kind = Wire.Str(el, "surface_kind");
    string? lifecycle = Wire.Str(el, "surface_lifecycle");
    return title is null || windowId is null || bounds is null || kind is null || lifecycle is null
      ? null
      : new CaptureAppWindow(title, windowId.Value, bounds, kind, lifecycle);
  }
}

/// <summary>An element's scroll state as the wire reports it: how far down it is scrolled
///     and how much of its content is visible, as percentages, plus whether the horizontal
///     axis scrolls and how far across it is. Every percentage is UIA's own 0..100 scale.
///     </summary>
public sealed record CaptureAppScroll(
  double VerticalPercent,
  double ViewPercent,
  bool HorizontallyScrollable,
  double HorizontalPercent)
{
  internal static CaptureAppScroll? From(JsonElement el) =>
    el.ValueKind == JsonValueKind.Object && Wire.Double(el, "vertical_percent") is { } vertical && vertical >= 0
      ? new CaptureAppScroll(vertical, Wire.Double(el, "view_percent") ?? NoScroll,
        Wire.Bool(el, "horizontally_scrollable"), Wire.Double(el, "horizontal_percent") ?? NoScroll)
      : null;

  /// <summary>UIA's sentinel for an axis that does not scroll, on the same scale as the
  ///     percentages: a scroll pattern reporting it has nothing to disclose. A real position
  ///     is never negative, so any negative percentage reads as this sentinel.</summary>
  public const double NoScroll = -1;
}

/// <summary>One observed element row: the spec 3.1 element table, wire-faithful.
///     There is NO default_action flag on the wire: the renderer derives it from
///     actions[] containing press/invoke (the ubiquitous default press).</summary>
#pragma warning disable CA1819 // Named decision: bounds is a wire row cell, see CaptureAppWindow.
public sealed record CaptureAppElement(
  int Index,
  string Role,
  string Kind,
  string? Title,
  string? Value,
  int[] Bounds,
  bool Enabled,
  bool Editable,
  IReadOnlyList<string> Actions,
  bool Focused,
  bool Selected,
  bool Pressable,
  bool HasMenu,
  int? ChildrenTotal,
  int? ChildrenShown,
  int? ChildrenOffset)
{
  /// <summary>The element's scroll state, or null when it does not scroll. A row that
  ///     cannot scroll carries no scroll state, so the renderer has nothing to state.</summary>
  public CaptureAppScroll? Scroll { get; init; }

  /// <summary>The element's handle: the UIA runtime id rendered as lowercase hex joined by
  ///     '.', or null when the broker could not read one. A handle names the control for the
  ///     life of its owning window, so it survives the tree being renumbered; an index does
  ///     not.</summary>
  public string? Handle { get; init; }

  internal static CaptureAppElement? From(JsonElement el) =>
    el.ValueKind == JsonValueKind.Object
      && Wire.Int(el, "index") is { } index
      && Wire.Str(el, "role") is { } role
      && Wire.Str(el, "kind") is { } kind
      && Wire.Bounds(el) is { } bounds
      ? RowOf(el, index, role, kind, bounds)
      : null;

  /// <summary>The row built from a header that has already been validated, with the scroll
  ///     state read from the row's own scroll block when it carries one.</summary>
  private static CaptureAppElement RowOf(JsonElement el, int index, string role, string kind, int[] bounds) =>
    new(index, role, kind, Wire.StrOr(el, "title"), Wire.StrOr(el, "value"),
      bounds, Wire.Bool(el, "enabled"), Wire.Bool(el, "editable"), ActionsOf(el), Wire.Bool(el, "focused"),
      Wire.Bool(el, "selected"), Wire.Bool(el, "pressable"), Wire.Bool(el, "has_menu"),
      Wire.Int(el, "children_total"), Wire.Int(el, "children_shown"), Wire.Int(el, "children_offset"))
    {
      Scroll = el.TryGetProperty("scroll", out JsonElement scrollEl) ? CaptureAppScroll.From(scrollEl) : null,
      Handle = Wire.StrOr(el, "handle") is { Length: > 0 } handle ? handle : null,
    };

  /// <summary>The row's advertised actions: the string entries of its actions array, and
  ///     nothing else. A row with no array, or with non-string entries, advertises none.</summary>
  /// <param name="el">The wire row.</param>
  private static List<string> ActionsOf(JsonElement el)
  {
    List<string> actions = [];
    if (!el.TryGetProperty("actions", out JsonElement actionsEl) || actionsEl.ValueKind != JsonValueKind.Array)
    {
      return actions;
    }

    foreach (JsonElement a in actionsEl.EnumerateArray())
    {
      if (a.ValueKind == JsonValueKind.String)
      {
        actions.Add(a.GetString()!);
      }
    }

    return actions;
  }
}

/// <summary>capture_app screenshot: base64 PNG raster, pixel size, the pointer cell, and
///     the blank flag (non-actionable rasters are withheld upstream, not delivered).</summary>
public sealed record CaptureAppScreenshot(string Data, int Width, int Height, CaptureAppPointer? PointerRect, bool Blank)
{
  internal static CaptureAppScreenshot? From(JsonElement el)
  {
    string? data = Wire.Str(el, "data");
    int? width = Wire.Int(el, "width");
    int? height = Wire.Int(el, "height");
    if (data is null || width is null || height is null)
    {
      return null;
    }

    CaptureAppPointer? pointer = null;
    if (el.TryGetProperty("pointer", out JsonElement pointerEl) && pointerEl.ValueKind == JsonValueKind.Object)
    {
      pointer = CaptureAppPointer.From(pointerEl);
      if (pointer is null)
      {
        return null;
      }
    }

    return new CaptureAppScreenshot(data, width.Value, height.Value, pointer, Wire.Bool(el, "blank"));
  }
}

/// <summary>The pointer overlay cell: global rect of the pointer marker.</summary>
public sealed record CaptureAppPointer(int X, int Y, int W, int H)
{
  internal static CaptureAppPointer? From(JsonElement el) => Wire.Int(el, "x") is not { } x
    || Wire.Int(el, "y") is not { } y || Wire.Int(el, "w") is not { } w || Wire.Int(el, "h") is not { } h
    ? null
    : new CaptureAppPointer(x, y, w, h);
}

/// <summary>One pointer event the broker dispatched since the previous observation: its
///     kind, the screen point it landed on, and the button or direction it carried. A drag
///     carries both endpoints as ONE event, never two clicks.</summary>
public sealed record CaptureAppPointerEvent(
  string Kind, int X, int Y, int? ToX, int? ToY, string? Button, string? Direction, string? StateId)
{
  internal static CaptureAppPointerEvent? From(JsonElement el)
  {
    if (el.ValueKind != JsonValueKind.Object)
    {
      return null;
    }

    string? kind = Wire.Str(el, "kind");
    int? x = Wire.Int(el, "x");
    int? y = Wire.Int(el, "y");
    if (kind is not ("click" or "drag" or "scroll") || x is null || y is null)
    {
      return null;
    }

    int? toX = Wire.Int(el, "to_x");
    int? toY = Wire.Int(el, "to_y");
    bool isDrag = kind == "drag";
    bool bothEnds = toX is not null && toY is not null;
    return isDrag != bothEnds
      ? null
      : new CaptureAppPointerEvent(kind, x.Value, y.Value, toX, toY,
        Wire.StrOr(el, "button"), Wire.StrOr(el, "direction"), Wire.StrOr(el, "state_id"));
  }
}

/// <summary>The pointer block of one observation: the cursor's screen position and the
///     ordered pointer events dispatched since the previous observation, newest last.
///     The cursor is null only when the broker could not read it.</summary>
public sealed record CaptureAppPointerBlock(
  int? CursorX, int? CursorY, IReadOnlyList<CaptureAppPointerEvent> Events)
{
  /// <summary>Reads the capture's top-level 'pointer' key; null when absent, and a
  ///     present-but-malformed block fails the whole capture (fail-closed, never a guess).</summary>
  internal static CaptureAppPointerBlock? FromRoot(JsonElement root) =>
    root.TryGetProperty("pointer", out JsonElement el) && el.ValueKind == JsonValueKind.Object
      ? From(el)
      : null;

  private static CaptureAppPointerBlock? From(JsonElement el)
  {
    int? cursorX = Wire.Int(el, "cursor_x");
    int? cursorY = Wire.Int(el, "cursor_y");
    if ((cursorX is null) != (cursorY is null))
    {
      return null;
    }

    List<CaptureAppPointerEvent> events = [];
    if (el.TryGetProperty("events", out JsonElement eventsEl) && eventsEl.ValueKind == JsonValueKind.Array)
    {
      foreach (JsonElement row in eventsEl.EnumerateArray())
      {
        CaptureAppPointerEvent? parsed = CaptureAppPointerEvent.From(row);
        if (parsed is null)
        {
          return null;
        }

        events.Add(parsed);
      }
    }

    return new CaptureAppPointerBlock(cursorX, cursorY, events);
  }
}

/// <summary>Action receipt (spec 7): delivery-state honesty on the wire. action_sent=false
///     must survive to the surface exactly as the broker reported it.</summary>
public sealed record BrokerActionReceipt(bool ActionSent, string DispatchStatus, string? EffectEvidence)
{
  /// <summary>Accepted dispatch states per spec 7.</summary>
  public const string Accepted = "accepted";
  public const string PossiblySent = "possibly_sent";

  /// <summary>What the control read after the action, when the broker read it back. Null for
  ///     every action that observes nothing, so an absent read-back is never reported as one.</summary>
  public string? Reads { get; init; }

  /// <summary>The action's own account of what it did, when one action did several things
  ///     worth naming. Null when the broker sent none.</summary>
  public string? Detail { get; init; }

  internal static BrokerActionReceipt? From(JsonElement el)
  {
    if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty("action_sent", out JsonElement sentEl)
        || (sentEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False)))
    {
      return null;
    }

    string? dispatch = Wire.Str(el, "dispatch_status");
    return dispatch is not (Accepted or PossiblySent)
      ? null
      : new BrokerActionReceipt(sentEl.ValueKind == JsonValueKind.True, dispatch, Wire.StrOr(el, "effect_evidence"))
      {
        Reads = Wire.StrOr(el, "reads"),
        Detail = Wire.StrOr(el, "detail"),
      };
  }

  /// <summary>Parses the reply's result as an action receipt; null when the result is absent
  ///     or not a receipt shape.</summary>
  public static BrokerActionReceipt? From(BrokerReply reply)
  {
    ArgumentNullException.ThrowIfNull(reply);
    return reply.Error is not null || reply.Result is not { } el ? null : From(el);
  }
}

/// <summary>Wire-field extraction helpers shared by the typed records: strict kinds,
///     null on kind mismatch (the caller decides fail-closed).</summary>
internal static class Wire
{
  public static string? Str(JsonElement el, string name) => el.TryGetProperty(name, out JsonElement e)
    && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

  public static string? StrOr(JsonElement el, string name) => Str(el, name);

  public static int? Int(JsonElement el, string name) => el.TryGetProperty(name, out JsonElement e)
    && e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out int v) ? v : null;

  public static double? Double(JsonElement el, string name) => el.TryGetProperty(name, out JsonElement e)
    && e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out double v) ? v : null;



  public static bool Bool(JsonElement el, string name) => el.TryGetProperty(name, out JsonElement e)
    && e.ValueKind == JsonValueKind.True;

  public static int[]? Bounds(JsonElement el) => el.TryGetProperty("bounds", out JsonElement e)
    && e.ValueKind == JsonValueKind.Array
    ? [.. e.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : throw new FormatException("bounds element"))]
    : null;
}
