using System.Collections.Frozen;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Exceptions;
using FlaUI.Core.Patterns;

namespace eThangAgent.ComputerUse.Host;

/// <summary>Real UIA element operations (task 18, R1): the dispatcher's element path
///     resolves the target from the broker's last-walk element cache and performs the
///     REAL pattern operation (Value/Invoke/SetFocus) through FlaUI. Every unsupported
///     pattern is an honest typed error - not_settable / not_selectable /
///     action_unavailable - never a faked receipt. Resolution failure answers
///     element_unavailable.</summary>
public sealed class UiaElementOps(Func<int, AutomationElement?> resolver, Func<int, int, int>? scrollableAt = null) : IElementBoundsResolver, IElementActionSink
{
  private readonly Func<int, AutomationElement?> _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));

  /// <summary>The point-to-region lookup, supplied by the observation surface that owns both
  ///     the UIA session and the element cache; null when this instance was built without
  ///     one, in which case a coordinate scroll falls back to the wheel.</summary>
  private readonly Func<int, int, int>? _scrollableAt = scrollableAt;

  /// <summary>The scrollable element behind a screen point, as an observation index: the
  ///     element at the point or its nearest scrollable ancestor. -1 when the point resolves
  ///     to no scrollable region.</summary>
  public bool TryResolveScrollableAt(int screenX, int screenY, out int element)
  {
    element = _scrollableAt?.Invoke(screenX, screenY) ?? -1;
    return element >= 0;
  }

  /// <summary>C3: resolves the element's bounds center through the UIA cache for the drag
  ///     path. False when the element is absent from the cache or its rectangle is empty
  ///     (the honest failure the dispatcher surfaces).</summary>
  public bool TryResolveBoundsCenter(int element, out int centerX, out int centerY)
  {
    centerX = 0;
    centerY = 0;
    AutomationElement? target = Resolve(element);
    if (target is null)
    {
      return false;
    }

    try
    {
      Rectangle bounds = target.BoundingRectangle;
      if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
      {
        return false;
      }

      centerX = bounds.X + (bounds.Width / 2);
      centerY = bounds.Y + (bounds.Height / 2);
      return true;
    }
    catch (ElementNotAvailableException)
    {
      return false;
    }
  }

  /// <summary>Fix round 5 (F1): the element click - UIA Invoke when the element
  ///     advertises it, Toggle as the honest pressable alternative, else the typed
  ///     action_unavailable. Never a coordinate click at guessed bounds.
  ///     <para>The refusal names the element's own box, which the caller supplies as the
  ///     already-rendered observe-row token: the host cannot compute it, because the box is
  ///     stated in the delivered raster's space and only the observation knows that space.
  ///     </para></summary>
  /// <param name="element">The element index the refusal names.</param>
  /// <param name="box">The element's box token exactly as an observe row renders it, or
  ///     null when the caller has no observation to take it from.</param>
  public BrokerResponse Invoke(int element, string? box)
  {
    AutomationElement? target = Resolve(element);
    if (target is null)
    {
      return ElementUnavailable(element);
    }

    try
    {
      if (target.Patterns.Invoke.TryGetPattern(out IInvokePattern? invoke))
      {
        invoke.Invoke();
        return BrokerResponse.Accepted();
      }

      if (target.Patterns.Toggle.TryGetPattern(out ITogglePattern? toggle))
      {
        toggle.Toggle();
        return BrokerResponse.Accepted();
      }

      return ClickRefusal(element, box,
        target.Patterns.SelectionItem.IsSupported || target.Patterns.ExpandCollapse.IsSupported);
    }
    catch (ElementNotAvailableException)
    {
      return ElementUnavailable(element);
    }
    catch (Exception ex) when (ex is FlaUIException or COMException)
    {
      return BrokerResponse.Fail("action_unavailable", $"element {element} rejected the invoke (UIA {ex.HResult}); nothing ran.");
    }
  }

  /// <summary>The refusal for an element that advertises neither Invoke nor Toggle, and so
  ///     cannot be clicked. It names one followable alternative and nothing else: an element
  ///     that opens a popup or is itself a selectable item is addressed by select_option,
  ///     which needs no coordinate at all.
  ///     <para>An element with neither pattern is addressed by a coordinate click, so the
  ///     message states the box that coordinate is read from. A message that names a
  ///     coordinate without stating it is advice the caller cannot follow, because the
  ///     bounds it refers to were never shown.</para>
  ///     <para>A caller that holds no box gets the reason rather than a fabricated one: the
  ///     refusal then says the box is unknown and asks for an observe, which is the step
  ///     that produces it.</para></summary>
  /// <param name="element">The element index the refusal names.</param>
  /// <param name="box">The element's box token as an observe row renders it, or null when
  ///     the caller has no observation to take it from.</param>
  /// <param name="hasSelectionPattern">True when the element advertises SelectionItem or
  ///     ExpandCollapse, so select_option can address it.</param>
  internal static BrokerResponse ClickRefusal(int element, string? box, bool hasSelectionPattern)
  {
    string head = $"element {element} advertises no invoke/toggle pattern, so it cannot be clicked; nothing ran. ";
    return hasSelectionPattern
      ? BrokerResponse.Fail("action_unavailable",
        head + "It does advertise a selection pattern, so select_option is the action that addresses it: "
        + "select_option selects the named option through that pattern and needs no coordinate.")
      : BrokerResponse.Fail("action_unavailable", CoordinateAdvice(head, box));
  }

  /// <summary>The coordinate fallback an element with no selection pattern is left with, stated
  ///     with the box the coordinate is read from. A caller that supplied no box is told to
  ///     observe rather than handed a coordinate it was never shown.</summary>
  /// <param name="head">The refusal's opening sentence, shared with the selection branch.</param>
  /// <param name="box">The element's box token, or null when the caller holds none.</param>
  private static string CoordinateAdvice(string head, string? box) => box is { Length: > 0 }
    ? head + $"It advertises no selection pattern either, so a coordinate click is the way in: click a coordinate inside its {box}, "
      + "read off the observation that box came from - the box is in the same space a coordinate target accepts, so no conversion is needed."
    : head + "It advertises no selection pattern either, so a coordinate click is the way in, but this call carried no box for the element: "
      + "observe the window first, then click a coordinate inside the box its row states.";

  /// <summary>Fix round 5 (F3): the element scroll - the UIA ScrollPattern when the
  ///     element supports it (per-page Scroll with the direction's sign), else the
  ///     honest action_unavailable.</summary>
  public BrokerResponse Scroll(int element, string direction, int pages)
  {
    AutomationElement? target = Resolve(element);
    if (target is null)
    {
      return ElementUnavailable(element);
    }

    if (!target.Patterns.Scroll.TryGetPattern(out IScrollPattern? scroll))
    {
      return BrokerResponse.Fail("action_unavailable",
        $"element {element} exposes no UIA Scroll pattern; nothing scrolled. " +
        "Scroll the window instead with a coordinate target over the region, or focus a control inside it and press PageDown.");
    }

    try
    {
      ScrollAmount vertical = direction == "up" ? ScrollAmount.LargeIncrement : ScrollAmount.LargeDecrement;
      for (int page = 0; page < Math.Max(1, pages); page++)
      {
        scroll.Scroll(ScrollAmount.NoAmount, vertical);
      }

      return BrokerResponse.Accepted();
    }
    catch (ElementNotAvailableException)
    {
      return ElementUnavailable(element);
    }
    catch (Exception ex) when (ex is FlaUIException or COMException)
    {
      return BrokerResponse.Fail("action_unavailable", $"element {element} rejected the scroll (UIA {ex.HResult}); nothing scrolled.");
    }
    catch (InvalidOperationException ex)
    {
      return BrokerResponse.Fail("action_unavailable", $"element {element} cannot scroll in that direction: {ex.Message}");
    }
  }

  /// <summary>Scrolls the element's region by a percentage of its content through
  ///     SetScrollPercent, which positions the region exactly. The new position is read
  ///     back, so a region that could not move (already at the end, or a pattern that
  ///     ignores the request) is a typed refusal rather than a claimed scroll.</summary>
  public BrokerResponse ScrollPercent(int element, string direction, int percent)
  {
    AutomationElement? target = Resolve(element);
    if (target is null)
    {
      return ElementUnavailable(element);
    }

    if (!target.Patterns.Scroll.TryGetPattern(out IScrollPattern? scroll))
    {
      return BrokerResponse.Fail("action_unavailable",
        $"element {element} exposes no UIA Scroll pattern, so a percentage scroll cannot be positioned; nothing scrolled. "
        + "Scroll a region that carries the pattern, or use a coordinate target to wheel over it.");
    }

    try
    {
      double before = scroll.VerticalScrollPercent.ValueOrDefault;
      if (before < 0)
      {
        return BrokerResponse.Fail("action_unavailable",
          $"element {element} reports no vertical scroll position, so a percentage of its content is not known; nothing scrolled.");
      }

      double delta = direction == "up" ? -percent : percent;
      double requested = Math.Clamp(before + delta, 0, 100);
      scroll.SetScrollPercent(ScrollPatternConstants.NoScroll, requested);
      return SettleScroll(element, direction, percent, before, requested,
        () => scroll.VerticalScrollPercent.ValueOrDefault, Thread.Sleep);
    }
    catch (ElementNotAvailableException)
    {
      return ElementUnavailable(element);
    }
    catch (Exception ex) when (ex is FlaUIException or COMException)
    {
      return BrokerResponse.Fail("action_unavailable", $"element {element} rejected the percentage scroll (UIA {ex.HResult}); nothing scrolled.");
    }
  }

  /// <summary>Reads the scroll position back until it reflects the request, or until the
  ///     settle window is spent. A browser publishes its new scroll position asynchronously,
  ///     so a single read taken immediately after SetScrollPercent reports the OLD position
  ///     and turns a scroll that worked into a claimed failure. A region that genuinely
  ///     cannot move (already at that end of its content) is still the honest refusal.</summary>
  /// <param name="element">The element index the refusal names.</param>
  /// <param name="direction">The direction the caller asked for, for the message.</param>
  /// <param name="percent">The percentage the caller asked for, for the message.</param>
  /// <param name="before">The position read before the request.</param>
  /// <param name="requested">The absolute position the request asked for.</param>
  /// <param name="read">Reads the region's current vertical position.</param>
  /// <param name="wait">Waits the given span before the next read.</param>
  internal static BrokerResponse SettleScroll(int element, string direction, int percent,
      double before, double requested, Func<double> read, Action<TimeSpan> wait)
  {
    ArgumentNullException.ThrowIfNull(read);
    ArgumentNullException.ThrowIfNull(wait);
    double observed = before;
    for (int attempt = 0; attempt <= ScrollSettleAttempts; attempt++)
    {
      if (attempt > 0)
      {
        wait(ScrollSettlePoll);
      }

      try
      {
        observed = read();
      }
      catch (ElementNotAvailableException)
      {
        return ElementUnavailable(element);
      }

      if (Math.Abs(observed - before) >= 0.5 || Math.Abs(requested - before) < 0.5)
      {
        return BrokerResponse.Accepted();
      }
    }

    string way = direction == "up" ? "up" : "down";
    return BrokerResponse.Fail("action_unavailable",
      $"element {element} was asked to move {percent}% {way} and still reads {observed:0.#}%: it did not move, so nothing scrolled. "
      + "A region already at that end of its content does not move; read its scroll= position first.");
  }

  /// <summary>How many times the scroll read-back follows a request before the region is
  ///     reported as not moved: the first read plus <see cref="ScrollSettleAttempts"/> retries.</summary>
  internal const int ScrollSettleAttempts = 10;

  /// <summary>The wait between scroll read-backs.</summary>
  internal static readonly TimeSpan ScrollSettlePoll = TimeSpan.FromMilliseconds(50);
  public BrokerResponse Focus(int element)
  {
    AutomationElement? target = Resolve(element);
    return target is null ? ElementUnavailable(element) : TrySetFocus(target, element);
  }

  /// <summary>Sets the element's value and then READS IT BACK: the Value pattern accepts
  ///     a write without applying it for controls that render their own text (native
  ///     spinners, segmented date fields, some combo boxes), so a receipt that only
  ///     reports the write was sent claims an effect nobody observed. The read-back is
  ///     retried for a bounded window, because a control that does apply the write may
  ///     publish it asynchronously. A value that never took is the honest not_settable
  ///     refusal naming what was written and what the element holds.</summary>
  public BrokerResponse SetValue(int element, string text)
  {
    AutomationElement? target = Resolve(element);
    if (target is null)
    {
      return ElementUnavailable(element);
    }

    if (!target.Patterns.Value.TryGetPattern(out IValuePattern? valuePattern))
    {
      return BrokerResponse.Fail("not_settable", $"element {element} does not support the UIA Value pattern; nothing was changed.");
    }

    try
    {
      valuePattern.SetValue(text);
    }
    catch (ElementNotAvailableException)
    {
      return ElementUnavailable(element);
    }
    catch (InvalidOperationException ex)
    {
      return BrokerResponse.Fail("not_settable", $"element {element} rejected the value: {ex.Message}");
    }
    catch (Exception ex) when (ex is FlaUIException or COMException)
    {
      return BrokerResponse.Fail("not_settable", $"element {element} rejected the value (UIA {ex.HResult}).");
    }

    return SettleValue(element, text, () => valuePattern.Value.ValueOrDefault, Thread.Sleep);
  }

  /// <summary>Reads the value back until it matches what was written, or until the settle
  ///     window is spent. A pure function over the read and the wait, so the loop's bound and
  ///     its ending are observable without a live element and without a wall clock.</summary>
  /// <param name="element">The element index the refusal names.</param>
  /// <param name="written">The value the write carried.</param>
  /// <param name="read">Reads the element's current value, or null when it has none.</param>
  /// <param name="wait">Waits the given span before the next read.</param>
  internal static BrokerResponse SettleValue(int element, string written, Func<string?> read,
      Action<TimeSpan> wait)
  {
    ArgumentNullException.ThrowIfNull(read);
    ArgumentNullException.ThrowIfNull(wait);
    string? observed = null;
    for (int attempt = 0; attempt <= ValueSettleAttempts; attempt++)
    {
      if (attempt > 0)
      {
        wait(ValueSettlePoll);
      }

      try
      {
        observed = read();
      }
      catch (ElementNotAvailableException)
      {
        return ElementUnavailable(element);
      }

      if (string.Equals(observed, written, StringComparison.Ordinal))
      {
        return BrokerResponse.Accepted();
      }
    }

    return BrokerResponse.Fail("not_settable",
      $"element {element} was sent the value '{written}' and still reads '{observed ?? "(no value)"}': the control does not apply a Value write (native spinners and segmented fields render their own text). "
      + "Focus the field and type into it instead.");
  }

  /// <summary>How many times the read-back follows a write before the value is reported as
  ///     not taken: the first read plus <see cref="ValueSettleAttempts"/> retries.</summary>
  internal const int ValueSettleAttempts = 10;

  /// <summary>The wait between read-back attempts.</summary>
  internal static readonly TimeSpan ValueSettlePoll = TimeSpan.FromMilliseconds(50);

  /// <summary>The whole settle window: <see cref="ValueSettleAttempts"/> waits of
  ///     <see cref="ValueSettlePoll"/>, and the ceiling on how long a write is observed.</summary>
  internal static readonly TimeSpan ValueSettleBound = ValueSettlePoll * ValueSettleAttempts;

  /// <summary>Selects the named option on a combo box, list, or option group: the target
  ///     itself when it is a selectable item, otherwise the matching option inside the popup
  ///     it expands. Every message and the resolution order live in
  ///     <see cref="SelectOptionCore"/>; this method only adapts a real element onto it.</summary>
  public BrokerResponse SelectOption(int element, string value)
  {
    AutomationElement? target = Resolve(element);
    if (target is null)
    {
      return ElementUnavailable(element);
    }

    try
    {
      return SelectOptionCore.Select(element, value, new UiaSelectableSurface(target));
    }
    catch (ElementNotAvailableException)
    {
      return ElementUnavailable(element);
    }
    catch (Exception ex) when (ex is FlaUIException or COMException)
    {
      return BrokerResponse.Fail("not_selectable", $"element {element} rejected the selection (UIA {ex.HResult}); nothing was selected.");
    }
  }
  public BrokerResponse PerformAction(int element, string actionName)
  {
    AutomationElement? target = Resolve(element);
    if (target is null)
    {
      return ElementUnavailable(element);
    }

    // I7: membership-checked honest dispatch - ONLY run the pattern the element actually
    // supports AND the model requested. No fallback substitution: a named action the element
    // does not advertise fails action_unavailable naming the action, never a wrong receipt.
    try
    {
      return RunAction(target, element, actionName);
    }
    catch (ElementNotAvailableException)
    {
      return ElementUnavailable(element);
    }
    catch (Exception ex) when (ex is FlaUIException or COMException)
    {
      return BrokerResponse.Fail("action_unavailable",
        $"element {element} rejected action '{actionName}' (UIA {ex.HResult}); nothing ran.");
    }
  }

  /// <summary>The pattern dispatch: only run the pattern the element actually supports
  ///     AND the model requested; an unadvertised action is the typed refusal.</summary>
  private static BrokerResponse RunAction(AutomationElement target, int element, string actionName) =>
    PatternRunners.TryGetValue(PatternFor(actionName, Advertised(target)), out Func<AutomationElement, string, BrokerResponse>? run)
      ? run(target, actionName)
      : BrokerResponse.Fail("action_unavailable",
        $"element {element} does not support the requested action '{actionName}'; nothing ran.");

  /// <summary>The one call each pattern makes when it runs.</summary>
  private static readonly FrozenDictionary<ElementPattern, Func<AutomationElement, string, BrokerResponse>> PatternRunners =
    new Dictionary<ElementPattern, Func<AutomationElement, string, BrokerResponse>>
    {
      [ElementPattern.Invoke] = static (target, _) =>
        target.Patterns.Invoke.TryGetPattern(out IInvokePattern? invoke) ? Ran(() => invoke.Invoke()) : NotAdvertised(),
      [ElementPattern.Toggle] = static (target, _) =>
        target.Patterns.Toggle.TryGetPattern(out ITogglePattern? toggle) ? Ran(toggle.Toggle) : NotAdvertised(),
      [ElementPattern.ExpandCollapse] = static (target, actionName) =>
        target.Patterns.ExpandCollapse.TryGetPattern(out IExpandCollapsePattern? expandCollapse)
          ? RunExpandCollapse(expandCollapse, actionName)
          : NotAdvertised(),
      [ElementPattern.Select] = static (target, _) =>
        target.Patterns.SelectionItem.TryGetPattern(out ISelectionItemPattern? selectionItem)
          ? Ran(selectionItem.Select)
          : NotAdvertised(),
    }.ToFrozenDictionary();

  /// <summary>Runs one pattern call and answers the accepted receipt.</summary>
  private static BrokerResponse Ran(Action patternCall)
  {
    patternCall();
    return BrokerResponse.Accepted();
  }

  /// <summary>The refusal for a pattern that stopped being advertised between the probe and
  ///     the call: the element changed under us, so nothing ran.</summary>
  private static BrokerResponse NotAdvertised() =>
    BrokerResponse.Fail("action_unavailable", "the element stopped advertising that pattern before it could run; nothing ran.");

  /// <summary>The patterns a named action may be carried out through, in the order they are
  ///     tried: press, invoke and click fall back to Toggle, which is the other honest way to
  ///     press a control. An action outside the vocabulary, or one whose patterns the element
  ///     does not advertise, answers <see cref="ElementPattern.None"/> - the typed refusal.</summary>
  /// <param name="actionName">The action the caller named.</param>
  /// <param name="advertised">The patterns the element advertises.</param>
  internal static ElementPattern PatternFor(string actionName, ElementPatterns advertised)
  {
    if (!ActionPatterns.TryGetValue(actionName, out ElementPattern[]? candidates))
    {
      return ElementPattern.None;
    }

    ElementPattern? first = candidates
      .Where(candidate => advertised.HasFlag(PatternFlag(candidate)))
      .Select(candidate => (ElementPattern?)candidate)
      .FirstOrDefault();
    return first ?? ElementPattern.None;
  }

  /// <summary>The flag each pattern is advertised under.</summary>
  private static ElementPatterns PatternFlag(ElementPattern pattern) => pattern switch
  {
    ElementPattern.Invoke => ElementPatterns.Invoke,
    ElementPattern.Toggle => ElementPatterns.Toggle,
    ElementPattern.ExpandCollapse => ElementPatterns.ExpandCollapse,
    ElementPattern.Select => ElementPatterns.SelectionItem,
    ElementPattern.None => ElementPatterns.None,
    _ => ElementPatterns.None,
  };

  /// <summary>The patterns each named action may run, most specific first.</summary>
  private static readonly FrozenDictionary<string, ElementPattern[]> ActionPatterns =
    new Dictionary<string, ElementPattern[]>(StringComparer.Ordinal)
    {
      ["press"] = [ElementPattern.Invoke, ElementPattern.Toggle],
      ["invoke"] = [ElementPattern.Invoke, ElementPattern.Toggle],
      ["click"] = [ElementPattern.Invoke, ElementPattern.Toggle],
      ["toggle"] = [ElementPattern.Toggle],
      ["expand"] = [ElementPattern.ExpandCollapse],
      ["collapse"] = [ElementPattern.ExpandCollapse],
      ["open"] = [ElementPattern.ExpandCollapse],
      ["select"] = [ElementPattern.Select],
    }.ToFrozenDictionary(StringComparer.Ordinal);

  /// <summary>The patterns an element advertises, as the flags the action dispatch reads.</summary>
  private static ElementPatterns Advertised(AutomationElement target)
  {
    ElementPatterns patterns = ElementPatterns.None;
    patterns |= target.Patterns.Invoke.IsSupported ? ElementPatterns.Invoke : ElementPatterns.None;
    patterns |= target.Patterns.Toggle.IsSupported ? ElementPatterns.Toggle : ElementPatterns.None;
    patterns |= target.Patterns.ExpandCollapse.IsSupported ? ElementPatterns.ExpandCollapse : ElementPatterns.None;
    patterns |= target.Patterns.SelectionItem.IsSupported ? ElementPatterns.SelectionItem : ElementPatterns.None;
    return patterns;
  }

  private static BrokerResponse RunExpandCollapse(IExpandCollapsePattern expandCollapse, string actionName)
  {
    if (actionName == "collapse")
    {
      expandCollapse.Collapse();
    }
    else
    {
      expandCollapse.Expand();
    }

    return BrokerResponse.Accepted();
  }

  public BrokerResponse SelectText(int element)
  {
    AutomationElement? target = Resolve(element);
    if (target is null)
    {
      return ElementUnavailable(element);
    }

    if (!target.Patterns.Text.IsSupported)
    {
      return BrokerResponse.Fail("not_selectable", $"element {element} exposes no UIA Text pattern; no selection was made.");
    }

    // The UIA Text pattern exposes no client-side selection shaping: its ranges are
    // read-only over this surface. Honest refusal.
    return BrokerResponse.Fail("not_selectable", $"element {element}'s text pattern is read-only over UIA; selection is unavailable.");
  }

  private AutomationElement? Resolve(int element) => _resolver(element);

  private static BrokerResponse ElementUnavailable(int element) =>
    BrokerResponse.Fail("element_unavailable", $"element {element} is not in the broker's latest observation; observe first.");

  private static BrokerResponse TrySetFocus(AutomationElement target, int element)
  {
    try
    {
      target.Focus();
      WaitFocusLands(target);
      return BrokerResponse.Accepted();
    }
    catch (ElementNotAvailableException)
    {
      return ElementUnavailable(element);
    }
    catch (Exception ex) when (ex is FlaUIException or COMException)
    {
      return BrokerResponse.Fail("internal", $"SetFocus failed (UIA {ex.HResult}).", "action_sent=false");
    }
  }

  /// <summary>UIA SetFocus returns before the Win32 focus state (GetGUIThreadInfo)
  ///     reflects the move - and targeted delivery reads exactly that state, so a
  ///     delivery racing the settle posts its characters to the stale focus target.
  ///     Event-driven settle (R5.1): a focus-changed event handler signals when the
  ///     element's native window becomes the focused window, bounded by a timeout -
  ///     best-effort: an element without a native handle, or a focus that never
  ///     lands within the bound, proceeds unchanged (delivery falls back to the
  ///     foreground window as before).</summary>
  private static void WaitFocusLands(AutomationElement target)
  {
    nint nativeWindow;
    try
    {
      nativeWindow = target.Properties.NativeWindowHandle.ValueOrDefault;
    }
    catch (Exception ex) when (ex is FlaUIException or COMException)
    {
      return; // the element went stale between focus and read; nothing to settle
    }

    if (nativeWindow == 0)
    {
      return;
    }

    TaskCompletionSource landed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    FlaUI.Core.AutomationBase automation = target.Automation;
    FlaUI.Core.EventHandlers.FocusChangedEventHandlerBase handler = automation.RegisterFocusChangedEvent(OnFocusChanged);
    try
    {
      landed.Task.WaitAsync(FocusSettleBound, CancellationToken.None).GetAwaiter().GetResult();
    }
    catch (TimeoutException)
    {
      // The focus never landed within the bound: deliver as before.
    }
    finally
    {
      automation.UnregisterFocusChangedEvent(handler);
    }

    void OnFocusChanged(AutomationElement focused)
    {
      try
      {
        if (focused.Properties.NativeWindowHandle.ValueOrDefault == nativeWindow)
        {
          _ = landed.TrySetResult();
        }
      }
      catch (Exception ex) when (ex is FlaUIException or COMException)
      {
        // A stale sender mid-handshake cannot signal the wait.
      }
    }
  }

  /// <summary>Adapts one real element onto <see cref="ISelectableSurface"/>: the three
  ///     pattern probes the walker already performs, the popup's named options, and the
  ///     read-back the receipt reports.</summary>
  internal sealed class UiaSelectableSurface(AutomationElement target) : ISelectableSurface
  {
    public bool SupportsSelectionItem => target.Patterns.SelectionItem.IsSupported;

    public bool SupportsExpandCollapse => target.Patterns.ExpandCollapse.IsSupported;

    /// <summary>The advertised pattern names a refusal names; read only when a refusal
    ///     needs them.</summary>
    public IReadOnlyList<string> SupportedPatterns =>
      [.. target.GetSupportedPatterns().Select(static pattern => pattern.Name)];

    public void Select()
    {
      if (target.Patterns.SelectionItem.TryGetPattern(out ISelectionItemPattern? selection))
      {
        selection.Select();
      }
    }

    /// <summary>Opens the popup. A control that advertises the pattern and then refuses -
    ///     which is what a browser's select does when it is not the focused control - answers
    ///     false instead of throwing out of the broker's dispatch boundary.</summary>
    public bool Expand() => Run(static pattern => pattern.Expand());

    /// <summary>Closes the popup, answering false when the control refused.</summary>
    public bool Collapse() => Run(static pattern => pattern.Collapse());

    private bool Run(Action<IExpandCollapsePattern> call)
    {
      if (!target.Patterns.ExpandCollapse.TryGetPattern(out IExpandCollapsePattern? expandCollapse))
      {
        return false;
      }

      try
      {
        call(expandCollapse);
        return true;
      }
      catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException or FlaUIException or COMException)
      {
        return false;
      }
    }

    /// <summary>The window class a Win32 combo box puts its option list in. The list is a
    ///     SEPARATE top-level window of the same process, shown while the control is expanded,
    ///     so it is never a descendant of the control.</summary>
    private const string ComboListClassName = "ComboLBox";

    /// <summary>The options the popup carries: every descendant advertising SelectionItem,
    ///     the list child's own children for the frameworks that keep their items under one,
    ///     and - for a native combo box, whose option list is a separate top-level window -
    ///     the items of the popup window the control opened.</summary>
    public IReadOnlyList<(string Name, Action Select)> NamedOptions()
    {
      // Both sources are consulted, not one as a fallback for the other: a control can carry
      // a child of its own (a combo box's edit) and still keep its options in a separate
      // popup window, so a non-empty descendant list says nothing about where the options are.
      AutomationElement[] candidates = [.. OptionsUnder(target), .. PopupItems()];

      List<(string Name, Action Select)> named = [];
      foreach (AutomationElement option in candidates)
      {
        if (ReadOptionName(option) is { Length: > 0 } name && IsSelectable(option))
        {
          named.Add((name, () => SelectItem(option)));
        }
      }

      return named;
    }

    /// <summary>An option's name, or null when the element cannot report one. A popup item
    ///     that went away between being listed and being read reports no name at all, and an
    ///     option nobody can name is one nobody can ask for.</summary>
    private static string? ReadOptionName(AutomationElement option)
    {
      try
      {
        return option.Name;
      }
      catch (Exception ex) when (ex is ElementNotAvailableException or FlaUIException or COMException)
      {
        return null;
      }
    }

    /// <summary>True when the element advertises SelectionItem. A stale item that cannot
    ///     answer is not selectable.</summary>
    private static bool IsSelectable(AutomationElement option)
    {
      try
      {
        return option.Patterns.SelectionItem.IsSupported;
      }
      catch (Exception ex) when (ex is ElementNotAvailableException or FlaUIException or COMException)
      {
        return false;
      }
    }

    /// <summary>Selects one option, containing the refusal: an option that went away between
    ///     being listed and being chosen is a selection that did not happen, not a fault that
    ///     escapes the broker's dispatch boundary.</summary>
    private static void SelectItem(AutomationElement option)
    {
      try
      {
        if (option.Patterns.SelectionItem.TryGetPattern(out ISelectionItemPattern? selection))
        {
          selection.Select();
        }
      }
      catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException or FlaUIException or COMException)
      {
        // The option is gone: the read-back that follows reports what the control holds.
      }
    }

    private static AutomationElement[] OptionsUnder(AutomationElement target)
    {
      AutomationElement[] descendants = target.FindAllDescendants();
      if (descendants.Length > 0)
      {
        return descendants;
      }

      AutomationElement? list = target.FindFirstChild(target.ConditionFactory.ByControlType(ControlType.List));
      return list is null ? [] : list.FindAllChildren();
    }

    /// <summary>The items of the option-list window this control opened, or an empty set.
    ///     <para>A Win32 combo box shows its options in a ComboLBox window of its own process
    ///     rather than inside its own subtree, so a search of the control's descendants finds
    ///     nothing there however the control is expanded - the options are simply not in that
    ///     tree. The popup is found through the Win32 window enumeration and matched by
    ///     process, which is what keeps one application's open list from being read on
    ///     another's behalf.</para>
    ///     <para>The window is wrapped by HANDLE rather than reached through the desktop's
    ///     element tree: a ComboLBox window is not a child of the desktop in the UIA control
    ///     view, so the tree cannot see it even though the window is on screen.</para>
    ///     </summary>
    private AutomationElement[] PopupItems()
    {
      try
      {
        int pid = target.Properties.ProcessId.ValueOrDefault;
        foreach (FileDialogCandidate window in WindowFacts.TopLevelWindows())
        {
          if (!string.Equals(window.ClassName, ComboListClassName, StringComparison.Ordinal)
              || window.Pid != pid)
          {
            continue;
          }

          AutomationElement? list = target.Automation.FromHandle(window.Handle);
          AutomationElement[] items = list is null ? [] : list.FindAllChildren();
          if (items.Length > 0)
          {
            return items;
          }
        }
      }
      catch (Exception ex) when (ex is ElementNotAvailableException or FlaUIException or COMException)
      {
        // The popup closed between the expand and the search: no options to report.
      }

      return [];
    }

    /// <summary>Writes the option name through the control's own Value pattern: the write
    ///     that moves a combo box whose popup selection it ignores. False when the control has
    ///     no Value pattern or refused the write.</summary>
    public bool TryWriteValue(string value)
    {
      if (!target.Patterns.Value.TryGetPattern(out IValuePattern? valuePattern))
      {
        return false;
      }

      try
      {
        valuePattern.SetValue(value);
        return true;
      }
      catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException or FlaUIException or COMException)
      {
        return false;
      }
    }

    /// <summary>What the control reads now: its Value pattern when it has one, otherwise the
    ///     name of the option that is selected, otherwise null - a control that exposes
    ///     neither is reported as having no readable value rather than as a success.</summary>
    public string? ReadValue()
    {
      try
      {
        if (target.Patterns.Value.TryGetPattern(out IValuePattern? valuePattern))
        {
          return valuePattern.Value.ValueOrDefault;
        }

        foreach (AutomationElement candidate in OptionsUnder(target))
        {
          if (candidate.Patterns.SelectionItem.TryGetPattern(out ISelectionItemPattern? selection)
              && selection.IsSelected.ValueOrDefault)
          {
            return candidate.Name ?? string.Empty;
          }
        }
      }
      catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException or FlaUIException or COMException)
      {
        // The control or its popup went away mid-read: it exposes no readable value now.
      }

      return null;
    }
  }
  /// <summary>Upper bound on the post-focus settle wait.</summary>
  private static readonly TimeSpan FocusSettleBound = TimeSpan.FromMilliseconds(500);
}
