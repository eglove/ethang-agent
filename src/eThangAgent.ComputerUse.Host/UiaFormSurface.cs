using System.Globalization;
using System.Text.Json;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Exceptions;
using FlaUI.Core.Patterns;

namespace eThangAgent.ComputerUse.Host;

/// <summary>Adapts one window's latest walk onto <see cref="IFormSurface"/>: each field's
///     element resolved from the broker's element cache, the write through the same
///     set_value path a standalone set_value uses, the selection through
///     <see cref="SelectOptionCore"/>, the toggle through the element's own Toggle pattern,
///     and the closing scan over the cached window root.</summary>
internal sealed class UiaFormSurface : IFormSurface
{
  private readonly Func<int, AutomationElement?> _resolve;
  private readonly AutomationElement? _root;
  private readonly Func<string, string?> _type;

  /// <summary>Wraps the window's latest walk: the element resolver the other element ops
  ///     use, the walk's root for the closing scan, and the keyboard hook the 'type' action
  ///     delivers through.</summary>
  /// <param name="resolve">Resolves an observation index to its live element.</param>
  /// <param name="root">The window root of that same walk, or null when none was walked.
  ///     </param>
  /// <param name="type">Sends text to the focused control; null when the text was sent.
  ///     </param>
  internal UiaFormSurface(Func<int, AutomationElement?> resolve, AutomationElement? root,
      Func<string, string?> type)
  {
    _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
    _root = root;
    _type = type ?? throw new ArgumentNullException(nameof(type));
  }

  /// <summary>Writes the value through the element's Value pattern and reads it back over
  ///     the same settle window a standalone set_value uses, so a write the control did not
  ///     take is the typed refusal rather than a reported success.</summary>
  public BrokerResponse Apply(FormField field, string value)
  {
    AutomationElement? target = Resolve(field);
    if (target is null)
    {
      return Unavailable(field);
    }

    if (!target.Patterns.Value.TryGetPattern(out IValuePattern? valuePattern))
    {
      return BrokerResponse.Fail("not_settable",
        $"field {field.Position} (element {field.Element}) addresses a control that does not support the UIA Value pattern; nothing was changed. "
        + "A control with no Value pattern is filled by focusing it and typing, which is the 'type' field action.");
    }

    try
    {
      valuePattern.SetValue(value);
    }
    catch (ElementNotAvailableException)
    {
      return Unavailable(field);
    }
    catch (Exception ex) when (ex is FlaUIException or System.Runtime.InteropServices.COMException)
    {
      return BrokerResponse.Fail("not_settable", $"field {field.Position} (element {field.Element}) was refused the value (UIA {ex.HResult}); nothing was changed.");
    }

    return UiaElementOps.SettleValue(field.Element, value, () => valuePattern.Value.ValueOrDefault, Thread.Sleep);
  }

  /// <summary>Focuses the control and types into it: the path a control without a Value
  ///     pattern is filled through. A control that carries one is cleared first, so typing
  ///     into a field that already holds text appends nothing to it. The text is delivered
  ///     through the dispatcher's own keyboard hook, which the caller supplies, so this
  ///     surface never injects input on its own.</summary>
  public BrokerResponse Type(FormField field, string value)
  {
    AutomationElement? target = Resolve(field);
    if (target is null)
    {
      return Unavailable(field);
    }

    try
    {
      target.Focus();
      if (target.Patterns.Value.TryGetPattern(out IValuePattern? valuePattern))
      {
        valuePattern.SetValue(string.Empty);
      }
    }
    catch (ElementNotAvailableException)
    {
      return Unavailable(field);
    }
    catch (Exception ex) when (ex is FlaUIException or System.Runtime.InteropServices.COMException)
    {
      return BrokerResponse.Fail("not_settable", $"field {field.Position} (element {field.Element}) could not be focused (UIA {ex.HResult}); nothing was typed.");
    }

    return _type(value) is { Length: > 0 } failure
      ? BrokerResponse.Fail("internal", $"field {field.Position} (element {field.Element}) was focused but the text could not be sent: {failure} nothing was typed.", "action_sent=false")
      : BrokerResponse.Accepted();
  }

  /// <summary>Selects the named option through the same resolution order a standalone
  ///     select_option uses.</summary>
  public BrokerResponse SelectOption(FormField field, string value)
  {
    AutomationElement? target = Resolve(field);
    if (target is null)
    {
      return Unavailable(field);
    }

    try
    {
      return SelectOptionCore.Select(field.Element, value, new UiaElementOps.UiaSelectableSurface(target));
    }
    catch (ElementNotAvailableException)
    {
      return Unavailable(field);
    }
    catch (InvalidOperationException)
    {
      return NotSelectable(field, value);
    }
    catch (Exception ex) when (ex is FlaUIException or System.Runtime.InteropServices.COMException)
    {
      return BrokerResponse.Fail("not_selectable",
        $"field {field.Position} (element {field.Element}) was refused the selection ({ex.GetType().Name} UIA {ex.HResult}: {ex.Message}); nothing was selected.");
    }
  }

  /// <summary>The refusal for a control whose selection pattern refuses to open: the popup it
  ///     would list its options from cannot be expanded, so no option name can be matched
  ///     against it. A control that reports this is one the caller has to open itself.</summary>
  private static BrokerResponse NotSelectable(FormField field, string value) =>
    BrokerResponse.Fail("not_selectable",
      $"field {field.Position} (element {field.Element}) was asked to select '{value}' and its control refused to open the popup the options are listed from; nothing was selected. "
      + "Observe the window, click the control to open it, and address the option it shows.");

  /// <summary>Sets the toggle state through the element's own Toggle pattern: the state is
  ///     read first, so a control already in the requested state is not flipped out of it,
  ///     and read again after, so the receipt states what the control holds.</summary>
  public BrokerResponse Check(FormField field, string state)
  {
    AutomationElement? target = Resolve(field);
    if (target is null)
    {
      return Unavailable(field);
    }

    if (!target.Patterns.Toggle.TryGetPattern(out ITogglePattern? toggle))
    {
      return BrokerResponse.Fail("action_unavailable",
        $"field {field.Position} (element {field.Element}) addresses a control that advertises no Toggle pattern, so '{state}' cannot be applied to it; nothing was changed. "
        + "check and uncheck act on a check box, a radio button, or a toggle button; a text field is filled with set_value or type, and a list or combo box with select_option.");
    }

    try
    {
      return ToggleTo(field, state, toggle);
    }
    catch (ElementNotAvailableException)
    {
      return Unavailable(field);
    }
    catch (Exception ex) when (ex is FlaUIException or System.Runtime.InteropServices.COMException)
    {
      return BrokerResponse.Fail("action_unavailable", $"field {field.Position} (element {field.Element}) rejected the toggle (UIA {ex.HResult}); nothing was changed.");
    }
  }

  /// <summary>Flips the control only when it does not already read the requested state, then
  ///     reads the state back and refuses when it did not land.</summary>
  private static BrokerResponse ToggleTo(FormField field, string state, ITogglePattern toggle)
  {
    bool wanted = state == "check";
    ToggleState before = toggle.ToggleState.ValueOrDefault;
    if (Matches(before, wanted))
    {
      return BrokerResponse.Selected(StateText(before));
    }

    toggle.Toggle();
    ToggleState after = toggle.ToggleState.ValueOrDefault;
    return Matches(after, wanted)
      ? BrokerResponse.Selected(StateText(after))
      : BrokerResponse.Fail("action_unavailable",
        $"field {field.Position} (element {field.Element}) was asked to {state} and reads '{StateText(after)}' instead: the toggle did not take, so this is not a success. "
        + "The control may be driven by its own model rather than by the Toggle pattern; observe again to see what it carries now.");
  }

  /// <summary>True when the control's state is the one the caller asked for. An
  ///     indeterminate control is neither checked nor unchecked, so it matches neither.
  ///     </summary>
  private static bool Matches(ToggleState state, bool wanted) =>
    state == (wanted ? ToggleState.On : ToggleState.Off);

  private static string StateText(ToggleState state) => state switch
  {
    ToggleState.On => "checked",
    ToggleState.Off => "unchecked",
    ToggleState.Indeterminate => "indeterminate",
    _ => "unreadable",
  };

  /// <summary>The closing scan: one pass over the window root's descendants, keeping every
  ///     editable control that reads empty. The selector is the role-and-name form a target
  ///     accepts, so the caller can address an omitted control with no further observation.
  ///     The box is window-relative, which the line states.
  ///     </summary>
  public IReadOnlyList<(string Selector, string Box)> EmptyEditableControls()
  {
    if (_root is null)
    {
      return [];
    }

    Rectangle window;
    AutomationElement[] candidates;
    try
    {
      window = _root.BoundingRectangle;
      candidates = _root.FindAllDescendants();
    }
    catch (Exception ex) when (ex is ElementNotAvailableException or FlaUIException or System.Runtime.InteropServices.COMException)
    {
      return [];
    }

    List<(string Selector, string Box)> empty = [];
    foreach (AutomationElement candidate in candidates)
    {
      if (EmptyRow(candidate, window) is { } row)
      {
        empty.Add(row);
      }
    }

    return empty;
  }

  /// <summary>One candidate's row, or null when it is not an editable control that reads
  ///     empty. A control with no accessible name is skipped: a selector built from an empty
  ///     name would address nothing, so listing it would be advice the caller cannot follow.
  ///     </summary>
  private static (string Selector, string Box)? EmptyRow(AutomationElement candidate, Rectangle window)
  {
    try
    {
      string name = candidate.Name ?? string.Empty;
      return name.Length > 0 && IsEditable(candidate) && IsEmpty(candidate)
        ? (SelectorFor(candidate.ControlType.ToString(), name), BoxFor(candidate.BoundingRectangle, window))
        : null;
    }
    catch (Exception ex) when (ex is ElementNotAvailableException or FlaUIException or System.Runtime.InteropServices.COMException)
    {
      return null;
    }
  }

  /// <summary>True when the control takes text: an edit, a document, or a combo box that
  ///     carries a Value pattern. A check box takes no text and is not listed as empty.
  ///     </summary>
  private static bool IsEditable(AutomationElement candidate) =>
    candidate.Patterns.Value.IsSupported
    && candidate.ControlType is ControlType.Edit or ControlType.Document or ControlType.ComboBox;

  /// <summary>True when the control's Value pattern reads an empty string.</summary>
  private static bool IsEmpty(AutomationElement candidate) =>
    candidate.Patterns.Value.TryGetPattern(out IValuePattern? value)
    && string.IsNullOrEmpty(value.Value.ValueOrDefault);

  /// <summary>The role-and-name selector a target accepts for this control, rendered as the
  ///     JSON object the target parameter takes so it can be pasted into a follow-up call
  ///     verbatim. The role is the control-type name the observe rows carry and the name is
  ///     the control's accessible name.</summary>
  private static string SelectorFor(string role, string name) =>
    string.Create(CultureInfo.InvariantCulture,
      $"target {{\"type\": \"element\", \"role\": \"{role}\", \"name\": \"{JsonEncodedText.Encode(name)}\"}}");

  /// <summary>The control's box in WINDOW-RELATIVE pixels: its screen rect minus the window
  ///     origin. The delivered-raster space is a property of one observation and is not
  ///     reachable from the host, so the line states the space it uses rather than naming a
  ///     raster pixel it cannot compute.</summary>
  private static string BoxFor(Rectangle bounds, Rectangle window) =>
    bounds.Width <= 0 || bounds.Height <= 0
      ? "box=[0,0,0,0]"
      : string.Create(CultureInfo.InvariantCulture,
        $"box=[{bounds.X - window.X},{bounds.Y - window.Y},{bounds.Width},{bounds.Height}] (window-relative)");

  private AutomationElement? Resolve(FormField field) => _resolve(field.Element);

  private static BrokerResponse Unavailable(FormField field) =>
    BrokerResponse.Fail("element_unavailable",
      $"field {field.Position} addresses element {field.Element}, which is not in the broker's latest observation; observe first, then address the control by index or by role and name.");
}
