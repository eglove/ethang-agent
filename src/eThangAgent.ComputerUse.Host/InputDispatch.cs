using System.Runtime.InteropServices;
using System.Text.Json;
using FlaUI.Core.WindowsAPI;

namespace eThangAgent.ComputerUse.Host;

/// <summary>The physical input dispatcher (fix round C1/I2/I4/M6, retargeted in fix
///     round 5): every accepted receipt follows a real dispatch through the send hooks -
///     production wires NativeInput's real SendInput; tests wire recording doubles (the
///     same seam pattern as IClipboardAccess, controller ruling accepted). The
///     strategy=event gate reads the real foreground window (the READ is injectable so
///     tests drive it) and refuses with foreground_required BEFORE anything is
///     dispatched. A3: the dispatcher carries the hold bookkeeping and
///     synthetic-modifier state and is cancelled by the broker on lease-owner loss. M6:
///     a failed send maps to the honest internal error with action_sent=false. Fix
///     round 5 (F1/F3/F6/F7): click and scroll ACT AT THEIR TARGET - a coordinate
///     target dispatches a positioned send (move/wheel/button rows at the resolved
///     screen point) and an element target routes through the
///     <see cref="IElementActionSink"/> (UIA invoke/scroll/focus); paste gates on the
///     foreground window like click; type_text with an element target focuses it first.</summary>
/// <summary>The five physical-input send hooks: chord, text, drag, positioned button,
///     and positioned wheel. ALL FIVE are nullable because the resolution contract
///     (PipeServer.RequireCompleteHookSet) must be able to carry a PARTIAL set to
///     reject it - every absent hook resolves the documented fallback (no-op button,
///     NativeInput chord/text/drag/wheel). Parameter object for the send-hook wiring
///     (S107: constructor parameter count).</summary>
public sealed record InputHooks(
  Func<KeyChord, bool>? SendChord = null,
  Func<string, bool>? SendText = null,
  Func<string, int, int, int, int, bool>? SendDrag = null,
  Func<string, int, int, bool>? SendMouseButtonAt = null,
  Func<string, int, int, int, bool>? SendWheelAt = null);

/// <summary>The dispatcher's collaborating services: the foreground-window read, the
///     send hooks, and the two mode flags (double-backed wire-test surface, targeted
///     delivery). Parameter object for <see cref="InputDispatch"/>'s primary
///     constructor (S107: constructor parameter count).</summary>
public sealed record InputDispatchServices(Func<int> ForegroundPid, InputHooks Hooks, bool DoubleBacked = false, bool Targeted = false, Func<WindowTarget, BrokerResponse?>? BringForward = null, Action<PointerEventRecord>? PointerTrail = null, Func<int, ForegroundIdentity?>? ForegroundIdentity = null, Action<int>? Pause = null, Func<nint>? ForegroundWindow = null, Func<int, nint>? WindowForPid = null, Func<JsonElement?, WindowTarget?>? TargetWindow = null);

public sealed partial class InputDispatch(InputDispatchServices services)
{
  private readonly List<HoldRecord> _activeHolds = [];
  private readonly Lock _holdGate = new();
  private KeyModifiers _syntheticModifiers = KeyModifiers.None;
  private int _dispatchCount;

  /// <summary>The hold bookkeeping record: chord, start, and the key-up deadline.</summary>
  private sealed record HoldRecord(KeyChord Chord, DateTimeOffset StartedAt, TimeSpan Duration);
  private readonly Func<int> _foregroundPid = services.ForegroundPid;
  private readonly Func<int, ForegroundIdentity?>? _foregroundIdentity = services.ForegroundIdentity ?? ForegroundIdentityRead.Read;
  private readonly Action<PointerEventRecord>? _pointerTrail = services.PointerTrail;
  private readonly Action<int> _pause = services.Pause ?? Thread.Sleep;
  private readonly Func<nint> _foregroundWindow = services.ForegroundWindow ?? ForegroundWindowHandle;
  private readonly Func<int, nint> _windowForPid = services.WindowForPid ?? ForegroundWindowForPid;
  private readonly Func<JsonElement?, WindowTarget?> _targetWindow = services.TargetWindow ?? TargetWindowResolver.Of;
  private Func<KeyChord, bool> ChordTarget { get; } = services.Hooks.SendChord ?? NativeInput.SendChord;
  private Func<string, bool> TextTarget { get; } = services.Hooks.SendText ?? NativeInput.SendText;
  private Func<string, int, int, bool> ButtonAtTarget { get; } = services.Hooks.SendMouseButtonAt ?? NoButtonAt;
  private Func<string, int, int, int, bool> WheelAtTarget { get; } = services.Hooks.SendWheelAt ?? NativeInput.SendWheelAt;
  private Func<string, int, int, int, int, bool> DragTarget { get; } = services.Hooks.SendDrag ?? NativeInput.SendDrag;
  private int _dragCalls;
  private (int X, int Y) _lastDragFrom;
  private (int X, int Y) _lastDragTo;
  private int _clickCalls;
  private int _scrollCalls;

  /// <summary>True when this instance was resolved from injected send hooks (the
  ///     double-backed wire-test surface); false means the REAL production dispatcher
  ///     (Create). Final-review NEW-1: the resolution must be observable so a test
  ///     factory can prove it never silently got the real SendInput path.</summary>
  public bool IsDoubleBacked { get; } = services.DoubleBacked;

  /// <summary>Targeted delivery mode (--input-targeted): every dispatch that would reach
  ///     a delivery hook gates on the target pid regardless of strategy, so injected
  ///     input can never land outside the verified foreground target.</summary>
  public bool Targeted { get; } = services.Targeted;

  /// <summary>Resolution-probe surface (re-review wave): the resolved hooks, exposed
  ///     read-only so tests can pin WHICH target each hook carries (real NativeInput
  ///     method groups vs doubles) by delegate equality - never by dispatching.</summary>
  public Func<KeyChord, bool> ChordHook => ChordTarget;

  /// <summary>The resolved text hook (see <see cref="ChordHook"/>).</summary>
  public Func<string, bool> TextHook => TextTarget;

  /// <summary>The resolved drag hook (see <see cref="ChordHook"/>).</summary>
  public Func<string, int, int, int, int, bool> DragHook => DragTarget;

  /// <summary>The resolved positioned-button hook (see <see cref="ChordHook"/>).</summary>
  public Func<string, int, int, bool> ButtonAtHook => ButtonAtTarget;

  /// <summary>The resolved wheel hook (see <see cref="ChordHook"/>).</summary>
  public Func<string, int, int, int, bool> WheelAtHook => WheelAtTarget;

  /// <summary>How many targeted clicks reached the click sink (fix round 5 wire pins;
  ///     a refused or unresolvable click must have issued zero).</summary>
  public int ClickCalls => _clickCalls;

  /// <summary>The last targeted click's resolved point.</summary>
  public (int X, int Y) LastClickPoint { get; private set; }

  /// <summary>The last targeted click's button.</summary>
  public string LastClickButton { get; private set; } = string.Empty;

  /// <summary>How many wheel scrolls reached the wheel sink (fix round 5 wire pins).</summary>
  public int ScrollCalls => _scrollCalls;

  /// <summary>The last wheel scroll's resolved point.</summary>
  public (int X, int Y) LastScrollPoint { get; private set; }

  /// <summary>The last wheel scroll's direction and page count.</summary>
  public (string Direction, int Pages) LastScrollRequest { get; private set; }

  /// <summary>Final-review NEW-2: there is NO untargeted real button path. A targeted
  ///     click with no positioned-button sink wired answers false - the dispatcher's
  ///     send-failure honesty (internal, action_sent=false) - never a real injection at
  ///     the current cursor.</summary>
  private static bool NoButtonAt(string button, int x, int y)
  {
    _ = (button, x, y);
    return false;
  }

  /// <summary>Production instance: real foreground read + real NativeInput dispatch.</summary>
  public static InputDispatch Create(Func<int>? foregroundPid = null) =>
    new(new InputDispatchServices(foregroundPid ?? ReadForegroundPid, RealHooks(), BringForward: BringWindowForward));

  /// <summary>Production: real foreground read + real NativeInput dispatch.</summary>
  public InputDispatch(Func<int>? foregroundPid = null)
    : this(new InputDispatchServices(foregroundPid ?? ReadForegroundPid, RealHooks(), BringForward: BringWindowForward))
  {
  }

  /// <summary>The real NativeInput surface on all five hooks - the zero-hook
  ///     resolution contract's production wiring (shared by Create, the convenience
  ///     constructor, and PipeServer's no-hook resolution).</summary>
  internal static InputHooks RealHooks() =>
    new(NativeInput.SendChord, NativeInput.SendText,
      NativeInput.SendDrag, NativeInput.SendMouseButtonAt, NativeInput.SendWheelAt);

  /// <summary>How many dispatch operations were issued (delivery honesty: a refused
  ///     action must have issued zero; an accepted action more than zero).</summary>
  public int SendInputCalls => _dispatchCount;

  /// <summary>How many drag dispatches reached the drag sink (C3 wire pins; a refused
  ///     or unresolvable drag must have issued zero).</summary>
  public int DragCalls => _dragCalls;

  /// <summary>The last drag's from-point.</summary>
  public (int X, int Y) LastDragFrom => _lastDragFrom;

  /// <summary>The last drag's to-point.</summary>
  public (int X, int Y) LastDragTo => _lastDragTo;

  /// <summary>A3: true while a hold_key is ACTIVE (key down, key-up pending).</summary>
  public bool HasActiveHold
  {
    get
    {
      lock (_holdGate)
      {
        return _activeHolds.Count > 0;
      }
    }
  }

  /// <summary>A3: the synthetic modifier state held across a chord's down/up window.</summary>
  public bool HasSyntheticModifiers
  {
    get
    {
      lock (_holdGate)
      {
        return _syntheticModifiers != KeyModifiers.None;
      }
    }
  }

  /// <summary>A3: owner lost - cancel every ACTIVE hold (immediate key-ups) and clear
  ///     the synthetic modifier state.</summary>
  public void CancelActiveInput()
  {
    HoldRecord[] holds;
    lock (_holdGate)
    {
      holds = [.. _activeHolds];
      _activeHolds.Clear();
    }

    foreach (HoldRecord hold in holds)
    {
      _ = ChordTarget(hold.Chord);
    }

    _syntheticModifiers = KeyModifiers.None;
  }

  /// <summary>The strategy=event gate: real foreground read against the target pid. A target
  ///     pid of 0 is a display, which is no process: there is no window whose foreground could
  ///     be verified, and the point the caller named is on whatever is there.</summary>
  public bool GateAllows(string? strategy, int targetPid) =>
    strategy != "event" || targetPid == 0 || _foregroundPid() == targetPid;

  /// <summary>The foreground precondition every input-dispatching action passes before it
  ///     sends anything. Keyboard and pointer injection reaches whatever window holds
  ///     focus, so a dispatch aimed at a background window delivers its keystrokes to
  ///     whatever the user is actually looking at - including the agent's own input box.
  ///     A target that is not foreground is therefore refused with foreground_required
  ///     naming both pids, unless the caller asked for the window to be brought forward
  ///     first. A null target pid means the caller named no app: the dispatch goes to the
  ///     current focus by intent and there is nothing to verify.</summary>
  public BrokerResponse? RequireForeground(WindowTarget? target, bool bringForward)
  {
    if (target is not { } named || named.Pid <= 0)
    {
      return null;
    }

    WindowTarget resolved = named.WithHandle(_windowForPid(named.Pid));
    if (IsForeground(resolved))
    {
      return null;
    }

    if (!bringForward)
    {
      return ForegroundRefusalFor(resolved.Pid, resolved.Handle);
    }

    // The seam either surfaces the window (null) or names why it could not.
    BrokerResponse? attempt = _bringForward(resolved);
    if (attempt is not { } refusal)
    {
      return IsForeground(resolved) ? null : ForegroundRefusalFor(resolved.Pid, resolved.Handle, ForegroundRefusal.AttemptOutcome(null));
    }

    // A target with no window at all never became a foreground question: the app itself is
    // unresolvable, and its own refusal is the one that helps.
    return refusal.Error?.Code == "app_not_found"
      ? refusal
      : ForegroundRefusalFor(resolved.Pid, resolved.Handle, ForegroundRefusal.AttemptOutcome(refusal));
  }

  /// <summary>True when the target window holds the foreground. A target with a resolved
  ///     window is compared by window handle, because an app with several windows can hold the
  ///     foreground with one of them while the action is aimed at another; a target whose window
  ///     could not be resolved falls back to the process comparison.</summary>
  private bool IsForeground(WindowTarget target) =>
    target.Handle != 0 ? _foregroundWindow() == target.Handle : _foregroundPid() == target.Pid;

  /// <summary>The foreground_required refusal every gate produces: the foreground process's
  ///     pid, executable file name, and main window title, read once per refusal.</summary>
  private BrokerResponse ForegroundRefusalFor(int targetPid, nint targetWindow, string? bringForwardOutcome = null)
  {
    int foreground = _foregroundPid();
    ForegroundIdentity identity = ForegroundRefusal.Read(_foregroundIdentity, foreground);
    return BrokerResponse.Fail("foreground_required",
      ForegroundRefusal.Message(targetPid, targetWindow,
        new ForegroundWindow(foreground, _foregroundWindow(), identity.ExeName, identity.WindowTitle), bringForwardOutcome),
      "action_sent=false");
  }

  /// <summary>The refusal for a target named only by its pid: the window it aims at is resolved
  ///     when the parameters name one, so the refusal names the window the caller meant.</summary>
  private BrokerResponse ForegroundRefusalFor(int targetPid, JsonElement? parameters, string? bringForwardOutcome = null)
  {
    WindowTarget target = _targetWindow(parameters) ?? new WindowTarget(targetPid, 0);
    return ForegroundRefusalFor(target.Pid, target.Handle, bringForwardOutcome);
  }

  /// <summary>The bring-forward seam: production restores and activates the target window;
  ///     tests inject it. Null means the window is now foreground; a response is the
  ///     refusal to surface.</summary>
  private readonly Func<WindowTarget, BrokerResponse?> _bringForward = services.BringForward ?? NoBringForward;

  /// <summary>True when a bring-forward surface is wired: the production construction
  ///     path carries the real one, and only a test double leaves it absent.</summary>
  public bool HasBringForwardSurface => services.BringForward is not null;

  /// <summary>True when the foreground-identity read is the real one: the production
  ///     construction path carries it by default, and only a test that injects its own
  ///     lookup replaces it.</summary>
  public bool HasRealForegroundIdentity => services.ForegroundIdentity is null;

  /// <summary>No bring-forward surface wired (test doubles): the refusal names it.</summary>
  private static BrokerResponse? NoBringForward(WindowTarget target)
  {
    _ = target;
    return BrokerResponse.Fail("action_unavailable",
      "foreground=true was requested but no bring-forward surface is wired; nothing was dispatched.",
      "action_sent=false");
  }

  /// <summary>True when the parameters ask for the target to be brought forward first.</summary>
  internal static bool WantsForeground(JsonElement? parameters) =>
    parameters is { } p && p.TryGetProperty("foreground", out JsonElement el) && el.ValueKind == JsonValueKind.True;

  /// <summary>The paste gate (fix round 5, F6; closure in F8): the foreground window
  ///     must ALREADY be the target app's (the paste cannot position a cursor, so it
  ///     needs the app focused right now). Every paste passes this gate; an
  ///     element-targeted paste then focuses its element (see FocusElement).</summary>
  public bool GateAllowsForPaste(int targetPid) => _foregroundPid() == targetPid;

  /// <summary>The current foreground pid (the injectable read, production wires the
  ///     real window read) - surfaced for refusal messages.</summary>
  public int CurrentForegroundPid => _foregroundPid();

  /// <summary>Targeted-mode paste (integration opt-in): the text flows through the text
  ///     hook — window messages to the focused element, the clipboard untouched — and
  ///     the receipt carries the honest evidence. Send-failure honesty matches the
  ///     other senders.</summary>
  public BrokerResponse PasteTargeted(string text)
  {
    bool sent = TextTarget(text);
    _ = Interlocked.Increment(ref _dispatchCount);
    return sent
      ? BrokerResponse.Ok(JsonSerializer.SerializeToElement(new
      {
        action_sent = true,
        dispatch_status = BrokerReceipt.Accepted,
        effect_evidence = "targeted delivery: the text arrived at the focused element as window messages; the clipboard was not touched.",
      }))
      : BrokerResponse.Fail("internal", "the targeted text delivery reported failure.", "action_sent=false");
  }

  /// <summary>press_key: chord down+up; M6 honesty on send failure.</summary>
  public BrokerResponse PressKey(string keyText)
  {
    KeyChord chord = KeyChordNormalizer.Parse(keyText);
    _syntheticModifiers = chord.Modifiers;
    bool sent = ChordTarget(chord);
    _ = Interlocked.Increment(ref _dispatchCount);
    _syntheticModifiers = KeyModifiers.None;
    return sent
      ? BrokerResponse.Accepted()
      : BrokerResponse.Fail("internal", $"SendInput reported failure for key '{keyText}'.", "action_sent=false");
  }


  /// <summary>The pause between two chords of one key_sequence, in milliseconds: the target's
  ///     input queue keeps up at this interval, and a shorter one drops characters on a canvas
  ///     or a remote console.</summary>
  private const int KeyGapMilliseconds = 30;

  /// <summary>key_sequence: literal text pressed one character at a time through the same
  ///     virtual-key chord path press_key uses, because a surface that reads key codes (a
  ///     canvas, a remote console) drops injected unicode text. The whole sequence expands
  ///     BEFORE the first chord is pressed, so a character the active layout cannot produce
  ///     refuses the call with nothing dispatched. A send failure part-way is reported as
  ///     possibly_sent naming how many chords landed.</summary>
  public BrokerResponse KeySequence(string text)
  {
    IReadOnlyList<KeyChord> chords = KeyChordNormalizer.ParseSequence(text);
    int pressed = 0;
    foreach (KeyChord chord in chords)
    {
      _syntheticModifiers = chord.Modifiers;
      bool sent = ChordTarget(chord);
      _syntheticModifiers = KeyModifiers.None;
      if (!sent)
      {
        return BrokerResponse.Ok(JsonSerializer.SerializeToElement(new
        {
          action_sent = pressed > 0,
          dispatch_status = BrokerReceipt.PossiblySent,
          detail = $"{pressed} of {chords.Count} key chords dispatched; the rest were not",
        }));
      }

      pressed++;
      _ = Interlocked.Increment(ref _dispatchCount);
      if (pressed < chords.Count)
      {
        _pause(KeyGapMilliseconds);
      }
    }

    return BrokerResponse.Ok(JsonSerializer.SerializeToElement(new
    {
      action_sent = true,
      dispatch_status = BrokerReceipt.Accepted,
      detail = $"{pressed} key chords dispatched",
    }));
  }
  /// <summary>hold_key: registered ACTIVE first, key down, key-up after the window
  ///     (skipped when A3 cancelled the record). Honesty: possibly_sent receipt.</summary>
  public BrokerResponse HoldKey(string keyText, double holdSeconds)
  {
    KeyChord chord = KeyChordNormalizer.Parse(keyText);
    HoldRecord record = new(chord, DateTimeOffset.UtcNow, TimeSpan.FromSeconds(holdSeconds));
    lock (_holdGate)
    {
      _activeHolds.Add(record);
    }

    _syntheticModifiers = chord.Modifiers;
    if (!ChordTarget(chord))
    {
      lock (_holdGate)
      {
        _ = _activeHolds.Remove(record);
      }

      _syntheticModifiers = KeyModifiers.None;
      return BrokerResponse.Fail("internal", $"SendInput key-down failed for '{keyText}'.", "action_sent=false");
    }

    _ = Interlocked.Increment(ref _dispatchCount);
    _ = Task.Run(async () =>
    {
      await Task.Delay(record.Duration).ConfigureAwait(false);
      bool stillHeld;
      lock (_holdGate)
      {
        stillHeld = _activeHolds.Remove(record);
      }

      if (stillHeld)
      {
        _ = ChordTarget(chord);
        _syntheticModifiers = KeyModifiers.None;
      }
    });
    return BrokerResponse.Ok(JsonSerializer.SerializeToElement(new
    {
      action_sent = true,
      dispatch_status = BrokerReceipt.PossiblySent,
      effect_evidence = $"key-down dispatched; key-up due in {holdSeconds}s",
    }));
  }

  /// <summary>The element-focus surface (F7/F8): focuses the element through the wired
  ///     element sink so a subsequent keyboard action lands in it. A focus failure IS
  ///     the honest answer - the caller dispatches nothing. Without a focus-capable
  ///     element surface the refusal is typed, never a blind send.</summary>
  public BrokerResponse FocusElement(int element) =>
    _elementOps is IElementActionSink sink
      ? sink.Focus(element)
      : BrokerResponse.Fail("invalid_request",
        $"element {element} has no focusable element surface wired; nothing was dispatched.",
        "action_sent=false");

  /// <summary>type_text (fix round 5, F7): an element target is focused FIRST (the
  ///     element_focus path), then the real text sequence flows through the hook; no
  ///     target types at the current keyboard focus.</summary>
  public BrokerResponse TypeText(string text, JsonElement? parameters = null)
  {
    ArgumentNullException.ThrowIfNull(text);
    if (text.Length == 0)
    {
      return BrokerResponse.Fail("invalid_request", "type_text requires non-empty text.");
    }

    if (parameters is { } p && p.TryGetProperty("element", out JsonElement el)
      && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int element))
    {
      BrokerResponse focused = FocusElement(element);
      if (focused.Error is not null)
      {
        return focused; // the focus failure is the honest answer; no text is typed
      }
    }

    bool sent = TextTarget(text);
    _ = Interlocked.Increment(ref _dispatchCount);
    return sent
      ? BrokerResponse.Accepted()
      : BrokerResponse.Fail("internal", "SendInput reported failure for the text sequence.", "action_sent=false");
  }

  /// <summary>click (fix round 5, F1): the click acts at ITS TARGET. A coordinate
  ///     target dispatches a positioned button send - the MOVE row to the resolved
  ///     screen point goes BEFORE the button rows (a button acts at the current cursor
  ///     position) - and an element target routes through the element sink (UIA
  ///     invoke). An unresolvable target is a typed invalid_request with nothing
  ///     dispatched; the strategy=event gate and send-failure honesty match the other
  ///     senders.</summary>
  public BrokerResponse Click(JsonElement? parameters, int targetPid)
  {
    string? strategy = Str(parameters, "strategy");
    if (!GateAllows(strategy, targetPid))
    {
      return ForegroundRefusalFor(targetPid, parameters);
    }

    string button = Str(parameters, "mouse_button") ?? "left";
    return parameters is { } p && p.TryGetProperty("element", out JsonElement el)
      && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int element)
      ? ClickElement(element, Str(parameters, "box"))
      : ClickCoordinate(parameters, button);
  }

  /// <summary>Element target: route through the element path (F1a) - UIA invoke, never a
  ///     coordinate click. A missing sink is the unresolvable-target refusal.</summary>
  private BrokerResponse ClickElement(int element, string? box)
  {
    if (_elementOps is IElementActionSink sink)
    {
      BrokerResponse routed = sink.Invoke(element, box);
      if (routed.Error is null)
      {
        _ = Interlocked.Increment(ref _dispatchCount);
      }

      return routed;
    }

    return BrokerResponse.Fail("invalid_request",
      $"click requires a resolvable target (x/y or element); element {element} has no element surface wired; nothing was dispatched.",
      "action_sent=false");
  }

  /// <summary>Coordinate target: dispatch the positioned click (F1b) - MOVE row first,
  ///     then the button rows at that position.</summary>
  private BrokerResponse ClickCoordinate(JsonElement? parameters, string button)
  {
    if (!TryReadPoint(parameters, "x", "y", "element", out int x, out int y))
    {
      return BrokerResponse.Fail("invalid_request",
        "click requires a resolvable target (x/y or element); nothing was dispatched.",
        "action_sent=false");
    }

    bool sent = ButtonAtTarget(button, x, y);
    _ = Interlocked.Increment(ref _dispatchCount);
    _ = Interlocked.Increment(ref _clickCalls);
    LastClickPoint = (x, y);
    LastClickButton = button;
    _pointerTrail?.Invoke(new PointerEventRecord("click", x, y, Button: button));
    return sent
      ? BrokerResponse.Accepted()
      : BrokerResponse.Fail("internal", "SendInput reported failure for the click.", "action_sent=false");
  }

  /// <summary>scroll (fix round 5, F3): vertical wheel injection AT the target. A
  ///     coordinate target positions the cursor (the wheel acts at the current cursor
  ///     position) then injects MOUSEEVENTF_WHEEL rows with mouseData = signed pages *
  ///     WHEEL_DELTA; an element target uses the UIA scroll pattern through the element
  ///     sink (honest failure when the pattern is unavailable); horizontal wheel
  ///     scrolling is an honest typed action_unavailable. Nothing dispatches on any
  ///     refusal.</summary>
  public BrokerResponse Scroll(JsonElement? parameters, int targetPid)
  {
    string? strategy = Str(parameters, "strategy");
    if (!GateAllows(strategy, targetPid))
    {
      return ForegroundRefusalFor(targetPid, parameters);
    }

    if (!TryReadScrollDirection(parameters, out string direction))
    {
      return BrokerResponse.Fail("invalid_request",
        "scroll requires params.scroll_direction (one of up, down, left, right); nothing was dispatched.");
    }

    if (direction is "left" or "right")
    {
      // F3: the horizontal wheel (MOUSEEVENTF_HWHEEL) is named honestly instead of
      // mis-mapped onto the vertical wheel.
      return BrokerResponse.Fail("action_unavailable",
        $"horizontal scroll ({direction}) is not available on this broker: the vertical wheel is the only injected axis; nothing was dispatched.");
    }

    return parameters is { } pe && pe.TryGetProperty("element", out JsonElement el)
      && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int element)
      ? ScrollElement(element, direction, ScrollPercent(parameters))
      : ScrollCoordinate(parameters, direction);
  }

  /// <summary>Reads and normalizes params.scroll_direction; false when it is missing
  ///     or not one of up/down/left/right (case-insensitive).</summary>
  private static bool TryReadScrollDirection(JsonElement? parameters, out string direction)
  {
    string directionRaw = Str(parameters, "scroll_direction") ?? string.Empty;
    bool known = string.Equals(directionRaw, "up", StringComparison.OrdinalIgnoreCase)
      || string.Equals(directionRaw, "down", StringComparison.OrdinalIgnoreCase)
      || string.Equals(directionRaw, "left", StringComparison.OrdinalIgnoreCase)
      || string.Equals(directionRaw, "right", StringComparison.OrdinalIgnoreCase);
    direction = directionRaw;
    return known;
  }

  /// <summary>Element target: the UIA scroll pattern through the element sink.</summary>
  private BrokerResponse ScrollElement(int element, string direction, int percent)
  {
    if (_elementOps is IElementActionSink sink)
    {
      BrokerResponse routed = sink.ScrollPercent(element, direction, percent);
      if (routed.Error is null)
      {
        _ = Interlocked.Increment(ref _dispatchCount);
      }

      return routed;
    }

    return BrokerResponse.Fail("invalid_request",
      $"scroll requires a resolvable target (x/y or element); element {element} has no element surface wired; nothing was dispatched.",
      "action_sent=false");
  }

  /// <summary>Coordinate target: the scrollable region under the point is positioned by
  ///     percentage through its own Scroll pattern, which is the only thing that expresses a
  ///     percentage exactly. A wheel notch moves a content-dependent amount (measured at
  ///     1.3%-2.2% of a page on a live Chrome document, and 0% once the page is at its end),
  ///     so a wheel is the fallback for a point with no scrollable region behind it, and it
  ///     is then driven by a notch count derived from the measured notch size.</summary>
  private BrokerResponse ScrollCoordinate(JsonElement? parameters, string direction)
  {
    if (!TryReadPoint(parameters, "x", "y", "element", out int x, out int y))
    {
      return BrokerResponse.Fail("invalid_request",
        "scroll requires a resolvable target (x/y or element); nothing was dispatched.",
        "action_sent=false");
    }

    int percent = ScrollPercent(parameters);
    if (_elementOps is { } ops && ops.TryResolveScrollableAt(x, y, out int region))
    {
      BrokerResponse routed = ScrollRegion(region, direction, percent);
      if (routed.Error is null)
      {
        _ = Interlocked.Increment(ref _dispatchCount);
        LastScrollPoint = (x, y);
        LastScrollRequest = (direction, percent);
        _pointerTrail?.Invoke(new PointerEventRecord("scroll", x, y, Direction: direction));
      }

      return routed;
    }

    int notches = NotchesFor(percent);
    bool sent = WheelAtTarget(direction, notches, x, y);
    _ = Interlocked.Increment(ref _dispatchCount);
    _ = Interlocked.Increment(ref _scrollCalls);
    LastScrollPoint = (x, y);
    LastScrollRequest = (direction, percent);
    _pointerTrail?.Invoke(new PointerEventRecord("scroll", x, y, Direction: direction));
    return sent
      ? BrokerResponse.Accepted()
      : BrokerResponse.Fail("internal", "SendInput reported failure for the scroll.", "action_sent=false");
  }

  /// <summary>The generic wired-path entry (I2): the router lands here.</summary>
  public BrokerResponse Dispatch(string method, JsonElement? parameters)
  {
    if (parameters is null)
    {
      // R4: a borrowed empty document leaks nothing - dispose it when the scope ends.
      using JsonDocument empty = JsonDocument.Parse("{}");
      return DispatchCore(method, empty.RootElement.Clone());
    }

    return DispatchCore(method, parameters);
  }

  private BrokerResponse DispatchCore(string method, JsonElement? parameters)
  {
    int targetPid = Pid(parameters);
    // The foreground precondition (every input-dispatching method): injection reaches
    // whatever window holds focus, so a dispatch aimed at a background window would
    // deliver its keystrokes somewhere else entirely. Element-path ops are real UIA
    // window-targeted operations and are exempt; everything that reaches a delivery
    // hook must be aimed at the window that is actually in front.
    if (ReachesDeliveryHook(method, parameters)
      && RequireForeground(_targetWindow(parameters), WantsForeground(parameters)) is { } foregroundRefusal)
    {
      return foregroundRefusal;
    }

    // Targeted delivery safety: any dispatch that would reach a delivery hook (chords,
    // text, positioned clicks, drag, wheel) gates on the target pid REGARDLESS of
    // strategy — the hook delivers to the verified foreground target, so an unverified
    // foreground refuses. Element-path ops are real UIA (window-targeted) and stay
    // ungated; paste gates in the broker's paste routing.
    if (Targeted && ReachesDeliveryHook(method, parameters) && !GateAllowsForPaste(targetPid))
    {
      return ForegroundRefusalFor(targetPid, parameters);
    }
    try
    {
      return RouteMethod(method, parameters, targetPid);
    }
    catch (KeyChordException ex)
    {
      // R4: a missing/garbled chord is typed invalid_request feedback - never a crash.
      return BrokerResponse.Fail("invalid_request", ex.Message);
    }
  }

  /// <summary>The method router: the chord gate first, then the method switch.</summary>
  private BrokerResponse RouteMethod(string method, JsonElement? parameters, int targetPid) =>
    GateKeyMethods(method, parameters, targetPid) ?? RouteUngated(method, parameters, targetPid);

  /// <summary>strategy=event routes the chord through the same foreground gate the other
  ///     senders use (F8): a background event chord would type into whatever window
  ///     currently has focus. Strategy-less keys stay ungated. Null when ungated.</summary>
  private BrokerResponse? GateKeyMethods(string method, JsonElement? parameters, int targetPid) =>
    method is "press_key" or "hold_key" && !GateAllows(Str(parameters, "strategy"), targetPid)
      ? ForegroundRefusalFor(targetPid, parameters)
      : null;

  /// <summary>The ungated method switch: keyboard/text first, then the pointer and
  ///     element paths.</summary>
  private BrokerResponse RouteUngated(string method, JsonElement? parameters, int targetPid)
  {
    return method switch
    {
      "press_key" => PressKey(KeyText(parameters)),
      "key_sequence" => KeySequence(Text(parameters) ?? string.Empty),
      "hold_key" => HoldKey(KeyText(parameters), HoldSeconds(parameters)),
      "type_text" => TypeText(Text(parameters) ?? "", parameters),
      _ => RoutePointer(method, parameters, targetPid),
    };
  }

  /// <summary>The pointer routes: coordinate methods dispatch positioned sends; element
  ///     methods route through the element path.</summary>
  private BrokerResponse RoutePointer(string method, JsonElement? parameters, int targetPid)
  {
    return method switch
    {
      "click" => Click(parameters, targetPid),
      "drag" => Drag(parameters, targetPid),
      "scroll" => Scroll(parameters, targetPid),
      _ => RouteElementMethod(method, parameters),
    };
  }

  /// <summary>The element routes; unknown methods are the typed method_not_found.</summary>
  private BrokerResponse RouteElementMethod(string method, JsonElement? parameters)
  {
    return method switch
    {
      "element_focus" or "element_set_value" or "element_perform_action"
        or "element_select_text" or "element_press" or "element_select_option" => ElementPath(method, parameters),
      _ => BrokerResponse.Fail("method_not_found", $"unknown input method: {method}."),
    };
  }

  /// <summary>Targeted mode: true when the dispatch would route to a delivery hook
  ///     (not the window-targeted element ops) for this method and target shape.</summary>
  private static bool ReachesDeliveryHook(string method, JsonElement? parameters)
  {
    return method switch
    {
      "press_key" or "hold_key" or "key_sequence" or "drag" or "type_text" => true,
      "click" or "scroll" => TargetsPointNotElement(parameters),
      _ => false,
    };
  }

  /// <summary>True when the parameters carry a coordinate point and no element index -
  ///     the shape that routes to a positioned delivery hook.</summary>
  private static bool TargetsPointNotElement(JsonElement? parameters)
  {
    bool element = parameters is { } p && p.TryGetProperty("element", out _);
    bool point = parameters is { } p2 && p2.TryGetProperty("x", out _) && p2.TryGetProperty("y", out _);
    return !element && point;
  }

  /// <summary>The element resolver + real UIA ops (R1): set at broker composition from
  ///     the observer's last-walk cache; null keeps the legacy pulse (tests).</summary>
  private IElementBoundsResolver? _elementOps;

  public void SetElementOps(IElementBoundsResolver ops) => _elementOps = ops;

  /// <summary>C3: drag dispatch. Coordinate targets dispatch the real pointer sequence
  ///     (button down, interpolated absolute moves, button up); element targets resolve the
  ///     element's bounds center through the UIA cache and dispatch the same sequence. Only a
  ///     genuinely unresolvable target yields the honest failure. The strategy=event gate and
  ///     the send-failure honesty match the other senders.</summary>
  public BrokerResponse Drag(JsonElement? parameters, int targetPid)
  {
    string? strategy = parameters is { } p && p.TryGetProperty("strategy", out JsonElement st) && st.ValueKind == JsonValueKind.String
      ? st.GetString()
      : null;
    if (!GateAllows(strategy, targetPid))
    {
      return ForegroundRefusalFor(targetPid, parameters);
    }

    if (!TryReadDragEndpoints(parameters, out string button, out int fromX, out int fromY, out int toX, out int toY))
    {
      return BrokerResponse.Fail("invalid_request",
        "drag requires a resolvable from (x/y or element) and to (to_x/to_y or to_element); nothing was dispatched.",
        "action_sent=false");
    }

    bool sent = DragTarget(button, fromX, fromY, toX, toY);
    _ = Interlocked.Increment(ref _dispatchCount);
    _ = Interlocked.Increment(ref _dragCalls);
    _lastDragFrom = (fromX, fromY);
    _lastDragTo = (toX, toY);
    _pointerTrail?.Invoke(new PointerEventRecord("drag", fromX, fromY, toX, toY, button));
    return sent
      ? BrokerResponse.Accepted()
      : BrokerResponse.Fail("internal", "SendInput reported failure for the drag sequence.", "action_sent=false");
  }

  /// <summary>Reads the drag's button and both endpoints; false when either endpoint
  ///     is unresolvable (the typed invalid_request refusal answers).</summary>
  private bool TryReadDragEndpoints(JsonElement? parameters, out string button, out int fromX, out int fromY, out int toX, out int toY)
  {
    button = parameters is { } pb && pb.TryGetProperty("button", out JsonElement bt) && bt.ValueKind == JsonValueKind.String
      ? bt.GetString()!
      : "left";
    bool fromOk = TryReadPoint(parameters, "x", "y", "element", out fromX, out fromY);
    bool toOk = TryReadPoint(parameters, "to_x", "to_y", "to_element", out toX, out toY);
    return fromOk && toOk;
  }

  /// <summary>Reads a screen point pair for drag endpoints; an element index resolves the
  ///     bounds center through the wired element ops (UIA BoundingRectangle cache).</summary>
  private bool TryReadPoint(JsonElement? parameters, string xName, string yName, string elementName, out int x, out int y)
  {
    x = 0;
    y = 0;
    if (TryReadCoordinatePoint(parameters, xName, yName, out int coordinateX, out int coordinateY))
    {
      x = coordinateX;
      y = coordinateY;
      return true;
    }

    return TryReadElementPoint(parameters, elementName, ref x, ref y);
  }

  /// <summary>Reads the explicit x/y coordinate pair.</summary>
  private static bool TryReadCoordinatePoint(JsonElement? parameters, string xName, string yName, out int x, out int y)
  {
    x = 0;
    y = 0;
    return parameters is { } p
      && p.TryGetProperty(xName, out JsonElement xEl) && xEl.ValueKind == JsonValueKind.Number && xEl.TryGetInt32(out x)
      && p.TryGetProperty(yName, out JsonElement yEl) && yEl.ValueKind == JsonValueKind.Number && yEl.TryGetInt32(out y);
  }

  /// <summary>Resolves the element index's bounds center through the wired element ops;
  ///     false leaves the point at zero (the unresolvable-target failure).</summary>
  private bool TryReadElementPoint(JsonElement? parameters, string elementName, ref int x, ref int y)
  {
    if (parameters is not { } p
      || !p.TryGetProperty(elementName, out JsonElement eEl) || eEl.ValueKind != JsonValueKind.Number || !eEl.TryGetInt32(out int index))
    {
      return false;
    }

    if (_elementOps is { } ops && ops.TryResolveBoundsCenter(index, out int centerX, out int centerY))
    {
      x = centerX;
      y = centerY;
      return true;
    }

    x = 0;
    y = 0;
    return false;
  }
  private BrokerResponse ElementPath(string method, JsonElement? parameters)
  {
    if (_elementOps is UiaElementOps ops)
    {
      return DispatchElementOps(ops, method, parameters);
    }

    if (_elementOps is IElementActionSink sink)
    {
      return DispatchElementSink(sink, method, parameters);
    }

    // No element surface wired (unit-test doubles): the dispatch is the real chord
    // pulse the skeleton used - never a faked receipt.
    bool sent = ChordTarget(new KeyChord(0x00, KeyModifiers.None));
    _ = Interlocked.Increment(ref _dispatchCount);
    return sent
      ? BrokerResponse.Accepted()
      : BrokerResponse.Fail("internal", "SendInput reported failure.", "action_sent=false");
  }

  /// <summary>Element methods over the action-sink seam (fix round 5): the sink answers
  ///     each method honestly; unknown methods stay typed refusals.</summary>
  private static BrokerResponse DispatchElementSink(IElementActionSink sink, string method, JsonElement? parameters)
  {
    return TryReadElementIndex(parameters, out int element)
      ? RouteElementSink(sink, method, element, parameters)
      : BrokerResponse.Fail("invalid_request",
        $"{method} requires params.element (integer index from the latest observation).");
  }

  /// <summary>Reads params.element as an integer index; false when missing or not a number.</summary>
  private static bool TryReadElementIndex(JsonElement? parameters, out int element)
  {
    element = -1;
    return parameters is { } p && p.TryGetProperty("element", out JsonElement el)
      && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out element);
  }

  private static BrokerResponse RouteElementSink(IElementActionSink sink, string method, int element, JsonElement? parameters)
  {
    return method switch
    {
      "element_focus" => sink.Focus(element),
      "element_press" or "element_perform_action" or "click" => sink.Invoke(element, Str(parameters, "box")),
      "scroll" => sink.ScrollPercent(element, ScrollDirection(parameters), ScrollPercent(parameters)),
      "element_select_option" => SelectOption(sink, element, parameters),
      "element_set_value" or "element_select_text" => BrokerResponse.Fail("action_unavailable",
        $"{method} is not available over the wired element surface; nothing ran."),
      _ => BrokerResponse.Fail("unimplemented", $"{method} has no element operation."),
    };
  }

  /// <summary>element_select_option over the action-sink seam: the option name is required,
  ///     and its absence is the typed invalid_request rather than a selection of nothing.</summary>
  private static BrokerResponse SelectOption(IElementActionSink sink, int element, JsonElement? parameters) =>
    Str(parameters, "value") is { } option
      ? sink.SelectOption(element, option)
      : BrokerResponse.Fail("invalid_request", "element_select_option requires params.value (string).");

  /// <summary>element_select_option over the real UIA ops.</summary>
  private static BrokerResponse SelectOption(UiaElementOps ops, int element, JsonElement? parameters) =>
    Str(parameters, "value") is { } option
      ? ops.SelectOption(element, option)
      : BrokerResponse.Fail("invalid_request", "element_select_option requires params.value (string).");

  private static string ScrollDirection(JsonElement? parameters)
  {
    string? direction = Str(parameters, "scroll_direction");
    return direction is "up" or "down" or "left" or "right" ? direction
      : throw new KeyChordException("scroll requires params.scroll_direction (one of up, down, left, right).");
  }

  /// <summary>params.scroll_amount as a percentage of the region's content, 0..100.
  ///     </summary>
  private static int ScrollPercent(JsonElement? parameters) =>
    parameters is { } p && p.TryGetProperty("scroll_amount", out JsonElement el)
      && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int percent) ? percent : DefaultScrollPercent;

  /// <summary>The percentage a scroll moves when scroll_amount is absent.</summary>
  internal const int DefaultScrollPercent = 10;

  /// <summary>How many wheel notches approximate a percentage: a notch moves about
  ///     <see cref="MeasuredNotchPercent"/> of a page's content, measured on a live Chrome
  ///     document. A wheel is the fallback for a point with no scrollable region behind it,
  ///     so this conversion is an approximation and says so.</summary>
  internal static int NotchesFor(int percent) =>
    Math.Max(1, (int)Math.Round(percent / MeasuredNotchPercent, MidpointRounding.AwayFromZero));

  /// <summary>The share of a page one wheel notch moves, measured on a live Chrome document
  ///     (1.34%, 1.79%, and 2.21% across three runs).</summary>
  internal const double MeasuredNotchPercent = 1.8;

  private BrokerResponse ScrollRegion(int region, string direction, int percent) =>
    _elementOps is IElementActionSink sink
      ? sink.ScrollPercent(region, direction, percent)
      : BrokerResponse.Fail("invalid_request",
        $"the region under the point is element {region}, which has no element surface wired; nothing was dispatched.",
        "action_sent=false");

  private static BrokerResponse DispatchElementOps(UiaElementOps ops, string method, JsonElement? parameters)
  {
    return TryReadElementIndex(parameters, out int element)
      ? ElementOp(ops, method, element, parameters)
      : BrokerResponse.Fail("invalid_request",
        $"{method} requires params.element (integer index from the latest observation).");
  }

  private static BrokerResponse ElementOp(UiaElementOps ops, string method, int element, JsonElement? parameters)
  {
    return method switch
    {
      "element_focus" => ops.Focus(element),
      "element_press" => ops.PerformAction(element, "press"),
      "element_perform_action" => Str(parameters, "action_name") is { } action
        ? ops.PerformAction(element, action)
        : BrokerResponse.Fail("invalid_request", "element_perform_action requires params.action_name (string)."),
      "element_set_value" => Str(parameters, "value") is { } value
        ? ops.SetValue(element, value)
        : BrokerResponse.Fail("invalid_request", "element_set_value requires params.value (string)."),
      "element_select_text" => ops.SelectText(element),
      "element_select_option" => SelectOption(ops, element, parameters),
      _ => BrokerResponse.Fail("unimplemented", $"{method} has no element operation."),
    };
  }
  /// <summary>The target app's pid: the ref's own pid, 0 for a display (which belongs to no
  ///     process, so there is no window to bring forward and no foreground to verify), or -1
  ///     when the ref names no app at all.</summary>
  private static int Pid(JsonElement? parameters) =>
    parameters is { } p && p.TryGetProperty("app_ref", out JsonElement appRef)
      && appRef.ValueKind == JsonValueKind.Object
        ? PidOf(appRef)
        : -1;

  /// <summary>The pid an app_ref names: 0 when it names a display, the ref's own pid when it
  ///     names an app, and -1 when it names neither.</summary>
  private static int PidOf(JsonElement appRef) => appRef switch
  {
    _ when appRef.TryGetProperty("monitor", out JsonElement monitor) && monitor.ValueKind == JsonValueKind.Number => 0,
    _ when appRef.TryGetProperty("pid", out JsonElement pidEl) && pidEl.ValueKind == JsonValueKind.Number
      && pidEl.TryGetInt32(out int pid) => pid,
    _ => -1,
  };


  private static string KeyText(JsonElement? parameters) =>
    parameters is { } p && p.TryGetProperty("key", out JsonElement k) && k.ValueKind == JsonValueKind.String
      ? k.GetString()!
      : throw new KeyChordException("key chord parse failed: params.key is required.");


  private static double HoldSeconds(JsonElement? parameters) =>
    parameters is { } p && p.TryGetProperty("hold_seconds", out JsonElement h)
      && h.ValueKind == JsonValueKind.Number && h.TryGetDouble(out double v) ? v : 0;

  private static string? Text(JsonElement? parameters) =>
    parameters is { } p && p.TryGetProperty("text", out JsonElement tx) && tx.ValueKind == JsonValueKind.String
      ? tx.GetString() : null;

  private static string? Str(JsonElement? parameters, string name) =>
    parameters is { } p && p.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String
      ? el.GetString() : null;

  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [LibraryImport("user32.dll")]
  private static partial nint GetForegroundWindow();

  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [LibraryImport("user32.dll")]
  private static partial uint GetWindowThreadProcessId(nint hWnd, out int lpdwProcessId);

  internal static int ReadForegroundPid()
  {
    nint window = GetForegroundWindow();
    _ = GetWindowThreadProcessId(window, out int pid);
    return pid;
  }

  /// <summary>Brings the target window forward and verifies it arrived: restore it if it
  ///     is minimized, then activate it. A window that refuses to surface is named
  ///     honestly rather than followed by a blind dispatch.
  ///     <para>The activation is attempted and VERIFIED, never assumed. Windows refuses
  ///     <see cref="User32.SetForegroundWindow"/> unless the calling process already owns the
  ///     foreground or was handed permission, and attaching to the foreground thread's input
  ///     queue does not lift that on every desktop: measured here, the attach reports success
  ///     and the foreground does not move. So the read-back is the answer, and a caller that
  ///     gets a refusal is told the alternative that needs no foreground at all.</para>
  ///     </summary>
  internal static BrokerResponse? BringWindowForward(WindowTarget target)
  {
    nint window = target.Handle != 0 ? target.Handle : ForegroundWindowForPid(target.Pid);
    if (window == 0)
    {
      return BrokerResponse.Fail("app_not_found",
        $"no visible window belongs to pid {target.Pid}; nothing was dispatched.",
        "action_sent=false");
    }

    Restore(window);
    Activate(window);
    return GetForegroundWindow() == window
      ? null
      : BrokerResponse.Fail("foreground_required",
        $"the window id {window} of pid {target.Pid} would not come to the foreground",
        "action_sent=false");
  }

  /// <summary>Un-minimizes the window without activating it, which leaves the activation to
  ///     <see cref="Activate"/> and keeps the two effects separable.</summary>
  private static void Restore(nint window) =>
    _ = User32.SetWindowPos(window, 0, 0, 0, 0, 0,
      SetWindowPosFlags.SWP_NOMOVE | SetWindowPosFlags.SWP_NOSIZE
      | SetWindowPosFlags.SWP_NOZORDER | SetWindowPosFlags.SWP_SHOWWINDOW);

  /// <summary>Asks Windows to activate the window. The request is made with this thread's
  ///     input queue attached to the foreground thread's, which is the documented way to make
  ///     the call permissible; the caller verifies the result rather than trusting it, because
  ///     the attach succeeding does not mean the activation did.
  ///     <para>The attachment is undone in a finally block: a thread left attached to another
  ///     process's input queue receives that process's input for as long as it lives.</para>
  ///     </summary>
  private static void Activate(nint window)
  {
    uint foregroundThread = User32.GetWindowThreadProcessId(GetForegroundWindow(), out _);
    uint ownThread = Kernel32.GetCurrentThreadId();
    bool attached = foregroundThread != 0 && foregroundThread != ownThread
      && User32.AttachThreadInput(ownThread, foregroundThread, true);
    try
    {
      _ = User32.SetForegroundWindow(window);
    }
    finally
    {
      if (attached)
      {
        _ = User32.AttachThreadInput(ownThread, foregroundThread, false);
      }
    }
  }

  /// <summary>The window that currently holds the foreground.</summary>
  internal static nint ForegroundWindowHandle() => GetForegroundWindow();

  /// <summary>The foreground window handle, for tests that pin the window-level gate.</summary>
  internal static nint ForegroundWindowForTest() => GetForegroundWindow();

  /// <summary>The first visible top-level window owned by the pid; 0 when the process has
  ///     none.</summary>
  private static nint ForegroundWindowForPid(int pid)
  {
    nint found = 0;
    bool Handler(nint window, nint parameter)
    {
      _ = parameter;
      _ = GetWindowThreadProcessId(window, out int owner);
      if (owner != pid || !IsWindowVisible(window))
      {
        return true;
      }

      found = window;
      return false;
    }

    _ = EnumWindows(Handler, 0);
    return found;
  }

  /// <summary>The EnumWindows callback shape (true continues the enumeration).</summary>
  private delegate bool EnumWindowsProc(nint window, nint parameter);

  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [LibraryImport("user32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool EnumWindows(EnumWindowsProc callback, nint parameter);

  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [LibraryImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool IsWindowVisible(nint window);

};

/// <summary>Receipt vocabulary (spec 7): accepted only after a real dispatch; possibly_sent
///     only for real write ambiguity (hold_key key-down landed, key-up pending).</summary>
internal static class BrokerReceipt
{
  public const string Accepted = "accepted";
  public const string PossiblySent = "possibly_sent";
};
