using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using FlaUI.Core.AutomationElements;

namespace eThangAgent.ComputerUse.Host;

/// <summary>The broker's real observation surface (task 18): the UIA walk over the
///     requested app's window (rows on the spec 3.1 element table, indices assigned in
///     walk order and cached for the element-op dispatcher), window listing, application
///     identity, and the PrintWindow raster with blank detection. Owner loss resets the
///     element cache (A3: a new controller starts from a fresh observation).</summary>
public partial class RealBrokerObserver : IBrokerObserver, IBrokerPointerTrail, IDisposable
{
  private readonly Lock _gate = new();
  private readonly PointerTrail _pointer = new(ReadCursor);
  private readonly SurfaceTracker _surfaces = new();
  private readonly Uia3Session _session = new();
  private readonly List<AutomationElement?> _elementCache = [];

  /// <summary>The element-op seam for InputDispatch (R1): resolves a model index into
  ///     the walk's cached runtime element, and a screen point into the scrollable region
  ///     behind it so a coordinate scroll can be positioned by percentage.</summary>
  public UiaElementOps CreateElementOps() => new(ResolveElement, ScrollableIndexAt);

  /// <summary>The observation index of the scrollable element behind a screen point: the
  ///     element at the point, or its nearest ancestor carrying a Scroll pattern, matched
  ///     against the walk's cache so the caller can address it like any other element. -1
  ///     when the point resolves to no scrollable region, or to one the cache does not hold.
  ///     </summary>
  private int ScrollableIndexAt(int screenX, int screenY)
  {
    AutomationElement? at = _session.Automation.FromPoint(new Point(screenX, screenY));
    for (int depth = 0; depth < MaxScrollAncestorDepth && at is not null; depth++)
    {
      if (at.Patterns.Scroll.IsSupported)
      {
        return IndexOfCached(at);
      }

      at = at.Parent;
    }

    return -1;
  }

  /// <summary>How far above the element at a point the walk looks for a scrollable ancestor.
  ///     </summary>
  private const int MaxScrollAncestorDepth = 12;

  /// <summary>The cache index of a runtime element, matched by its UIA runtime id; -1 when
  ///     the walk did not record it.</summary>
  private int IndexOfCached(AutomationElement element)
  {
    int[]? runtimeId = element.Properties.RuntimeId.ValueOrDefault;
    lock (_gate)
    {
      for (int i = 0; i < _elementCache.Count; i++)
      {
        if (_elementCache[i] is not { } cached)
        {
          continue;
        }

        int[]? cachedId = cached.Properties.RuntimeId.ValueOrDefault;
        if (runtimeId is not null && cachedId is not null && runtimeId.SequenceEqual(cachedId))
        {
          return i;
        }
      }
    }

    return -1;
  }

  private AutomationElement? ResolveElement(int index)
  {
    lock (_gate)
    {
      return index >= 0 && index < _elementCache.Count ? _elementCache[index] : null;
    }
  }

  /// <summary>Records one dispatched pointer event for the next observation to report.</summary>
  /// <param name="pointerEvent">The event, with its resolved screen point.</param>
  public void RecordPointer(PointerEventRecord pointerEvent) => _pointer.Record(pointerEvent);

  /// <summary>Releases the UIA3 automation object the walk and element operations share.</summary>
  public void Dispose()
  {
    Dispose(true);
    GC.SuppressFinalize(this);
  }

  /// <summary>Releases the UIA3 automation object; the broker owns no unmanaged state of
  ///     its own, so the finalizer path has nothing further to release.</summary>
  protected virtual void Dispose(bool disposing)
  {
    if (disposing)
    {
      _session.Dispose();
    }
  }

  public JsonElement? ListApplications()
  {
    // One row per APP, not per window: a browser runs dozens of processes and shows several
    // windows, and a row per window hands back pids that do not address the app the caller is
    // looking at. The row names the pid of the app's first titled window, and says how many
    // windows that app has, so a caller can go from the row to a window it can use.
    int foreground = WindowFacts.ForegroundPid();
    List<object> rows = [.. EnumerateTopLevelWindows()
      .Where(w => w.Pid > 0 && w.Title.Length > 0)
      .GroupBy(w => w.Pid)
      .Select(group =>
      {
        AppIdentity identity = IdentityFor(group.Key);
        return (object)new
        {
          pid = group.Key,
          name = identity.ExeName,
          exe = identity.ExePath,
          aumid = identity.Aumid ?? string.Empty,
          active = group.Key == foreground,
          windows = group.Count(),
        };
      })];

    return JsonSerializer.SerializeToElement(rows);
  }

  public JsonElement? ListWindows(JsonElement? parameters)
  {
    ReadAppRef(parameters, out string? reqName, out string? reqAumid, out int? reqWindowId);
    int pid = RequestPid(parameters);
    int foreground = WindowFacts.ForegroundPid();
    List<object> rows = [.. EnumerateTopLevelWindows()
      .Where(window => Matches(window, pid, reqName, reqAumid, reqWindowId))
      .Select(window => (object)new
      {
        title = window.Title,
        window_id = (int)window.Handle,
        pid = window.Pid,
        active = window.Handle == foreground,
        minimized = IsMinimized(window.Handle),
        bounds = new[] { window.Rect._left, window.Rect._top, window.Rect.Width, window.Rect.Height },
      })];

    return JsonSerializer.SerializeToElement(rows);
  }

  /// <summary>True when the window satisfies every selector the caller gave. Filtering on the
  ///     pid alone silently returned the whole desktop for a name that matched nothing, which
  ///     a caller cannot tell apart from an unfiltered answer.</summary>
  private static bool Matches(Win32Window window, int pid, string? name, string? aumid, int? windowId)
  {
    return (pid <= 0 || window.Pid == pid)
      && (windowId is not int wanted || window.Handle == wanted)
      && ((name is null && aumid is null) || MatchesIdentity(window.Pid, name, aumid));
  }

  /// <summary>True when the process's identity satisfies the name or the aumid the caller
  ///     gave. A name matches without its extension, so 'chrome' matches 'chrome.exe'.
  ///     </summary>
  private static bool MatchesIdentity(int pid, string? name, string? aumid)
  {
    AppIdentity identity = IdentityFor(pid);
    bool byName = name is not null
      && identity.ExeName?.Contains(StripExe(name), StringComparison.OrdinalIgnoreCase) == true;
    return byName || (aumid is not null && string.Equals(identity.Aumid, aumid, StringComparison.OrdinalIgnoreCase));
  }

  /// <summary>True when the window is minimized. A minimized window reports its bounds as
  ///     the minimized sentinel, so a coordinate read from them is meaningless and the row
  ///     says so rather than leaving the caller to guess.</summary>
  private static bool IsMinimized(nint window) =>
    (FlaUI.Core.WindowsAPI.User32.GetWindowLong(window, GwlStyle) & WsMinimize) != 0;

  /// <summary>GWL_STYLE and WS_MINIMIZE: the window-style bits a minimized window carries.
  ///     </summary>
  private const int GwlStyle = -16;

  /// <summary>The WS_MINIMIZE style bit.</summary>
  private const int WsMinimize = 0x20000000;

  /// <summary>The name a caller gave without its extension, so 'notepad++' matches
  ///     'Notepad++' and 'chrome' matches 'chrome.exe'.</summary>
  private static string StripExe(string name) =>
    name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

  public JsonElement? CaptureApp(JsonElement? parameters)
  {
    int pid = RequestPid(parameters);
    bool includeScreenshot = RequestFlag(parameters, "include_screenshot");
    bool forceFull = parameters is { } pf && pf.TryGetProperty("snapshot_mode", out JsonElement modeEl)
        && modeEl.ValueKind == JsonValueKind.String && modeEl.GetString() == "force_full";
    bool rasterSample = RequestFlag(parameters, "raster_sample");
    bool sample = RequestFlag(parameters, "sample");

    int? requestedOffset = RequestInt(parameters, "offset");
    int? requestedLimit = RequestInt(parameters, "limit");

    if (RequestMonitor(parameters) is { } monitorIndex)
    {
      return CaptureMonitor(monitorIndex, includeScreenshot, forceFull, requestedOffset, requestedLimit, sample);
    }

    ReadAppRef(parameters, out string? reqName, out string? reqAumid, out int? reqWindowId);
    CaptureRequest request = new(pid, includeScreenshot, forceFull, reqName, reqAumid, reqWindowId,
        requestedOffset ?? 0, requestedLimit ?? UiaWalkWindow.DefaultLimit,
        Paged: requestedOffset is not null || requestedLimit is not null, rasterSample, sample);
    return CaptureResolved(request);
  }

  /// <summary>True when the request carries the named flag as JSON true.</summary>
  private static bool RequestFlag(JsonElement? parameters, string name) =>
      parameters is { } p && p.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.True;

  /// <summary>The optional monitor selector in app_ref: the display index, or null when the
  ///     ref names an app.</summary>
  private static int? RequestMonitor(JsonElement? parameters) =>
    parameters is { } p && p.TryGetProperty("app_ref", out JsonElement appRef)
      && appRef.ValueKind == JsonValueKind.Object
      && appRef.TryGetProperty("monitor", out JsonElement el)
      && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int index)
        ? index
        : null;

  /// <summary>Captures one display: its raster, and the element tree of every top-level
  ///     window that intersects it, walked as ONE index space so a control on the display is
  ///     addressed exactly as it is inside a single window. No window is brought forward and
  ///     no app is named: the capture reports which window holds focus instead. A sample
  ///     capture answers the full table without advancing the model-facing diff baseline or
  ///     element cache.</summary>
  internal JsonElement? CaptureMonitor(int index, bool includeScreenshot, bool forceFull,
      int? requestedOffset, int? requestedLimit, bool sample = false)
  {
    if (!MonitorFacts.TryResolve(index, out MonitorRow monitor, out string failure))
    {
      return JsonSerializer.SerializeToElement(new { error = new { code = "invalid_app", message = failure } });
    }

    UiaWalk? walk = WalkMonitor(monitor.Bounds);
    if (walk is null)
    {
      return JsonSerializer.SerializeToElement(new
      {
        error = new { code = "timeout", message = "the accessibility walk exceeded its deadline; nothing was observed - retry." },
      });
    }

    RememberElements(walk, sample);

    string stateId = NewStateId();
    JsonElement? screenshot = includeScreenshot ? CaptureScreenRaster(monitor.Bounds) : null;

    // Paging disables diffing for the same reason the window path does: a delta sliced to a
    // different page would name a base whose rows are not the ones this answer carries.
    bool paging = requestedOffset is not null || requestedLimit is not null;
    (string snapshotMode, string? baseStateId, List<object> rowsToSend) = DecideSnapshot(
        SurfaceId.OfMonitor(index), stateId, forceFull || paging || sample, walk, FingerprintsFor(walk),
        advanceBaseline: !sample);

    UiaWalkWindow window = UiaWalkWindow.Select(walk.Rows.Count, requestedOffset ?? 0,
        requestedLimit ?? UiaWalkWindow.DefaultLimit) with
    {
      Truncated = walk.Truncated,
    };
    List<object> paged = window.Shown == rowsToSend.Count
      ? rowsToSend
      : [.. rowsToSend.Skip(window.Offset).Take(window.Shown)];

    var envelope = new
    {
      state_id = stateId,
      snapshot_mode = snapshotMode,
      base_state_id = baseStateId,
      monitor = MonitorObject(monitor),
      focus = FocusObject(),
      elements = paged,
      element_offset = window.Offset,
      element_total = window.Total,
      element_truncated = window.Truncated,
      pointer = PointerBlockFor(stateId, sample),
      screenshot,
    };
    return JsonSerializer.SerializeToElement(envelope);
  }

  /// <summary>Every display, in the enumeration order its index names.</summary>
  public JsonElement? ListMonitors() =>
    JsonSerializer.SerializeToElement(new
    {
      monitors = MonitorFacts.Enumerate().Select(static m => new
      {
        index = m.Index,
        name = m.Name,
        primary = m.Primary,
        bounds = m.Bounds,
        scale = m.Scale,
      }).ToArray(),
    });

  /// <summary>The display as the wire states it: the index a target names, the device name,
  ///     whether it is primary, its bounds in physical pixels, and its DPI scale.</summary>
  private static JsonElement MonitorObject(MonitorRow monitor) =>
    JsonSerializer.SerializeToElement(new
    {
      index = monitor.Index,
      name = monitor.Name,
      primary = monitor.Primary,
      bounds = monitor.Bounds,
      scale = monitor.Scale,
    });

  /// <summary>The window that holds focus, or null when none does: what a monitor target's
  ///     input will reach, stated by the observation rather than left to be guessed.</summary>
  private static JsonElement? FocusObject() =>
    WindowFacts.ForegroundWindow() is { } focused
      ? JsonSerializer.SerializeToElement(new
      {
        pid = focused.Pid,
        window_id = (int)focused.Handle,
        title = focused.Title,
        exe = AppIdentity.Resolve(focused.Pid, ProcessPath(focused.Pid), _ => null).ExeName,
      })
      : null;

  /// <summary>Reads one optional non-negative integer parameter; absent or malformed
  ///     reads as null so the caller's default applies.</summary>
  private static int? RequestInt(JsonElement? parameters, string name) =>
    parameters is { } p && p.TryGetProperty(name, out JsonElement el)
      && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int value) && value >= 0
        ? value
        : null;

  /// <summary>Reads the optional app_ref selectors (name / aumid / window_id) into the
  ///     out parameters; absent selectors stay null.</summary>
  private static void ReadAppRef(JsonElement? parameters, out string? reqName, out string? reqAumid, out int? reqWindowId)
  {
    reqName = null;
    reqAumid = null;
    reqWindowId = null;
    if (parameters is not { } pr || !pr.TryGetProperty("app_ref", out JsonElement ar2) || ar2.ValueKind != JsonValueKind.Object)
    {
      return;
    }

    ReadAppRefName(ar2, out reqName, out reqAumid);
    ReadWindowId(ar2, out reqWindowId);
  }

  private static void ReadAppRefName(JsonElement appRef, out string? reqName, out string? reqAumid)
  {
    reqName = appRef.TryGetProperty("name", out JsonElement nm2) && nm2.ValueKind == JsonValueKind.String
      ? nm2.GetString()
      : null;
    reqAumid = appRef.TryGetProperty("aumid", out JsonElement am2) && am2.ValueKind == JsonValueKind.String
      ? am2.GetString()
      : null;
  }

  private static void ReadWindowId(JsonElement appRef, out int? reqWindowId)
  {
    reqWindowId = appRef.TryGetProperty("window_id", out JsonElement wd2) && wd2.ValueKind == JsonValueKind.Number && wd2.TryGetInt32(out int wid2)
      ? wid2
      : null;
  }

  /// <summary>The resolved capture path: app-ref resolution, the surface lifecycle
  ///     observation, the walk, and the envelope.</summary>
  /// <summary>One capture request: the resolved selectors, the flags, and the paging
  ///     window the caller asked for.</summary>
  private sealed record CaptureRequest(
      int Pid,
      bool IncludeScreenshot,
      bool ForceFull,
      string? Name,
      string? Aumid,
      int? WindowId,
      int Offset,
      int Limit,
      bool Paged,
      bool RasterSample,
      bool Sample);

  private JsonElement? CaptureResolved(CaptureRequest request)
  {
    bool resolved = TryResolveAppRef(request.Pid, request.Name, request.Aumid, request.WindowId,
        out AppRefResolution resolution2, out AppRefResolutionFailure? resolutionFailure);
    if (!resolved)
    {
      return ResolutionFailure(request.Pid, resolutionFailure!);
    }

    int resolvedPid = resolution2.Pid;
    nint target = resolution2.Window;

    string title = WindowTitle(target);
    NativeRect rect = WindowRect(target);
    SurfaceLifecycle lifecycle = ObserveSurface(resolvedPid, target, title);

    UiaWalk? walk = WalkElements(target);
    if (walk is null)
    {
      // F2 (fix round 5): a walk that hit its deadline fabricates nothing - the typed
      // retryable timeout answers, never a valid-looking empty full snapshot.
      return JsonSerializer.SerializeToElement(new
      {
        error = new { code = "timeout", message = "the accessibility walk exceeded its deadline; nothing was observed - retry." },
      });
    }

    RememberElements(walk, request.Sample);

    string stateId = NewStateId();
    WindowRaster? raster = CaptureRasterFor(request, target, rect);
    JsonElement? screenshot = request.IncludeScreenshot ? ScreenshotObject(raster) : null;
    JsonElement? rasterSample = request.RasterSample ? RasterSampleObject(raster) : null;

    // F9: serialize this walk's table, then diff against the last ACCEPTED one.
    List<string> fingerprints = FingerprintsFor(walk);

    // A page request always answers a FULL snapshot of that page. Diffing compares
    // against the last accepted table, which belongs to whichever page was shown before,
    // so a delta sliced to a different page would name a base_state_id whose rows are
    // not the ones this answer carries. Paging therefore disables diffing.
    bool paging = request.Paged;
    (string snapshotMode, string? baseStateId, List<object> rowsToSend) =
      DecideSnapshot(SurfaceId.OfWindow(target), stateId, request.ForceFull || paging || request.Sample, walk, fingerprints,
          advanceBaseline: !request.Sample);

    // The window is applied AFTER the snapshot decision: the diff is computed over the
    // whole tree so a page boundary never reads as a structural change, and only the
    // rows that travel are sliced.
    UiaWalkWindow window = UiaWalkWindow.Select(walk.Rows.Count, request.Offset, request.Limit) with
    {
      Truncated = walk.Truncated,
    };
    List<object> paged = window.Shown == rowsToSend.Count
      ? rowsToSend
      : [.. rowsToSend.Skip(window.Offset).Take(window.Shown)];

    var envelope = new
    {
      state_id = stateId,
      snapshot_mode = snapshotMode,
      base_state_id = baseStateId,
      app = AppObject(resolvedPid),
      window = WindowObject(target, title, rect, lifecycle),
      foreground = FocusObject(),
      elements = paged,
      element_offset = window.Offset,
      element_total = window.Total,
      element_truncated = window.Truncated,
      pointer = PointerBlockFor(stateId, request.Sample),
      screenshot,
      raster_sample = rasterSample,
    };
    return JsonSerializer.SerializeToElement(envelope);
  }

  /// <summary>Typed resolution failures answer app_not_found / ambiguous_app per spec 2.2.
  ///     M16: a vanished app's lifecycle is Closed (the tracker forgets the handle).</summary>
  private JsonElement? ResolutionFailure(int pid, AppRefResolutionFailure failure)
  {
    string code = failure.Kind == AppRefFailureKind.Ambiguous ? "ambiguous_app" : "app_not_found";
    lock (_gate)
    {
      _ = _surfaces.Observe(pid.ToString(System.Globalization.CultureInfo.InvariantCulture), 0,
        SurfaceKind.Window);
    }

    return JsonSerializer.SerializeToElement(new { error = new { code, message = failure.Message } });
  }

  private SurfaceLifecycle ObserveSurface(int resolvedPid, nint target, string title)
  {
    lock (_gate)
    {
      return _surfaces.Observe(
          resolvedPid.ToString(System.Globalization.CultureInfo.InvariantCulture), target,
          SurfaceClassifier.KindFor(WindowClassName(target), title));
    }
  }

  /// <summary>Stores the walk's elements as the cache index resolution reads. An ambient
  ///     sample leaves the cache as the last model-facing capture left it.</summary>
  private void RememberElements(UiaWalk walk, bool sample)
  {
    if (sample)
    {
      return;
    }

    lock (_gate)
    {
      _elementCache.Clear();
      _elementCache.AddRange(walk.Cache);
    }
  }

  /// <summary>How many elements the last model-facing capture cached for index
  ///     resolution; an ambient sample leaves the cache unchanged.</summary>
  internal int CachedElementCount
  {
    get
    {
      lock (_gate)
      {
        return _elementCache.Count;
      }
    }
  }

  public void OnOwnerLost(int ownerConnectionId)
  {
    lock (_gate)
    {
      _elementCache.Clear();
    }
  }

  // F9 (fix round 5): the per-window last-accepted walk table. Key = window handle;
  // value = (state id, element fingerprints in walk order). The HOST owns diffing:
  // first walk or disable_diffing => full; identical table => no_change; changed
  // subset => delta; structural change => full.
  private readonly Dictionary<SurfaceId, (string StateId, List<string> Fingerprints)> _lastAcceptedTables = [];

  /// <summary>The identity a diff baseline is kept under: one window handle, or one display.
  ///     A display has no handle, so the two are distinct members rather than one number
  ///     standing in for both.</summary>
  internal readonly record struct SurfaceId(nint Window, int Monitor)
  {
    /// <summary>One window of one app, by its handle.</summary>
    public static SurfaceId OfWindow(nint window) => new(window, -1);

    /// <summary>One display, by the index a target names it by.</summary>
    public static SurfaceId OfMonitor(int index) => new(0, index);
  }

  /// <summary>One fingerprint per row, in walk order: the table the diff compares.</summary>
  private static List<string> FingerprintsFor(UiaWalk walk) =>
    [.. walk.Rows.Select(row =>
    {
      using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(row));
      return Fingerprint(doc.RootElement);
    })];

  /// <summary>The element fingerprint compared across walks: identity (index+role+title)
  ///     plus the value cell - the table the brief's diff contract compares.</summary>
  private static string Fingerprint(JsonElement elementRow)
  {
    string title = StringCell(elementRow, "title");
    string value = StringCell(elementRow, "value");
    string role = StringCell(elementRow, "role");
    string index = elementRow.TryGetProperty("index", out JsonElement i) && i.ValueKind == JsonValueKind.Number ? i.GetRawText() : string.Empty;
    return index + "|" + role + "|" + title + "|" + value;
  }

  /// <summary>Reads one string property of the element row; absent or non-string
  ///     properties read as empty.</summary>
  private static string StringCell(JsonElement elementRow, string name)
  {
    return elementRow.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String
      ? el.GetString() ?? string.Empty
      : string.Empty;
  }

  /// <summary>The F9 snapshot decision over the per-window last-accepted table:
  ///     first walk or disable_diffing => full (baseline advances); identical table =>
  ///     no_change (baseline STAYS, no rows sent); same structure with changed values
  ///     => delta naming the changed rows (baseline advances); structural change =>
  ///     full (baseline advances). Serialized rows parse into fingerprints once here.</summary>
  private (string SnapshotMode, string? BaseStateId, List<object> RowsToSend) DecideSnapshot(
      SurfaceId surface, string stateId, bool forceFull, UiaWalk walk, List<string> fingerprints,
      bool advanceBaseline = true)
  {
    List<object> rows = [.. walk.Rows];
    lock (_gate)
    {
      bool havePrevious = _lastAcceptedTables.TryGetValue(surface, out (string StateId, List<string> Fingerprints) previous);
      if (!havePrevious || forceFull)
      {
        // First walk, client disable_diffing, or an ambient sample: a full snapshot;
        // the baseline advances only for a model-facing capture.
        if (advanceBaseline)
        {
          _lastAcceptedTables[surface] = (stateId, fingerprints);
        }

        return ("full", null, rows);
      }

      if (previous.Fingerprints.Count == fingerprints.Count
        && previous.Fingerprints.Zip(fingerprints, static (a, b) => a == b).All(static equal => equal))
      {
        // Identical table: no_change - the renderer's single-sentence page. No table
        // is sent; the baseline stays because the elements are the same.
        return ("no_change", previous.StateId, []);
      }

      bool sameStructure = previous.Fingerprints.Select(StructureKey)
          .SequenceEqual(fingerprints.Select(StructureKey));
      if (sameStructure)
      {
        // Changed subset: delta naming ONLY the changed rows (indices unchanged).
        List<object> changed = [];
        for (int i = 0; i < walk.Rows.Count; i++)
        {
          if (previous.Fingerprints[i] != fingerprints[i])
          {
            changed.Add(walk.Rows[i]);
          }
        }

        _lastAcceptedTables[surface] = (stateId, fingerprints);
        return ("delta", previous.StateId, changed);
      }

      // Structural change: a full snapshot IS the new baseline.
      _lastAcceptedTables[surface] = (stateId, fingerprints);
      return ("full", null, rows);
    }
  }

  /// <summary>The structure part of a fingerprint (index|role|title): identical
  ///     structure keys across walks mean indices stayed valid for a delta.</summary>
  private static string StructureKey(string fingerprint)
  {
    string[] parts = fingerprint.Split('|');
    return string.Join("|", parts.Take(3));
  }

  /// <summary>The app-ref resolution seam (fix round 5): production resolves over the
  ///     real window list; tests override to pin the resolution outcome so the walk's
  ///     deadline behavior is reachable without a live desktop.</summary>
  internal virtual bool TryResolveAppRef(int pid, string? name, string? aumid, int? windowId,
      out AppRefResolution resolution, out AppRefResolutionFailure? failure)
  {
    List<Candidate> candidates = [.. EnumerateTopLevelWindows().Select(
        w => new Candidate(w.Handle, w.Pid, w.Title, ResolveAumid(w.Pid)))];
    return AppRefResolver.TryResolve(
        candidates, pid, name, aumid, windowId, out resolution, out failure);
  }

  // ---- walk ----

  /// <summary>Walks one window's element tree. Null answers the retryable timeout:
  ///     the session's UIA transaction bound elapsed, or the window no longer resolves.
  ///     The bound is the automation's own (FlaUI's TransactionTimeout), not a harness
  ///     deadline - a walk that outlives it fails the same way a dead window does.</summary>
  internal virtual UiaWalk? WalkElements(nint window)
  {
    AutomationElement? root = _session.FromHandle(window);
    if (root is null)
    {
      return null;
    }

    try
    {
      return UiaWalk.Of(root);
    }
    catch (FlaUI.Core.Exceptions.FlaUIException)
    {
      return null;
    }
  }

  /// <summary>Walks the top-level windows that intersect one display, as one index space.
  ///     The desktop's own children are the top-level windows, so the display's tree is a
  ///     filter over them rather than a walk of the whole desktop: a window that is entirely
  ///     on another display is not part of this one. Null answers the retryable timeout, the
  ///     same way a dead window does.</summary>
  internal virtual UiaWalk? WalkMonitor(int[] bounds)
  {
    try
    {
      List<AutomationElement> roots = [.. _session.Automation.GetDesktop()
        .FindAllChildren()
        .Where(element => MonitorFacts.Intersects(BoundsOf(element), bounds))];
      return UiaWalk.OfRoots(roots);
    }
    catch (FlaUI.Core.Exceptions.FlaUIException)
    {
      return null;
    }
  }

  /// <summary>An element's screen rect as (x, y, width, height), or a zero rect when it
  ///     cannot be read: an element with no box intersects no display.</summary>
  private static int[] BoundsOf(AutomationElement element)
  {
    Rectangle box = element.BoundingRectangle;
    return [box.X, box.Y, box.Width, box.Height];
  }

  // ---- raster ----

  /// <summary>The window's raster when the request asked for pixels of any kind: the
  ///     screenshot and the raster sample are both read from it. Null when the request asked
  ///     for none, or when no raster could be captured.</summary>
  private WindowRaster? CaptureRasterFor(CaptureRequest request, nint target, NativeRect rect) =>
      request.IncludeScreenshot || request.RasterSample
          ? CaptureWindow(target, rect.Width, rect.Height)
          : null;

  /// <summary>Captures one window's raster through the capture seam. Virtual so the wire an
  ///     observation builds from a raster is asserted without a live desktop.</summary>
  internal virtual WindowRaster? CaptureWindow(nint window, int width, int height)
  {
    try
    {
      return WindowCapture.Capture(window, width, height);
    }
    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
    {
      return null; // raster unavailable; the observation carries no screenshot key
    }
  }

  /// <summary>The wire's screenshot object for a captured raster: the raster's own pixel
  ///     size, its blank verdict, and the PNG bytes - empty when the frame is blank, because
  ///     a blank frame carries nothing to look at. Null when no raster was captured.</summary>
  private static JsonElement? ScreenshotObject(WindowRaster? raster)
  {
    if (raster is null)
    {
      return null;
    }

    bool blank = WindowCapture.IsBlank(raster.Bgra, raster.Width * 4, raster.Height);
    using Bitmap bmp = WindowCapture.ToBitmap(raster);
    using MemoryStream ms = new();
    bmp.Save(ms, ImageFormat.Png);
    return JsonSerializer.SerializeToElement(new
    {
      data = blank ? string.Empty : Convert.ToBase64String(ms.ToArray()),
      width = raster.Width,
      height = raster.Height,
      blank,
    });
  }

  /// <summary>The wire's raster sample for a captured raster: the raster's pixel size, the
  ///     grid the colours were taken on, and one RGB triple per cell as base64. Null when no
  ///     raster was captured.</summary>
  private static JsonElement? RasterSampleObject(WindowRaster? raster)
  {
    if (raster is null)
    {
      return null;
    }

    (int columns, int rows, byte[] rgb) = WindowCapture.SampleRaster(raster);
    return JsonSerializer.SerializeToElement(new
    {
      width = raster.Width,
      height = raster.Height,
      columns,
      rows,
      data = Convert.ToBase64String(rgb),
    });
  }

  /// <summary>Captures one display's pixels from the screen. A display has no window to
  ///     render, so the raster is what is actually on screen - which is the point of observing
  ///     a monitor rather than an app. A blank raster is reported as blank rather than
  ///     delivered as an image with nothing in it.</summary>
  private static JsonElement? CaptureScreenRaster(int[] bounds)
  {
    if (bounds.Length < 4 || bounds[2] <= 0 || bounds[3] <= 0)
    {
      return null;
    }

    try
    {
      using Bitmap bmp = new(bounds[2], bounds[3], PixelFormat.Format32bppArgb);
      using (Graphics graphics = Graphics.FromImage(bmp))
      {
        graphics.CopyFromScreen(bounds[0], bounds[1], 0, 0,
            new Size(bounds[2], bounds[3]), CopyPixelOperation.SourceCopy);
      }

      byte[] pixels = new byte[bounds[2] * bounds[3] * 4];
      BitmapData data = bmp.LockBits(new Rectangle(0, 0, bounds[2], bounds[3]), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
      try
      {
        Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
      }
      finally
      {
        bmp.UnlockBits(data);
      }

      bool blank = WindowCapture.IsBlank(pixels, bounds[2] * 4, bounds[3]);
      using MemoryStream ms = new();
      bmp.Save(ms, ImageFormat.Png);
      return JsonSerializer.SerializeToElement(new
      {
        data = blank ? string.Empty : Convert.ToBase64String(ms.ToArray()),
        width = bounds[2],
        height = bounds[3],
        blank,
      });
    }
    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
    {
      return null; // raster unavailable; the observation carries no screenshot key
    }
  }

  // ---- app identity ----

  private static JsonElement AppObject(int pid)
  {
    AppIdentity identity = IdentityFor(pid);
    return JsonSerializer.SerializeToElement(new
    {
      pid,
      name = identity.ExeName,
      exe = identity.ExePath,
      aumid = identity.Aumid ?? string.Empty,
    });
  }

  private static string? ResolveAumid(int pid)
  {
    try
    {
      using System.Diagnostics.Process process = System.Diagnostics.Process.GetProcessById(pid);
      return IdentityFor(pid).Aumid;
    }
#pragma warning disable CA1031 // Named decision: AUMID is best-effort; failure degrades to null.
    catch
    {
      return null;
    }
#pragma warning restore CA1031
  }

  private static AppIdentity IdentityFor(int pid)
  {
    string path = ProcessPath(pid);
    return AppIdentity.Resolve(pid, path, _ => null);
  }

  private static string ProcessPath(int pid)
  {
    try
    {
      using System.Diagnostics.Process process = System.Diagnostics.Process.GetProcessById(pid);
      return process.MainModule?.FileName ?? string.Empty;
    }
    catch (Exception ex) when (ex is ArgumentException or System.ComponentModel.Win32Exception or InvalidOperationException)
    {
      return string.Empty;
    }
  }

  private static JsonElement WindowObject(nint handle, string title, NativeRect rect, SurfaceLifecycle lifecycle) =>
    JsonSerializer.SerializeToElement(new
    {
      title,
      window_id = (int)handle,
      bounds = new[] { rect._left, rect._top, rect.Width, rect.Height },
      surface_kind = SurfaceClassifier.KindFor(WindowClassName(handle), title) switch
      {
        SurfaceKind.Dialog => "attached_dialog",
        SurfaceKind.OpenPanel => "open_panel",
        SurfaceKind.SavePanel => "save_panel",
        SurfaceKind.Window => "window",
        _ => "window",
      },
      surface_lifecycle = lifecycle switch
      {
        SurfaceLifecycle.Replaced => "replaced",
        SurfaceLifecycle.Closed => "closed",
        SurfaceLifecycle.Stable => "stable",
        _ => "stable",
      },
    });

  /// <summary>The pointer block for one capture: an ambient sample reports none, so it
  ///     neither drains the trail nor stamps the state id.</summary>
  private JsonElement? PointerBlockFor(string stateId, bool sample) =>
      sample ? null : PointerObject(stateId);

  /// <summary>The pointer block this observation reports: the cursor's screen position and
  ///     the events dispatched since the previous observation, newest last. Draining CLEARS
  ///     the trail, so the numbers an overlay draws always correspond to the `at` lines in
  ///     this same result.</summary>
  /// <param name="stateId">The state id this observation carries; it becomes the state the
  ///     next dispatched event is recorded against.</param>
  private JsonElement PointerObject(string stateId)
  {
    (int? cursorX, int? cursorY, IReadOnlyList<PointerEventRecord> events) = _pointer.Drain();
    _pointer.NoteState(stateId);
    return JsonSerializer.SerializeToElement(new
    {
      cursor_x = cursorX,
      cursor_y = cursorY,
      events = events.Select(e => new
      {
        kind = e.Kind,
        x = e.X,
        y = e.Y,
        to_x = e.ToX,
        to_y = e.ToY,
        button = e.Button,
        direction = e.Direction,
        state_id = e.StateId,
      }),
    });
  }

  /// <summary>The cursor's screen position, or null when it cannot be read.</summary>
  private static (int X, int Y)? ReadCursor() =>
    GetCursorPos(out NativePoint point) ? (point._x, point._y) : null;

  private static string NewStateId() => "s-" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
      .ToString(System.Globalization.CultureInfo.InvariantCulture);

  // ---- win32 ----

  private static int RequestPid(JsonElement? parameters) =>
    parameters is { } p && p.TryGetProperty("app_ref", out JsonElement appRef) && appRef.ValueKind == JsonValueKind.Object
      && appRef.TryGetProperty("pid", out JsonElement pidEl) && pidEl.ValueKind == JsonValueKind.Number
      && pidEl.TryGetInt32(out int pid) ? pid : -1;

  internal sealed record Win32Window(nint Handle, int Pid, string Title, NativeRect Rect);

  private static List<Win32Window> EnumerateTopLevelWindows()
  {
    List<Win32Window> windows = [];
    bool Handler(nint hwnd, nint lParam)
    {
      _ = lParam;
      // A failing window (dead mid-enum, hung, protected) is SKIPPED: an exception in the
      // native callback would silently abort the whole enumeration.
      try
      {
        // Owned windows are enumerated, not dropped: a browser's file picker is a #32770
        // window owned by a helper process of the same browser, so dropping owned windows
        // made the dialog invisible to the file-dialog search while it was on screen. An
        // owned window is still a window this app shows, which is what the caller asked.
        if (!IsWindowVisible(hwnd))
        {
          return true;
        }

        _ = GetWindowThreadProcessId(hwnd, out int pid);
        windows.Add(new Win32Window(hwnd, pid, WindowTitle(hwnd), WindowRect(hwnd)));
      }
#pragma warning disable CA1031 // Named decision: one dead window must not abort the enumeration.
      catch (Exception)
      {
        // skip the failing window and continue
      }
#pragma warning restore CA1031

      return true;
    }

    _ = EnumWindows(Handler, 0);
    return windows;
  }

  private static string WindowTitle(nint hwnd)
  {
    int length = GetWindowTextLength(hwnd);
    if (length == 0)
    {
      return string.Empty;
    }

    StringBuilder sb = new(length + 1);
    _ = GetWindowText(hwnd, sb, sb.Capacity);
    return sb.ToString();
  }

  private static NativeRect WindowRect(nint hwnd)
  {
    _ = GetWindowRect(hwnd, out NativeRect rect);
    return rect;
  }

  private static string WindowClassName(nint hwnd)
  {
    StringBuilder sb = new(256);
    _ = GetClassName(hwnd, sb, sb.Capacity);
    return sb.ToString();
  }

  /// <summary>The cursor's screen point as GetCursorPos reports it.</summary>
  [StructLayout(LayoutKind.Sequential)]
  internal struct NativePoint
  {
    public int _x;
    public int _y;
  }

  [StructLayout(LayoutKind.Sequential)]
  internal struct NativeRect
  {
    public int _left;
    public int _top;
    public int _right;
    public int _bottom;
    public readonly int Width => _right - _left;
    public readonly int Height => _bottom - _top;
  }

  private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

  [LibraryImport("user32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool EnumWindows(EnumWindowsProc handler, nint lParam);

  [LibraryImport("user32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool IsWindowVisible(nint hwnd);

  [LibraryImport("user32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool GetWindowRect(nint hwnd, out NativeRect rect);

  [LibraryImport("user32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static partial nint GetWindow(nint hwnd, uint relationship);

  [LibraryImport("user32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static partial uint GetWindowThreadProcessId(nint hwnd, out int pid);

  [LibraryImport("user32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool GetCursorPos(out NativePoint point);

#pragma warning disable SYSLIB1054, CA1838 // Named decision (T12-13 precedent): LibraryImport cannot marshal StringBuilder; DllImport with CharSet.Unicode plus a char buffer marshals identically here.
  [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static extern int GetWindowText(nint hwnd, [Out] StringBuilder text, int maxCount);
#pragma warning restore SYSLIB1054

  [LibraryImport("user32.dll", EntryPoint = "GetWindowTextLengthW"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static partial int GetWindowTextLength(nint hwnd);

#pragma warning disable SYSLIB1054, CA1838 // Named decision (T12-13 precedent): LibraryImport cannot marshal StringBuilder; DllImport with CharSet.Unicode plus a char buffer marshals identically here.
  [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static extern int GetClassName(nint hwnd, [Out] StringBuilder text, int maxCount);
#pragma warning restore SYSLIB1054
}
