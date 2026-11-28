#pragma warning disable CA1034 // Named decision: the command and outcome switches ARE the seam's contract (the spec's closed method set); public nested cases keep the case names as declared, namespace-qualified at use sites.
#pragma warning disable CA1819 // Bounds is a wire row cell (int[4] x,y,w,h), copied verbatim into tree rendering; a defensive copy per read would allocate per rendered element.
namespace eThangAgent.ToolDomain;

/// <summary>Wire-faithful Computer Use records (spec 1.2): the commands the tool
///     builds from strictly parsed input, the outcomes the ACL returns, and the
///     element/frame rows the observation ledger carries. Field names mirror the
///     model-facing keys so the mapping stays mechanical.
///     <para>Validation rules are construction gates — an invalid app reference or
///     target is a programmer error and throws <see cref="ArgumentException"/>;
///     user input never reaches these records unparsed.</para></summary>
public abstract record ComputerCommand
{
  /// <summary>Lists running applications.</summary>
  public sealed record ListApps() : ComputerCommand;

  /// <summary>Lists an application's windows.</summary>
  public sealed record ListWindows(ComputerAppRef App) : ComputerCommand;

  /// <summary>Observes one window: one page of the element tree, optional screenshot.
  ///     <para><see cref="Offset"/> is the first element index the page carries and
  ///     <see cref="Limit"/> how many it carries; a limit of 0 means the default page
  ///     size. Paging exists so a tree larger than one answer is reachable rather than
  ///     cut at a fixed ceiling.</para>
  ///     <para><see cref="Region"/> zooms the delivered screenshot: the raster is cropped
  ///     to that rect and resampled to fill the delivery ceiling, so a region whose text
  ///     was too small to read at whole-window scale arrives legible. The rect is in the
  ///     DELIVERED raster's pixels - the same space a coordinate target uses - and a null
  ///     region delivers the whole window.</para></summary>
  public sealed record Observe(ComputerAppRef App, bool IncludeScreenshot, bool DisableDiffing,
      int Offset = 0, int Limit = 0, VisionRect? Region = null) : ComputerCommand;

  /// <summary>Clicks a target. Every input command names the app it acts on, and the
  ///     broker brings that window forward before dispatching: injection reaches whatever
  ///     window holds focus, so focusing the target is the tool's job rather than a
  ///     per-call argument the caller has to remember.</summary>
  public sealed record Click(ComputerTarget Target, ComputerAppRef? App, string MouseButton = "left",
      int ClickCount = 1, string Modifiers = "", string Strategy = "auto", string ReturnState = "none") : ComputerCommand;

  /// <summary>Drags from one target to another.</summary>
  public sealed record Drag(ComputerTarget From, ComputerTarget To, ComputerAppRef? App,
      string Modifiers = "", string ReturnState = "none") : ComputerCommand;

  /// <summary>Scrolls at a target.</summary>
  public sealed record Scroll(ComputerTarget Target, string ScrollDirection, int ScrollAmount, ComputerAppRef? App,
      string Strategy = "auto", string ReturnState = "none") : ComputerCommand;

  /// <summary>Types text, optionally into a focused element target.</summary>
  public sealed record TypeText(string Text, ComputerTarget? Target, ComputerAppRef? App,
      string Strategy = "auto", string ReturnState = "none") : ComputerCommand;

  /// <summary>Sets an element's value directly over UIA.</summary>
  public sealed record SetValue(ComputerTarget Target, string Value, ComputerAppRef? App,
      string Strategy = "auto", string ReturnState = "none") : ComputerCommand;

  /// <summary>Selects one option in a combo box, a list, or an option group, addressed by
  ///     the option's name. Resolution is the accessibility pattern's: a target that is
  ///     itself a selectable item is selected, and a target that opens a popup has the
  ///     matching option selected inside it.</summary>
  public sealed record SelectOption(ComputerTarget Target, string Value, ComputerAppRef? App,
      string ReturnState = "none") : ComputerCommand;

  /// <summary>Drives a native file dialog in one call: writes the absolute path into its
  ///     file-name field, verifies the read-back, invokes its Open or Save button through the
  ///     accessibility pattern, and waits for the dialog to close. The button is never clicked
  ///     by coordinate, because a coordinate on it lands on the type-ahead popup above it.
  ///     </summary>
  public sealed record FileDialog(string Path, string DialogButton, ComputerAppRef? App,
      string ReturnState = "none") : ComputerCommand;

  /// <summary>Fills a form in one call: every field in the order given, then one scan of
  ///     the window for the editable controls still empty. A failing field is recorded and the
  ///     remaining fields still run; the form is never submitted and no button the caller did
  ///     not name is pressed.</summary>
  public sealed record FillForm(IReadOnlyList<ComputerFormField> Fields, ComputerAppRef? App,
      string ReturnState = "none") : ComputerCommand;

  /// <summary>Selects text inside an editable element.</summary>
  public sealed record SelectText(ComputerTarget Target, string Text, string? Prefix, string? Suffix,
      string SelectionType, ComputerAppRef? App, string ReturnState = "none") : ComputerCommand;

  /// <summary>Presses a key chord; repeat and hold drive hold_key semantics. The
  ///     two nullable members precede the optional strings because C# requires
  ///     required-before-optional (brief name ruling: keep names, reorder).</summary>
  public sealed record Key(string Text, int? Repeat, double? HoldSeconds, ComputerAppRef? App,
      string Strategy = "auto", string ReturnState = "none") : ComputerCommand;

  /// <summary>Pastes via a broker-owned atomic clipboard borrow.</summary>
  public sealed record Paste(string Text, ComputerTarget? Target, ComputerAppRef? App,
      string Format = "text", string ReturnState = "none") : ComputerCommand;

  /// <summary>Invokes a named action advertised on an element; membership is checked
  ///     at execution time by the ACL/broker, not here.</summary>
  public sealed record PerformAction(ComputerTarget Target, string Action, ComputerAppRef? App,
      string ReturnState = "none") : ComputerCommand;

  /// <summary>Locates a template image inside the window's current raster: the
  ///     primitive that makes a canvas addressable. MinScore is the match threshold
  ///     in 0..1.</summary>
  public sealed record LocateImage(ComputerAppRef App, string TemplatePath, double MinScore) : ComputerCommand;

  /// <summary>Reads the text in the window's current raster, optionally restricted to one
  ///     region. Reported bounds are in the delivered raster's pixel space.</summary>
  public sealed record ReadText(ComputerAppRef App, VisionRect? Region) : ComputerCommand;

  /// <summary>Stops computer control and releases the controller lease.</summary>
#pragma warning disable CA1716 // Named decision: 'Stop' is the model-facing action name (the spec's closed action set); the VB-only collision is accepted to keep the wire name.
  public sealed record Stop(string? Reason) : ComputerCommand;
#pragma warning restore CA1716
}

/// <summary>Application reference: exactly one of Name, Pid, or Aumid selects the
///     app; WindowId optionally narrows to one window. Construction enforces
///     exactly-one (ArgumentException otherwise); callers go through the
///     By-name/pid/aumid factories.</summary>
public sealed record ComputerAppRef
{
  public ComputerAppRef(string? name, int? pid, string? aumid, int? windowId)
  {
    ValidateSelectorCount(name, pid, aumid);
    ValidateName(name);
    ValidateAumid(aumid);
    ValidatePid(pid);
    ValidateWindowId(windowId);
    Name = name;
    Pid = pid;
    Aumid = aumid;
    WindowId = windowId;
  }

  private static void ValidateSelectorCount(string? name, int? pid, string? aumid)
  {
    int given = (name is not null ? 1 : 0) + (pid is not null ? 1 : 0) + (aumid is not null ? 1 : 0);
    if (given != 1)
    {
      throw new ArgumentException($"Exactly one of name, pid, or aumid must be given; got {given}.", nameof(name));
    }
  }

  private static void ValidateName(string? name)
  {
    if (name is not (null or { Length: > 0 }))
    {
      throw new ArgumentException("App name must be non-empty when given.", nameof(name));
    }
  }

  private static void ValidateAumid(string? aumid)
  {
    if (aumid is not (null or { Length: > 0 }))
    {
      throw new ArgumentException("App AUMID must be non-empty when given.", nameof(aumid));
    }
  }

  private static void ValidatePid(int? pid)
  {
    if (pid is not (null or > 0))
    {
      throw new ArgumentException("App pid must be positive when given.", nameof(pid));
    }
  }

  private static void ValidateWindowId(int? windowId)
  {
    if (windowId is not (null or > 0))
    {
      throw new ArgumentException("Window id must be positive when given.", nameof(windowId));
    }
  }

  /// <summary>Reference by exact application name.</summary>
  public static ComputerAppRef ByName(string name, int? WindowId = null) => new(name, null, null, WindowId);

  /// <summary>Reference by process id.</summary>
  public static ComputerAppRef ByPid(int pid, int? WindowId = null) => new(null, pid, null, WindowId);

  /// <summary>Reference by AUMID.</summary>
  public static ComputerAppRef ByAumid(string aumid, int? WindowId = null) => new(null, null, aumid, WindowId);

  public string? Name { get; }
  public int? Pid { get; }
  public string? Aumid { get; }
  public int? WindowId { get; }
}

/// <summary>Interaction target: an element index from the latest observation of the
///     referenced app, an element named by role and name, an element named by its handle, or
///     a pixel coordinate inside a registered frame (resolved by the ACL's frame registry).
///     Indexes and coordinates are non-negative; violations throw ArgumentException.
///     ElementIndex, Role/Name, Handle, and X/Y are mutually exclusive — a construction-gate
///     discriminated union like <see cref="ComputerAppRef"/>.
///     <para>A selector names the control rather than its position, so it survives the tree
///     being renumbered between observations. Resolution happens in the ACL against the
///     latest observation, so the broker still receives an element index.</para>
///     <para>A handle names the control by its UIA runtime id, which holds for the life of
///     the owning window: it resolves to the element's CURRENT index, so a click by handle
///     needs no fresh observation.</para></summary>
public sealed record ComputerTarget
{
  private ComputerTarget(int? elementIndex, string? role, string? name, int? x, int? y, string? handle)
  {
    ElementIndex = elementIndex;
    Role = role;
    Name = name;
    X = x;
    Y = y;
    Handle = handle;
  }

  /// <summary>Element target by observation index.</summary>
  public static ComputerTarget Element(int index)
  {
    ArgumentOutOfRangeException.ThrowIfNegative(index);

    return new ComputerTarget(index, null, null, null, null, null);
  }

  /// <summary>Element target by role and name: at least one of the two must be given, and
  ///     an empty string is no selector at all.</summary>
  public static ComputerTarget Selector(string? role, string? name)
  {
    string? givenRole = NonEmpty(role, nameof(role));
    string? givenName = NonEmpty(name, nameof(name));
    return givenRole is null && givenName is null
      ? throw new ArgumentException("An element selector needs a non-empty role, a non-empty name, or both.", nameof(role))
      : new ComputerTarget(null, givenRole, givenName, null, null, null);
  }

  /// <summary>Element target by handle: the runtime-id token an observe row renders as
  ///     #&lt;handle&gt;. A handle names the control for the life of its owning window, so it
  ///     resolves to that element's CURRENT index and needs no re-observation.</summary>
  public static ComputerTarget ByHandle(string handle)
  {
    ArgumentException.ThrowIfNullOrEmpty(handle);

    return new ComputerTarget(null, null, null, null, null, handle);
  }

  /// <summary>Coordinate target inside a registered frame.</summary>
  public static ComputerTarget Coordinate(int x, int y)
  {
    ArgumentOutOfRangeException.ThrowIfNegative(x);

    ArgumentOutOfRangeException.ThrowIfNegative(y);

    return new ComputerTarget(null, null, null, x, y, null);
  }

  /// <summary>The selector member as given, or null when absent; an empty string is a
  ///     caller error rather than an absent selector.</summary>
  private static string? NonEmpty(string? value, string parameterName) => value switch
  {
    null => null,
    { Length: > 0 } => value,
    _ => throw new ArgumentException("An element selector member must be non-empty when given.", parameterName),
  };

  public int? ElementIndex { get; }
  public string? Role { get; }
  public string? Name { get; }
  public int? X { get; }
  public int? Y { get; }
  public string? Handle { get; }
}

/// <summary>One field of a fill_form call: the control it addresses, the action to take on
///     it, and the value that action carries. The action is one of type, set_value,
///     select_option, check, uncheck; a construction gate rejects anything else, because the
///     parser is the only place a caller's spelling becomes an action.</summary>
public sealed record ComputerFormField
{
  /// <summary>The actions a field may carry, in the order the contract lists them.</summary>
  public static readonly string[] Actions = ["type", "set_value", "select_option", "check", "uncheck"];

  public ComputerFormField(ComputerTarget target, string action, string? value)
  {
    ArgumentNullException.ThrowIfNull(target);
    ArgumentException.ThrowIfNullOrEmpty(action);
    if (Array.IndexOf(Actions, action) < 0)
    {
      throw new ArgumentException($"A fill_form field action is one of {string.Join(", ", Actions)}; got '{action}'.", nameof(action));
    }

    Target = target;
    Action = action;
    Value = value;
  }

  /// <summary>The control this field addresses.</summary>
  public ComputerTarget Target { get; }

  /// <summary>The action to take on it.</summary>
  public string Action { get; }

  /// <summary>The value the action carries; null when the field carried none.</summary>
  public string? Value { get; }

  /// <summary>The control this field addresses, rendered the way a caller can read it back:
  ///     the element index plus whichever selector named it. A record dump of the target's
  ///     members is not a label - it repeats every unset field and buries the one fact the
  ///     line exists to carry.</summary>
  public string Label => Describe(Target);

  /// <summary>The target as one readable phrase, by the form it names: 'element 7',
  ///     'element by handle 2a.d0a74', 'element by role 'Edit' and name 'First Name'', or
  ///     'coordinate (120, 40)'.</summary>
  private static string Describe(ComputerTarget target) => target switch
  {
    { ElementIndex: int index } => $"element {index}",
    { Handle: { Length: > 0 } handle } => $"element by handle {handle}",
    { Role: not null } or { Name: not null } => $"element by role '{target.Role ?? "any"}' and name '{target.Name ?? "any"}'",
    { X: int x, Y: int y } => $"coordinate ({x}, {y})",
    _ => "(no target)",
  };

  /// <summary>True when this field's action reaches the keyboard: 'type' is the one field
  ///     action that injects input, so it is the one that needs the window in front.</summary>
  public bool ReachesKeyboard => Action == "type";
}

/// <summary>An element's scroll state: how far down it is scrolled and how much of its
///     content is visible, as percentages, plus whether the horizontal axis scrolls and how
///     far across it is. Every percentage is on UIA's own 0..100 scale.</summary>
public sealed record ComputerElementScroll(
    double VerticalPercent,
    double ViewPercent,
    bool HorizontallyScrollable,
    double HorizontalPercent);

/// <summary>One observed accessibility element: a sparse index addressing the
///     app's latest observation, the element's role and kind, title/value,
///     bounds [x, y, width, height], state flags, the actions it advertises
///     (ubiquitous default presses filtered by the renderer), and sampled
///     container counts. Mirrors the capture_app element table field-for-field.
///     </summary>
public sealed record ComputerElement(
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
  /// <summary>The element's scroll state, or null when it does not scroll.</summary>
  public ComputerElementScroll? Scroll { get; init; }

  /// <summary>The element's handle: its UIA runtime id rendered as lowercase hex joined by
  ///     '.', or null when the broker could not read one. The handle names the control for
  ///     the life of its owning window, so a target that carries it survives re-observation
  ///     while an index does not.</summary>
  public string? Handle { get; init; }
}

/// <summary>Reference to a registered screenshot frame: the delivered raster's
///     id and pixel size. Coordinate targets resolve through the registry.
///     </summary>
public sealed record ComputerFrameRef(string FrameId, int Width, int Height);

/// <summary>The outcome of one IComputerAccess call: an observation, an action
///     receipt, or a typed failure carried as a value — the seam returns errors,
///     it never throws domain errors.</summary>
public abstract record ComputerOutcome
{
  /// <summary>An observe result: the rendered tree text, the ledger state id, the
  ///     full element table, an optional frame reference for coordinate targets,
  ///     an optional withheld-screenshot reason (the ACL already rendered it into
  ///     the tree text), and an optional screenshot re-encoded for the model.
  ///     </summary>
  public sealed record Observation(
      string TreeText,
      string StateId,
      IReadOnlyList<ComputerElement> Elements,
      ComputerFrameRef? Frame,
      string? WithheldReason,
      ToolResultImage? Screenshot) : ComputerOutcome
  {
    /// <summary>The paging window this observation carries: which slice of the element
    ///     table travelled, and how much exists beyond it. Null for results that carry no
    ///     element table (an app or window listing).</summary>
    public ComputerElementWindow? ElementWindow { get; init; }
  }

  /// <summary>An action result: whether the action was actually sent, the dispatch
  ///     status (accepted | possibly_sent — delivery-state honesty), an optional
  ///     effect-evidence marker, and an optional post-action tree when the command
  ///     requested state.</summary>
  public sealed record Receipt(
      bool ActionSent,
      string DispatchStatus,
      string? EffectEvidence,
      string? TreeText) : ComputerOutcome
  {
    /// <summary>What the control read after the action, when the broker read it back. Null
    ///     for an action that observes nothing.</summary>
    public string? Reads { get; init; }

    /// <summary>The action's own account of what it did, when one action did several things
    ///     worth naming - a file dialog's found dialog, verified path, invoked button, and
    ///     replacing window. Null for an action that needs no such line.</summary>
    public string? Detail { get; init; }
  }

  /// <summary>A vision result: the matches a locate_image found, or the words a
  ///     read_text read. Both carry raster-pixel bounds, so the model can turn a
  ///     finding into a coordinate target directly.</summary>
  public sealed record VisionResult(IReadOnlyList<VisionMatch> Matches, IReadOnlyList<VisionWord> Words,
      int RasterWidth, int RasterHeight) : ComputerOutcome;

  /// <summary>A typed failure value: one of the ComputerErrorCodes surface codes
  ///     plus a human-readable message. The tool renders the standard
  ///     'Error [Code]: message' block plus the retry hint line.</summary>
  public sealed record Failure(string Code, string Message) : ComputerOutcome;
}

/// <summary>Which slice of an observation's element table the model was shown, and how
///     much exists beyond it. The model reads this to decide whether it has seen the
///     whole tree or must page for the rest.</summary>
public sealed record ComputerElementWindow(int Offset, int Total, bool Truncated)
{
  /// <summary>How many elements this observation carried.</summary>
  public int Shown { get; init; }

  /// <summary>True when elements exist before this window.</summary>
  public bool HasPrevious => Offset > 0;

  /// <summary>True when elements exist after this window.</summary>
  public bool HasMore => Offset + Shown < Total;

  /// <summary>The offset a follow-up observation starts at, or null when nothing remains.</summary>
  public int? NextOffset => HasMore ? Offset + Shown : null;
}
