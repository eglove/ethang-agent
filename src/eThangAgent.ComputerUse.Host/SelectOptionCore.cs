namespace eThangAgent.ComputerUse.Host;

/// <summary>The patterns an element advertises that the action dispatch can run, as flags:
///     what an element can be asked to do, independent of any particular element.</summary>
[Flags]
public enum ElementPatterns
{
  None = 0,
  Invoke = 1,
  Toggle = 2,
  ExpandCollapse = 4,
  SelectionItem = 8,
}

/// <summary>The one pattern an action is carried out through.</summary>
public enum ElementPattern
{
  None,
  Invoke,
  Toggle,
  ExpandCollapse,
  Select,
}

/// <summary>The operations selecting one option needs, and nothing else: whether the
///     target is itself a selectable item, whether it opens a popup of named options, and
///     the read-back that proves the selection landed. UiaElementOps adapts a real
///     AutomationElement onto it; tests drive it with a fake.</summary>
internal interface ISelectableSurface
{
  /// <summary>True when the target advertises the SelectionItem pattern.</summary>
  bool SupportsSelectionItem { get; }

  /// <summary>True when the target advertises the ExpandCollapse pattern.</summary>
  bool SupportsExpandCollapse { get; }

  /// <summary>The patterns the target advertises, as UIA names them, for the refusal that
  ///     names what it does support.</summary>
  IReadOnlyList<string> SupportedPatterns { get; }

  /// <summary>Selects the target itself through SelectionItem.</summary>
  void Select();

  /// <summary>Opens the target's popup of options. False when the control refused to open
  ///     it, which is the answer some frameworks give for a control that advertises the
  ///     pattern but cannot be expanded while it is not the focused control.</summary>
  bool Expand();

  /// <summary>Closes the target's popup of options. False when the control refused.</summary>
  bool Collapse();

  /// <summary>The options the target carries, each with the call that selects it.</summary>
  IReadOnlyList<(string Name, Action Select)> NamedOptions();

  /// <summary>What the target reads now, or null when it exposes no readable value.</summary>
  string? ReadValue();

  /// <summary>Writes the option name through the target's Value pattern. False when the
  ///     target has no Value pattern or refused the write.</summary>
  /// <param name="value">The option name to write.</param>
  bool TryWriteValue(string value);
}

/// <summary>The whole of select_option: which pattern to use, every message, and the
///     read-back that decides whether the selection landed. A pure function over
///     <see cref="ISelectableSurface"/>, so the resolution order and its wording are
///     observable without an AutomationElement.</summary>
internal static class SelectOptionCore
{
  /// <summary>The most option names an unknown-option refusal lists.</summary>
  internal const int OptionNameLimit = 20;

  /// <summary>The read-back text for a control that exposes no readable value.</summary>
  internal const string NoReadableValue = "(no readable value)";

  /// <summary>Selects the named option on the target: the target itself when it is a
  ///     selectable item, otherwise the matching option inside its popup.</summary>
  /// <param name="element">The element index the messages name.</param>
  /// <param name="value">The option name to select.</param>
  /// <param name="surface">The target's selection surface.</param>
  internal static BrokerResponse Select(int element, string value, ISelectableSurface surface)
  {
    ArgumentNullException.ThrowIfNull(surface);
    ArgumentException.ThrowIfNullOrEmpty(value);

    return surface.SupportsSelectionItem
      ? SelectTargetItself(element, value, surface)
      : SelectInsidePopup(element, value, surface);
  }

  private static BrokerResponse SelectTargetItself(int element, string value, ISelectableSurface surface)
  {
    surface.Select();
    return Receipt(element, value, value, surface);
  }

  private static BrokerResponse SelectInsidePopup(int element, string value, ISelectableSurface surface)
  {
    if (!surface.SupportsExpandCollapse)
    {
      return BrokerResponse.Fail("not_selectable", NoSelectionPattern(element, surface));
    }

    if (!surface.Expand())
    {
      return BrokerResponse.Fail("not_selectable", PopupRefused(element, value));
    }

    IReadOnlyList<(string Name, Action Select)> options = surface.NamedOptions();
    if (Match(options, value) is not { } chosen)
    {
      _ = surface.Collapse();

      // A control that carries a Value pattern is asked to write the name before the call is
      // refused: a Win32 combo box lists its options in a popup window that closes the moment
      // the list is read, so the option names are frequently unreadable even though the control
      // itself can be moved. The read-back decides whether the write took.
      return surface.TryWriteValue(value)
        ? Receipt(element, value, value, surface)
        : BrokerResponse.Fail("not_selectable", UnknownOption(element, value, options));
    }

    chosen.Select();
    _ = surface.Collapse();
    // The read-back is compared against the selected option's own name, because a
    // case-insensitive match selects an option whose name differs from the caller's spelling.
    return ReceiptOrWrite(element, value, chosen.Name, surface);
  }

  /// <summary>The receipt for a selection that was made, with the Value-pattern write as the
  ///     fallback when the pattern call did not move the control.
  ///     <para>Some controls advertise SelectionItem on their options and then ignore a
  ///     selection made through the popup: a Win32 combo box lists its options in a separate
  ///     window, and selecting an item there reports success while the control keeps its old
  ///     value. The control's own Value pattern is the write that actually moves it, so a
  ///     selection that did not land is retried through that before it is reported as a
  ///     failure.</para></summary>
  private static BrokerResponse ReceiptOrWrite(int element, string requested, string expected, ISelectableSurface surface)
  {
    BrokerResponse pattern = Receipt(element, requested, expected, surface);
    return pattern.Error is not null && surface.TryWriteValue(expected)
      ? Receipt(element, requested, expected, surface)
      : pattern;
  }

  /// <summary>The option whose name matches: an exact match wins outright, and only when
  ///     no option carries the exact name does a case-insensitive match apply.</summary>
  private static (string Name, Action Select)? Match(IReadOnlyList<(string Name, Action Select)> options, string value)
  {
    foreach ((string name, Action select) in options)
    {
      if (string.Equals(name, value, StringComparison.Ordinal))
      {
        return (name, select);
      }
    }

    foreach ((string name, Action select) in options)
    {
      if (string.Equals(name, value, StringComparison.OrdinalIgnoreCase))
      {
        return (name, select);
      }
    }

    return null;
  }

  /// <summary>The receipt for a selection that was made: the read-back when the control
  ///     reflects the option, the typed refusal when it does not, and the disclosure that
  ///     nothing was readable when it exposes no value at all.</summary>
  /// <param name="element">The element index the refusal names.</param>
  /// <param name="requested">The option name the caller asked for.</param>
  /// <param name="expected">The name the control should read once the selection lands.</param>
  /// <param name="surface">The target's selection surface.</param>
  private static BrokerResponse Receipt(int element, string requested, string expected, ISelectableSurface surface)
  {
    string? observed = surface.ReadValue();
    return observed is null
      ? BrokerResponse.Selected(NoReadableValue)
      : VerifyReadBack(element, requested, expected, observed);
  }

  private static BrokerResponse VerifyReadBack(int element, string requested, string expected, string observed) =>
    string.Equals(observed, expected, StringComparison.Ordinal)
      ? BrokerResponse.Selected(observed)
      : BrokerResponse.Fail("not_selectable", ReadBackMismatch(element, requested, observed));

  private static string ReadBackMismatch(int element, string value, string observed) =>
    $"element {element} was asked to select '{value}' and now reads '{observed}': the selection did not take, so this is not a success. "
    + "The control may be driven by its own model rather than by SelectionItem; observe again to see what it carries now.";

  /// <summary>The refusal for a control that advertises the ExpandCollapse pattern and then
  ///     refuses to open: its options cannot be listed, so no name can be matched against
  ///     them. The caller is told what to do instead rather than handed a crash.</summary>
  private static string PopupRefused(int element, string value) =>
    $"element {element} was asked to select '{value}' and its control refused to open the popup the options are listed from; nothing was selected. "
    + "Observe the window, click the control to open it, and address the option it shows.";

  private static string UnknownOption(int element, string value, IReadOnlyList<(string Name, Action Select)> options) =>
    options.Count == 0
      ? $"element {element} carries no option named '{value}', and its popup exposes no option this tool can select; nothing was selected."
      : $"element {element} carries no option named '{value}'; the options it does carry are: {OptionNames(options)}. Nothing was selected.";

  /// <summary>The option names, quoted and bounded to <see cref="OptionNameLimit"/>, with
  ///     the count that did not fit stated rather than dropped.</summary>
  private static string OptionNames(IReadOnlyList<(string Name, Action Select)> options)
  {
    string listed = string.Join(", ", options.Take(OptionNameLimit).Select(static o => "'" + o.Name + "'"));
    int remaining = options.Count - OptionNameLimit;
    return remaining > 0 ? $"{listed} (and {remaining} more)" : listed;
  }

  private static string NoSelectionPattern(int element, ISelectableSurface surface) =>
    surface.SupportedPatterns.Count == 0
      ? $"element {element} supports neither the SelectionItem nor the ExpandCollapse pattern, so it carries no option to select; it advertises no pattern this tool can use. Nothing was selected."
      : $"element {element} supports neither the SelectionItem nor the ExpandCollapse pattern, so it carries no option to select; it advertises {string.Join(", ", surface.SupportedPatterns)}. Nothing was selected.";
}
