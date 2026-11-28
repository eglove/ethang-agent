using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Exceptions;
using FlaUI.Core.Patterns;

namespace eThangAgent.ComputerUse.Host;

/// <summary>Adapts one real dialog window onto <see cref="IFileDialogSurface"/>: the
///     file-name field resolved through <see cref="FileDialogDriver.SelectFileNameField"/>,
///     the write and read-back through its Value pattern, and the button through UIA
///     Invoke. A window UIA cannot wrap is the typed refusal rather than an exception.</summary>
internal sealed class UiaFileDialogSurface : IFileDialogSurface
{
  private readonly AutomationElement _dialog;
  private readonly Func<int> _foregroundPid;
  private readonly Func<int, IReadOnlyList<nint>> _windowsOfPid;
  private readonly Func<nint, string?> _titleOf;

  /// <summary>Wraps one dialog window: its title, its file-name field, its button, and the
  ///     windows the app shows that could have replaced it.</summary>
  /// <param name="dialog">The dialog window's UIA element.</param>
  /// <param name="title">The dialog's title.</param>
  /// <param name="foregroundPid">The pid whose other windows are the replacement candidates.</param>
  /// <param name="windowsOfPid">The visible top-level windows of a pid, as handles.</param>
  /// <param name="titleOf">A window handle's title, or null when it has none.</param>
  internal UiaFileDialogSurface(AutomationElement dialog, string title, Func<int> foregroundPid,
      Func<int, IReadOnlyList<nint>> windowsOfPid, Func<nint, string?> titleOf)
  {
    _dialog = dialog ?? throw new ArgumentNullException(nameof(dialog));
    Title = title;
    _foregroundPid = foregroundPid ?? throw new ArgumentNullException(nameof(foregroundPid));
    _windowsOfPid = windowsOfPid ?? throw new ArgumentNullException(nameof(windowsOfPid));
    _titleOf = titleOf ?? throw new ArgumentNullException(nameof(titleOf));
  }

  public string Title { get; }

  /// <summary>True while the dialog window still exists: a closed window throws
  ///     <see cref="ElementNotAvailableException"/> on any read, which is the answer.</summary>
  public bool IsOpen
  {
    get
    {
      try
      {
        _ = _dialog.Properties.NativeWindowHandle.ValueOrDefault;
        return true;
      }
      catch (ElementNotAvailableException)
      {
        return false;
      }
      catch (Exception ex) when (ex is FlaUIException or System.Runtime.InteropServices.COMException)
      {
        return false;
      }
    }
  }

  public FileDialogWrite TryWritePath(string path)
  {
    AutomationElement? field = FileNameField();
    return field is not null && field.Patterns.Value.TryGetPattern(out IValuePattern? value)
      ? Write(value, path)
      : FileDialogWrite.NoValuePattern;
  }

  /// <summary>The write itself. A refusal is reported as a refusal, never as a missing
  ///     pattern: the pattern was obtained to reach this method at all.</summary>
  private static FileDialogWrite Write(IValuePattern value, string path)
  {
    try
    {
      value.SetValue(path);
      return FileDialogWrite.Written;
    }
    catch (Exception ex) when (ex is ElementNotAvailableException or FlaUIException or TimeoutException or System.Runtime.InteropServices.COMException)
    {
      return FileDialogWrite.Refused;
    }
  }

  public string? ReadPath()
  {
    AutomationElement? field = FileNameField();
    if (field is null || !field.Patterns.Value.TryGetPattern(out IValuePattern? value))
    {
      return null;
    }

    try
    {
      return value.Value.ValueOrDefault;
    }
    catch (Exception ex) when (ex is ElementNotAvailableException or FlaUIException or TimeoutException or System.Runtime.InteropServices.COMException)
    {
      return null;
    }
  }

  public bool TryInvokeDefaultButton() =>
    Invoke(FindButton(static factory => factory.ByAutomationId(FileDialogDriver.DefaultButtonAutomationId)));

  public bool TryInvokeButtonNamed(string name) =>
    Invoke(FindButton(factory => factory.ByName(name)));

  private static bool Invoke(AutomationElement? button)
  {
    if (button is null || !button.Patterns.Invoke.TryGetPattern(out IInvokePattern? invoke))
    {
      return false;
    }

    try
    {
      invoke.Invoke();
      return true;
    }
    catch (Exception ex) when (ex is ElementNotAvailableException or FlaUIException or TimeoutException or System.Runtime.InteropServices.COMException)
    {
      return false;
    }
  }

  /// <summary>The first descendant Button matching the condition, or null.</summary>
  private AutomationElement? FindButton(Func<FlaUI.Core.Conditions.ConditionFactory, FlaUI.Core.Conditions.ConditionBase> condition)
  {
    try
    {
      return _dialog.FindFirstDescendant(cf => cf.ByControlType(ControlType.Button).And(condition(cf)));
    }
    catch (Exception ex) when (ex is ElementNotAvailableException or FlaUIException or TimeoutException or System.Runtime.InteropServices.COMException)
    {
      return null;
    }
  }

  /// <summary>The dialog's file-name field, resolved over the descendants' own facts so the
  ///     choice is the one <see cref="FileDialogDriver.SelectFileNameField"/> defines.
  ///     </summary>
  private AutomationElement? FileNameField()
  {
    AutomationElement[] descendants;
    try
    {
      descendants = _dialog.FindAllDescendants();
    }
    catch (Exception ex) when (ex is ElementNotAvailableException or FlaUIException or TimeoutException or System.Runtime.InteropServices.COMException)
    {
      return null;
    }

    List<FileNameFieldCandidate> candidates = [];
    foreach (AutomationElement descendant in descendants)
    {
      if (FactsOf(descendant) is { } facts)
      {
        candidates.Add(facts);
      }
    }

    int chosen = FileDialogDriver.SelectFileNameField(candidates);
    if (chosen < 0)
    {
      return null;
    }

    // The chosen control may be the field's CONTAINER rather than the field: a Win32 open
    // dialog's file name is a ComboBox (AutomationId 1148) whose editable child Edit carries
    // the Value pattern, so asking the ComboBox for one finds nothing and the path can never
    // be written. The write goes to the control that actually carries the pattern.
    AutomationElement field = descendants[chosen];
    return field.Patterns.Value.IsSupported ? field : ValueBearingChild(field) ?? field;
  }

  /// <summary>The first descendant of the control that carries a Value pattern, or null when
  ///     none does.</summary>
  private static AutomationElement? ValueBearingChild(AutomationElement container)
  {
    try
    {
      return container.FindAllDescendants()
          .FirstOrDefault(static child => child.Patterns.Value.IsSupported);
    }
    catch (Exception ex) when (ex is ElementNotAvailableException or FlaUIException or TimeoutException or System.Runtime.InteropServices.COMException)
    {
      return null;
    }
  }

  /// <summary>One descendant's selection facts; null when the element went stale mid-walk.
  ///     </summary>
  private static FileNameFieldCandidate? FactsOf(AutomationElement descendant)
  {
    try
    {
      return new FileNameFieldCandidate(
        descendant.AutomationId ?? string.Empty,
        descendant.Name ?? string.Empty,
        descendant.ControlType.ToString(),
        descendant.Patterns.Value.IsSupported);
    }
    catch (Exception ex) when (ex is ElementNotAvailableException or FlaUIException or TimeoutException or System.Runtime.InteropServices.COMException)
    {
      return null;
    }
  }

  /// <summary>The title of the window that replaced the dialog: the app's first titled
  ///     window that is not the dialog itself.</summary>
  public string? ReplacementWindowTitle
  {
    get
    {
      int pid = _foregroundPid();
      if (pid <= 0)
      {
        return null;
      }

      foreach (nint window in _windowsOfPid(pid))
      {
        string? title = _titleOf(window);
        if (title is { Length: > 0 } && !title.Equals(Title, StringComparison.Ordinal))
        {
          return title;
        }
      }

      return null;
    }
  }
}
