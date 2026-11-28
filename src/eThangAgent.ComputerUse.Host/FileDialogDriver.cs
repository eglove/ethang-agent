namespace eThangAgent.ComputerUse.Host;

/// <summary>The operations driving one native file dialog needs, and nothing else: whether
///     it is still up, the file-name field's write and read-back, the two ways to press its
///     button, and the window that replaced it. A real UIA dialog is adapted onto it; tests
///     drive it with a fake, because an AutomationElement cannot be constructed without a
///     62-member framework double.</summary>
internal interface IFileDialogSurface
{
  /// <summary>The dialog window's title.</summary>
  string Title { get; }

  /// <summary>True while the dialog window still exists.</summary>
  bool IsOpen { get; }

  /// <summary>Writes the path into the file-name field through its Value pattern, and says
  ///     which of the two ways it failed when it did.</summary>
  FileDialogWrite TryWritePath(string path);

  /// <summary>What the file-name field reads now, or null when it exposes no readable
  ///     value.</summary>
  string? ReadPath();

  /// <summary>Invokes the dialog's default push button (AutomationId 1) through UIA
  ///     Invoke. False when no such button advertises Invoke.</summary>
  bool TryInvokeDefaultButton();

  /// <summary>Invokes the first button advertising Invoke whose name matches, for a dialog
  ///     whose default button is not AutomationId 1. False when none does.</summary>
  bool TryInvokeButtonNamed(string name);

  /// <summary>The title of the window that replaced the dialog, or null when the app now
  ///     shows no other window.</summary>
  string? ReplacementWindowTitle { get; }
}

/// <summary>The outcome of writing a path into a dialog's file-name field. The two failures
///     are kept apart because they call for different next moves: a field with no Value
///     pattern cannot be written by any means, while a field that refused the write has a
///     pattern and rejected this attempt.</summary>
internal enum FileDialogWrite
{
  /// <summary>The path was written; the driver reads it back before pressing anything.</summary>
  Written,

  /// <summary>The field exposes no Value pattern at all.</summary>
  NoValuePattern,

  /// <summary>The field has a Value pattern and refused the write.</summary>
  Refused,
}

/// <summary>One candidate window the dialog search considers: its handle, owning pid, title,
///     window class name, and the pid of the window that owns it (0 when it has none). The
///     selection is a pure function over these facts, so which window counts as a dialog is
///     decided without a live desktop.
///     <para><see cref="OwnerPid"/> is what makes a browser's upload dialog findable. That
///     dialog is a #32770 window owned by a DIFFERENT process of the same browser, so it is
///     neither a top-level window of the app the caller named nor of the pid that owns it: it
///     is reachable only by following the ownership chain from the app's own window.</para>
///     </summary>
internal sealed record FileDialogCandidate(nint Handle, int Pid, string Title, string ClassName)
{
  /// <summary>The pid of the window that owns this one, or 0 when it is unowned.</summary>
  public int OwnerPid { get; init; }

  /// <summary>The handle of the window that owns this one, or 0 when it is unowned. A pid
  ///     names a process, which is too coarse to answer 'did THIS window open that one'.
  ///     </summary>
  public nint OwnerHandle { get; init; }
}

/// <summary>One descendant the file-name field search considers: its AutomationId, its
///     accessible name, its control type, and whether it exposes a Value pattern. The
///     selection is a pure function over these facts, so which descendant is the file-name
///     field is decided without an AutomationElement.</summary>
internal sealed record FileNameFieldCandidate(string AutomationId, string Name, string ControlTypeName, bool HasValuePattern);

/// <summary>The whole of file_dialog: find the dialog, refuse a path that is not on disk,
///     write it, verify the read-back, invoke the button, and wait for the dialog to close.
///     The wait is injected, so the bound is asserted by argument rather than by wall clock.
///     Every message lives here; the production surface is the thin UIA adapter.</summary>
internal static class FileDialogDriver
{
  /// <summary>How long the dialog is given to close after its button is invoked.</summary>
  internal static readonly TimeSpan CloseBound = TimeSpan.FromSeconds(10);

  /// <summary>The wait between close checks.</summary>
  internal static readonly TimeSpan ClosePoll = TimeSpan.FromMilliseconds(100);

  /// <summary>The window class every Win32 common dialog carries.</summary>
  internal const string DialogClassName = "#32770";

  /// <summary>The address bar's edit, which is never the file-name field.</summary>
  internal const string AddressBarAutomationId = "41477";

  /// <summary>The file-name field's AutomationIds, most specific first: the classic Open
  ///     dialog's combo, its documented alternates, and the bare edit.</summary>
  internal static readonly string[] FileNameAutomationIds = ["1148", "1152", "1001"];

  /// <summary>The file-name field's accessible name, matched case-insensitively when no
  ///     AutomationId matches.</summary>
  internal const string FileNameLabel = "File name:";

  /// <summary>The default push button's AutomationId (IDOK).</summary>
  internal const string DefaultButtonAutomationId = "1";

  /// <summary>The button name each dialog_button value falls back to, after AutomationId 1.
  ///     </summary>
  internal static string ButtonNameFor(string dialogButton) =>
    dialogButton == "save" ? "Save" : "Open";

  /// <summary>The candidate windows that are file dialogs of the target app: a #32770 window
  ///     class, or a class the surface classifier calls a dialog, belonging to the app itself
  ///     or owned by one of its windows. The title travels back so a refusal can name the
  ///     windows that do exist.
  ///     <para>Ownership is followed because a browser's file picker is a #32770 window owned
  ///     by a helper process of the same browser. Matching on the app's own pid alone answers
  ///     'no dialog is open' while the dialog is on screen, which is the failure this rule
  ///     exists to prevent.</para></summary>
  /// <param name="windows">Every visible window the enumeration produced, owned or not.
  ///     </param>
  /// <param name="pid">The app's pid, or -1 for whatever the foreground app is.</param>
  internal static IReadOnlyList<FileDialogCandidate> DialogsFor(
      IReadOnlyList<FileDialogCandidate> windows, int pid)
  {
    ArgumentNullException.ThrowIfNull(windows);
    HashSet<int> appPids = [.. windows.Where(w => pid <= 0 || w.Pid == pid).Select(static w => w.Pid)];
    return [.. windows.Where(w => IsDialogClass(w.ClassName) && IsOfApp(w, appPids, pid))];
  }

  /// <summary>True when the window belongs to the app: it is one of the app's own windows, or
  ///     it is owned by one of them. A window owned by an unrelated process is not the app's
  ///     dialog, so a dialog of another application is never driven by mistake.</summary>
  private static bool IsOfApp(FileDialogCandidate window, HashSet<int> appPids, int pid) =>
    pid <= 0 || window.Pid == pid || (window.OwnerPid != 0 && appPids.Contains(window.OwnerPid));

  /// <summary>True when a window class names a dialog: the Win32 common-dialog class, or a
  ///     class the surface classifier already treats as one.</summary>
  internal static bool IsDialogClass(string className) =>
    className.Equals(DialogClassName, StringComparison.OrdinalIgnoreCase)
    || className.Contains("dialog", StringComparison.OrdinalIgnoreCase);

  /// <summary>The refusal for an app with no dialog open: it names every window that app
  ///     does show, so the caller can see what is there instead of guessing.</summary>
  internal static BrokerResponse NoDialog(int pid, IReadOnlyList<FileDialogCandidate> windows) =>
    BrokerResponse.Fail("app_not_found",
      $"no file dialog is open for {(pid > 0 ? $"pid {pid}" : "the foreground app")}: no window of it carries the {DialogClassName} class. "
      + $"The windows it does show are: {WindowTitles(windows)}. Nothing was dispatched.",
      "action_sent=false");

  /// <summary>The app's window titles, quoted and bounded, with the remainder counted.
  ///     </summary>
  internal static string WindowTitles(IReadOnlyList<FileDialogCandidate> windows)
  {
    FileDialogCandidate[] titled = [.. windows.Where(static w => w.Title.Length > 0).Take(WindowTitleLimit)];
    if (titled.Length == 0)
    {
      return "(none of them has a title)";
    }

    string listed = string.Join(", ", titled.Select(static w => "'" + w.Title + "'"));
    int remaining = windows.Count - titled.Length;
    return remaining > 0 ? $"{listed} (and {remaining} more)" : listed;
  }

  /// <summary>The most window titles a refusal lists.</summary>
  internal const int WindowTitleLimit = 20;

  /// <summary>The refusal for a path that is not on disk: it happens before any input, so
  ///     it says so, and it names the path it checked.</summary>
  internal static BrokerResponse PathMissing(string path) =>
    BrokerResponse.Fail("invalid_request",
      $"the path '{path}' does not exist on disk, so nothing was typed into the dialog and no button was pressed. "
      + "file_dialog takes the path of a file that already exists; check the path, or use observe and set_value on the dialog yourself if you mean to create it.",
      "action_sent=false");

  /// <summary>The refusal for a path that is not absolute: a dialog resolves a relative path
  ///     against its own current folder, which is not the caller's.</summary>
  internal static BrokerResponse PathNotAbsolute(string path) =>
    BrokerResponse.Fail("invalid_request",
      $"the path '{path}' is not absolute, so nothing was typed into the dialog. file_dialog takes a full path such as C:\\work\\report.pdf, because the dialog resolves a relative one against its own current folder.",
      "action_sent=false");

  /// <summary>The refusal for a file-name field that exposes no Value pattern: the write
  ///     never happened, so the message says that and names the action that does work.
  ///     </summary>
  internal static BrokerResponse NotWritable(string title) =>
    BrokerResponse.Fail("not_settable",
      $"the file-name field of the dialog '{title}' exposes no Value pattern, so the path could not be written and no button was pressed. "
      + "Observe the dialog and set_value the edit by its element index instead.",
      "action_sent=false");

  /// <summary>The refusal for a field that HAS a Value pattern and did not accept the write:
  ///     the pattern is present, so saying it is missing would be false. A UIA call that times
  ///     out arrives here.</summary>
  internal static BrokerResponse WriteRefused(string title, string path) =>
    BrokerResponse.Fail("not_settable",
      $"the file-name field of the dialog '{title}' has a Value pattern and did not accept the write of '{path}', so no button was pressed. "
      + "The field was busy or the dialog did not answer in time; observe the dialog and set_value the edit by its element index instead.",
      "action_sent=false");

  /// <summary>The refusal for a write the field did not take: it quotes both values and says
  ///     the write WAS sent, because it was.</summary>
  internal static BrokerResponse PathNotTaken(string title, string written, string? observed) =>
    BrokerResponse.Fail("not_settable",
      $"the path '{written}' was sent to the file-name field of the dialog '{title}' and the field reads '{observed ?? "(no value)"}' instead: the write did not take, so the button was NOT pressed. "
      + "The dialog may be rewriting the field; observe it and set_value the edit by its element index.",
      "action_sent=false");

  /// <summary>The refusal for a dialog whose button advertises no Invoke: no coordinate is
  ///     clicked, because a coordinate on that button lands on the type-ahead popup above it.
  ///     </summary>
  internal static BrokerResponse ButtonNotInvokable(string title, string dialogButton) =>
    BrokerResponse.Fail("action_unavailable",
      $"the dialog '{title}' has no button this tool can invoke: neither AutomationId {DefaultButtonAutomationId} nor a button named '{ButtonNameFor(dialogButton)}' advertises the Invoke pattern. "
      + "The path was written and verified, and no button was pressed. Observe the dialog and press the button by its element index.",
      "action_sent=false");

  /// <summary>The refusal for a dialog that stayed open past the bound: it names the dialog
  ///     and what its file-name field reads now, so the caller can see whether the path landed.
  ///     </summary>
  internal static BrokerResponse DidNotClose(string title, string? fieldContent) =>
    BrokerResponse.Fail("timeout",
      $"the dialog '{title}' was still open {CloseBound.TotalSeconds:0} seconds after its button was invoked, and its file-name field reads '{fieldContent ?? "(no value)"}'. "
      + "The button was pressed; whether the dialog is busy, showing a confirmation, or rejecting the path is not known from here. Observe the window to see what it is asking.",
      "action_sent=true");

  /// <summary>One descendant the file-name field search considers: its AutomationId, its
  ///     accessible name, its control type, and whether it exposes a Value pattern. The
  ///     selection is a pure function over these facts, so which descendant is the file-name
  ///     field is decided without an AutomationElement.</summary>
  /// <summary>The index of the descendant that is the dialog's file-name field, or -1 when
  ///     none is. An exact AutomationId match wins in <see cref="FileNameAutomationIds"/>
  ///     order, then the accessible name, and only then a lone editable Edit. The address
  ///     bar is excluded at every step: it is an Edit with a Value pattern whose content is a
  ///     folder, not the file name.
  ///     <para>Within one matching AutomationId the Edit wins over the ComboBox, because a
  ///     modern Windows open dialog gives both the same id and the ComboBox advertises a
  ///     Value pattern that accepts a write and discards it. Only the Edit renders the path,
  ///     so choosing the ComboBox reports a field that cannot be written.</para></summary>
  internal static int SelectFileNameField(IReadOnlyList<FileNameFieldCandidate> candidates)
  {
    ArgumentNullException.ThrowIfNull(candidates);

    // The accessible name decides first, because it is the only fact that survives the shape a
    // modern open dialog actually has: the file-name Edit is NESTED INSIDE the file-name
    // ComboBox and the two carry DIFFERENT AutomationIds (1148 for the combo, 1152 for the
    // edit). Deciding by id alone reaches the ComboBox first and stops there, and the ComboBox
    // advertises a Value pattern that accepts a write and discards it, so the read-back fails
    // and the upload is refused. Both controls are named 'File name:', so the name finds them
    // and the Edit is the one that renders the path.
    int chosen = IndexOf(candidates, IsNamedFileNameEdit);
    if (chosen < 0)
    {
      // No named Edit: an Edit carrying a known file-name id still beats a ComboBox sharing it.
      chosen = IndexOfByAutomationId(candidates, static c => IsEdit(c.ControlTypeName));
    }

    if (chosen < 0)
    {
      chosen = IndexOf(candidates, c => !IsAddressBar(c) && IsFileNameLabel(c.Name));
    }

    if (chosen < 0)
    {
      chosen = IndexOfByAutomationId(candidates, static _ => true);
    }

    if (chosen >= 0)
    {
      return chosen;
    }

    // A lone editable Edit is the field; two of them is a guess, and a guess here types the
    // path into the wrong control.
    return Count(candidates, IsEditableEdit) == 1 ? IndexOf(candidates, IsEditableEdit) : -1;
  }

  /// <summary>The first candidate carrying a known file-name AutomationId that satisfies the
  ///     extra condition, or -1.</summary>
  private static int IndexOfByAutomationId(IReadOnlyList<FileNameFieldCandidate> candidates,
      Func<FileNameFieldCandidate, bool> extra)
  {
    foreach (string automationId in FileNameAutomationIds)
    {
      int found = IndexOf(candidates, c => !IsAddressBar(c)
        && c.AutomationId.Equals(automationId, StringComparison.Ordinal) && extra(c));
      if (found >= 0)
      {
        return found;
      }
    }

    return -1;
  }

  /// <summary>True when the candidate is the Edit the dialog labels as its file-name field.
  ///     </summary>
  private static bool IsNamedFileNameEdit(FileNameFieldCandidate candidate) =>
    !IsAddressBar(candidate) && IsFileNameLabel(candidate.Name) && IsEdit(candidate.ControlTypeName);

  private static bool IsEditableEdit(FileNameFieldCandidate candidate) =>
    !IsAddressBar(candidate) && candidate.HasValuePattern && IsEdit(candidate.ControlTypeName);

  private static bool IsAddressBar(FileNameFieldCandidate candidate) =>
    candidate.AutomationId.Equals(AddressBarAutomationId, StringComparison.Ordinal);

  private static bool IsFileNameLabel(string name) =>
    name.Trim().TrimEnd(':').Equals(FileNameLabel.TrimEnd(':'), StringComparison.OrdinalIgnoreCase);

  private static bool IsEdit(string controlTypeName) =>
    controlTypeName.Equals("Edit", StringComparison.OrdinalIgnoreCase);

  private static int IndexOf(IReadOnlyList<FileNameFieldCandidate> candidates, Func<FileNameFieldCandidate, bool> predicate)
  {
    for (int i = 0; i < candidates.Count; i++)
    {
      if (predicate(candidates[i]))
      {
        return i;
      }
    }

    return -1;
  }

  private static int Count(IReadOnlyList<FileNameFieldCandidate> candidates, Func<FileNameFieldCandidate, bool> predicate) =>
    candidates.Count(predicate);

  /// <summary>The refusal for a dialog window UIA cannot wrap: the window exists, this tool
  ///     cannot automate it, and saying so is better than reporting no dialog.</summary>
  internal static BrokerResponse DialogNotAutomable(string title) =>
    BrokerResponse.Fail("action_unavailable",
      $"the window '{title}' is a file dialog but UIA could not attach to it, so nothing was typed and no button was pressed. "
      + "Observe the window and address its controls by element index instead.",
      "action_sent=false");

  /// <summary>The receipt for a dialog driven to completion: the dialog found, the path
  ///     written and verified, the button invoked, and the window that replaced it.
  ///     </summary>
  internal static BrokerResponse Completed(string title, string path, string dialogButton, string? replacement) =>
    BrokerResponse.Ok(System.Text.Json.JsonSerializer.SerializeToElement(new
    {
      action_sent = true,
      dispatch_status = BrokerReceipt.Accepted,
      reads = path,
      detail = $"dialog '{title}' found; path '{path}' written and verified; {ButtonNameFor(dialogButton)} button invoked; "
        + $"replaced by {(replacement is { Length: > 0 } ? $"the window '{replacement}'" : "no other window of that app")}.",
    }));

  /// <summary>Drives one file dialog end to end. The sequence is fixed: a path that is not
  ///     on disk is refused before any input, the path is written and read back before the
  ///     button is touched, and the close is awaited within <see cref="CloseBound"/>.
  ///     </summary>
  /// <param name="surface">The dialog's operations.</param>
  /// <param name="path">The absolute path to enter.</param>
  /// <param name="dialogButton">'open' or 'save'.</param>
  /// <param name="pathExists">Whether the path is on disk; injected so the refusal order is
  ///     assertable without touching a file system.</param>
  /// <param name="wait">The wait between close checks.</param>
  internal static BrokerResponse Drive(IFileDialogSurface surface, string path, string dialogButton,
      Func<string, bool> pathExists, Action<TimeSpan> wait)
  {
    ArgumentNullException.ThrowIfNull(surface);
    ArgumentException.ThrowIfNullOrEmpty(path);
    ArgumentNullException.ThrowIfNull(pathExists);
    ArgumentNullException.ThrowIfNull(wait);

    if (!Path.IsPathFullyQualified(path))
    {
      return PathNotAbsolute(path);
    }

    if (!pathExists(path))
    {
      return PathMissing(path);
    }

    FileDialogWrite write = surface.TryWritePath(path);
    if (write == FileDialogWrite.NoValuePattern)
    {
      return NotWritable(surface.Title);
    }

    if (write == FileDialogWrite.Refused)
    {
      return WriteRefused(surface.Title, path);
    }

    string? observed = surface.ReadPath();
    if (!string.Equals(observed, path, StringComparison.Ordinal))
    {
      return PathNotTaken(surface.Title, path, observed);
    }

    if (!surface.TryInvokeDefaultButton() && !surface.TryInvokeButtonNamed(ButtonNameFor(dialogButton)))
    {
      return ButtonNotInvokable(surface.Title, dialogButton);
    }

    string title = surface.Title;
    return !AwaitClose(surface, wait)
      ? DidNotClose(title, surface.ReadPath())
      : Completed(title, path, dialogButton, surface.ReplacementWindowTitle);
  }

  /// <summary>Waits for the dialog to close, bounded to <see cref="CloseBound"/>: the poll
  ///     count is the bound divided by the poll interval, so a fake that never closes is
  ///     driven exactly that many times and the bound is asserted by argument.</summary>
  internal static bool AwaitClose(IFileDialogSurface surface, Action<TimeSpan> wait)
  {
    int polls = (int)(CloseBound / ClosePoll);
    for (int i = 0; i < polls; i++)
    {
      if (!surface.IsOpen)
      {
        return true;
      }

      wait(ClosePoll);
    }

    return !surface.IsOpen;
  }
}
