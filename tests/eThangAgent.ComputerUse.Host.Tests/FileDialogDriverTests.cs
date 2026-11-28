using System.Text.Json;

namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>file_dialog's whole sequence, driven through a fake surface: the path is written
///     and read back BEFORE the button is touched, the button is invoked through the pattern
///     seam and never by coordinate, the close is awaited within an injected bound, and every
///     refusal names what it actually did.</summary>
public class FileDialogDriverTests
{
  private const string Report = "C:\\work\\report.pdf";
  private const string Other = "C:\\work\\other.pdf";

  /// <summary>A fake dialog that records every call it receives, in order, so the sequence
  ///     the driver runs is asserted rather than inferred from its outcome.</summary>
  private sealed class FakeDialog(string title = "Open", bool open = true) : IFileDialogSurface
  {
    private readonly List<string> _calls = [];
    private readonly Queue<string?> _reads = new();


    public string Title { get; } = title;

    public bool IsOpen { get; set; } = open;

    public string? ReplacementWindowTitle { get; set; } = "Main Window";

    public bool Writable { get; set; } = true;

    /// <summary>When true the field HAS a Value pattern and the write is refused by it, which
    ///     is what a UIA timeout looks like from the driver's side.</summary>
    public bool WriteFails { get; set; }

    public bool Invokable { get; set; } = true;

    public bool NamedInvokable { get; set; } = true;

    /// <summary>When true the button does not close the dialog, so the close wait runs out.
    ///     </summary>
    public bool StaysOpenAfterInvoke { get; set; }

    public string? Written { get; private set; }

    public int WriteCount => _calls.Count(static c => c == "write");

    public int InvokeCount => _calls.Count(static c => c.StartsWith("invoke", StringComparison.Ordinal));

    /// <summary>The recorded calls that would be a coordinate dispatch. The seam has no
    ///     coordinate operation at all, so this list is the proof that none was attempted:
    ///     a driver that tried one would have to name it here.</summary>
    public IReadOnlyList<string> CoordinateCalls =>
      [.. _calls.Where(static c => c.Contains("coordinate", StringComparison.Ordinal))];

    public IReadOnlyList<string> Calls => _calls;

    /// <summary>Queues the value each read-back returns, in order; once drained the writes
    ///     are echoed back.</summary>
    public void QueueReads(params string?[] values)
    {
      foreach (string? value in values)
      {
        _reads.Enqueue(value);
      }
    }

    public FileDialogWrite TryWritePath(string path)
    {
      _calls.Add("write");
      if (!Writable)
      {
        return FileDialogWrite.NoValuePattern;
      }

      if (WriteFails)
      {
        return FileDialogWrite.Refused;
      }

      Written = path;
      return FileDialogWrite.Written;
    }

    public string? ReadPath()
    {
      _calls.Add("read");
      return _reads.Count > 0 ? _reads.Dequeue() : Written;
    }

    public bool TryInvokeDefaultButton()
    {
      _calls.Add("invoke-default");
      if (!Invokable)
      {
        return false;
      }

      IsOpen = StaysOpenAfterInvoke;
      return true;
    }

    public bool TryInvokeButtonNamed(string name)
    {
      _calls.Add("invoke-name:" + name);
      if (!NamedInvokable)
      {
        return false;
      }

      IsOpen = StaysOpenAfterInvoke;
      return true;
    }
  }

  /// <summary>A recording wait: the bound is asserted by the arguments it receives, never by
  ///     wall clock, so the test cannot flake on a loaded machine.</summary>
  private sealed class RecordingWait
  {
    public List<TimeSpan> Waits { get; } = [];

    public void Wait(TimeSpan span) => Waits.Add(span);
  }

  private static BrokerResponse Drive(FakeDialog dialog, RecordingWait wait, string path = Report,
      string button = "open", bool exists = true) =>
    FileDialogDriver.Drive(dialog, path, button, _ => exists, wait.Wait);

  private static string Message(BrokerResponse response) =>
    response.Error is { } error ? error.Message : string.Empty;

  private static string Code(BrokerResponse response) =>
    response.Error is { } error ? error.Code : string.Empty;

  private static JsonElement ResultOf(BrokerResponse response) =>
    response.Result ?? throw new InvalidOperationException("the response carries no result");

  /// <summary>The sequence is fixed and complete: the path is written, then read back, then
  ///     the button invoked - and the receipt names the dialog, the path, the button, and the
  ///     window that replaced the dialog.</summary>
  [Fact]
  public void Drive_WritesThenReadsThenInvokesAndReportsTheReplacementWindow()
  {
    FakeDialog dialog = new();
    RecordingWait wait = new();

    BrokerResponse response = Drive(dialog, wait);

    Assert.Null(response.Error);
    Assert.Equal(["write", "read", "invoke-default"], dialog.Calls);
    Assert.Equal(Report, dialog.Written);

    JsonElement result = ResultOf(response);
    Assert.Equal(Report, result.GetProperty("reads").GetString());
    Assert.True(result.GetProperty("action_sent").GetBoolean());
    Assert.Equal(BrokerReceipt.Accepted, result.GetProperty("dispatch_status").GetString());

    string detail = result.GetProperty("detail").GetString()!;
    Assert.Contains("dialog 'Open' found", detail, StringComparison.Ordinal);
    Assert.Contains("written and verified", detail, StringComparison.Ordinal);
    Assert.Contains("Open button invoked", detail, StringComparison.Ordinal);
    Assert.Contains("the window 'Main Window'", detail, StringComparison.Ordinal);
    Assert.Empty(wait.Waits);
  }

  /// <summary>No coordinate is ever dispatched on this path: the reported failure was a
  ///     coordinate click landing on the type-ahead popup, so the count is asserted at zero.
  ///     </summary>
  [Fact]
  public void Drive_DispatchesNoCoordinateOperation()
  {
    FakeDialog dialog = new();

    _ = Drive(dialog, new RecordingWait());

    Assert.Empty(dialog.CoordinateCalls);
  }

  /// <summary>A path that is not on disk is refused before any input: the write count is
  ///     zero, because nothing was typed into a dialog for a file that does not exist.
  ///     </summary>
  [Fact]
  public void Drive_MissingPath_RefusesBeforeAnyWrite()
  {
    FakeDialog dialog = new();

    BrokerResponse response = Drive(dialog, new RecordingWait(), exists: false);

    Assert.Equal("invalid_request", Code(response));
    Assert.Contains(Report, Message(response), StringComparison.Ordinal);
    Assert.Contains("does not exist on disk", Message(response), StringComparison.Ordinal);
    Assert.Equal(0, dialog.WriteCount);
    Assert.Equal(0, dialog.InvokeCount);
    Assert.Empty(dialog.Calls);
  }

  /// <summary>A relative path is refused for the same reason a missing one is: the dialog
  ///     resolves it against its own current folder, which is not the caller's.</summary>
  [Fact]
  public void Drive_RelativePath_RefusesBeforeAnyWrite()
  {
    FakeDialog dialog = new();

    BrokerResponse response = Drive(dialog, new RecordingWait(), path: "report.pdf");

    Assert.Equal("invalid_request", Code(response));
    Assert.Contains("is not absolute", Message(response), StringComparison.Ordinal);
    Assert.Equal(0, dialog.WriteCount);
  }

  /// <summary>A read-back that does not match the write refuses BEFORE the button is
  ///     touched, and quotes both values: the button must never be pressed on an unverified
  ///     write, because the dialog would then act on whatever it actually holds.</summary>
  [Fact]
  public void Drive_ReadBackMismatch_RefusesBeforeInvokingTheButton()
  {
    FakeDialog dialog = new();
    dialog.QueueReads(Other);

    BrokerResponse response = Drive(dialog, new RecordingWait());

    Assert.Equal("not_settable", Code(response));
    Assert.Contains(Report, Message(response), StringComparison.Ordinal);
    Assert.Contains(Other, Message(response), StringComparison.Ordinal);
    Assert.Equal(0, dialog.InvokeCount);
    Assert.Equal(["write", "read"], dialog.Calls);
  }

  /// <summary>A dialog that never closes is TIMEOUT, and the message carries what its
  ///     file-name field reads now, so the caller can see whether the path landed.</summary>
  [Fact]
  public void Drive_DialogThatStaysOpen_IsTimeoutNamingTheTitleAndTheFieldContent()
  {
    FakeDialog dialog = new(title: "Save As") { StaysOpenAfterInvoke = true };
    RecordingWait wait = new();
    dialog.QueueReads(Report, Other);

    BrokerResponse response = Drive(dialog, wait, button: "save");

    Assert.Equal("timeout", Code(response));
    Assert.Contains("Save As", Message(response), StringComparison.Ordinal);
    Assert.Contains(Other, Message(response), StringComparison.Ordinal);
    Assert.Contains("10 seconds", Message(response), StringComparison.Ordinal);
    Assert.NotEmpty(wait.Waits);
  }

  /// <summary>The bound is asserted by argument: a dialog that never closes is polled
  ///     exactly CloseBound / ClosePoll times, each wait the poll interval, so the ceiling is
  ///     a property of the driver rather than of the machine.</summary>
  [Fact]
  public void AwaitClose_PollsExactlyTheBoundAndWaitsThePollInterval()
  {
    FakeDialog dialog = new() { IsOpen = true };
    RecordingWait wait = new();

    bool closed = FileDialogDriver.AwaitClose(dialog, wait.Wait);

    Assert.False(closed);
    Assert.Equal(FileDialogDriver.CloseBound / FileDialogDriver.ClosePoll, wait.Waits.Count);
    Assert.All(wait.Waits, span => Assert.Equal(FileDialogDriver.ClosePoll, span));
    Assert.Equal(TimeSpan.FromSeconds(10), FileDialogDriver.CloseBound);
  }

  /// <summary>A dialog that closes on the first check costs no wait at all.</summary>
  [Fact]
  public void AwaitClose_ReturnsImmediatelyWhenTheDialogIsAlreadyClosed()
  {
    FakeDialog dialog = new() { IsOpen = false };
    RecordingWait wait = new();

    Assert.True(FileDialogDriver.AwaitClose(dialog, wait.Wait));
    Assert.Empty(wait.Waits);
  }

  /// <summary>A file-name field with no Value pattern is refused as NOT_SETTABLE and says
  ///     nothing was written, because nothing was.</summary>
  [Fact]
  public void Drive_FieldWithNoValuePattern_RefusesWithoutInvoking()
  {
    FakeDialog dialog = new() { Writable = false };

    BrokerResponse response = Drive(dialog, new RecordingWait());

    Assert.Equal("not_settable", Code(response));
    Assert.Contains("no Value pattern", Message(response), StringComparison.Ordinal);
    Assert.Equal(0, dialog.InvokeCount);
  }

  /// <summary>A write the field did not accept is NOT the same as a field with no Value
  ///     pattern, and the refusal must not claim the pattern is missing when it is present.
  ///     A UIA call that times out (0x80131505) lands here, and the message has to say the
  ///     write was refused rather than that the control cannot be written at all.</summary>
  [Fact]
  public void Drive_FieldWhoseWriteFails_RefusesWithoutClaimingNoValuePattern()
  {
    FakeDialog dialog = new() { WriteFails = true };

    BrokerResponse response = Drive(dialog, new RecordingWait());

    Assert.Equal("not_settable", Code(response));
    Assert.DoesNotContain("no Value pattern", Message(response), StringComparison.Ordinal);
    Assert.Contains("did not accept", Message(response), StringComparison.Ordinal);
    Assert.Equal(0, dialog.InvokeCount);
  }

  /// <summary>A default button that advertises no Invoke falls back to the button named for
  ///     the dialog_button value, and the fallback is recorded rather than silent.</summary>
  [Fact]
  public void Drive_DefaultButtonNotInvokable_FallsBackToTheNamedButton()
  {
    FakeDialog dialog = new() { Invokable = false };

    BrokerResponse response = Drive(dialog, new RecordingWait(), button: "save");

    Assert.Null(response.Error);
    Assert.Equal(["write", "read", "invoke-default", "invoke-name:Save"], dialog.Calls);
  }

  /// <summary>A dialog with no invokable button at all is ACTION_UNAVAILABLE: no coordinate
  ///     is clicked, and the message says the path was written and no button was pressed.
  ///     </summary>
  [Fact]
  public void Drive_NoInvokableButton_IsActionUnavailableAndClicksNoCoordinate()
  {
    FakeDialog dialog = new() { Invokable = false, NamedInvokable = false };

    BrokerResponse response = Drive(dialog, new RecordingWait());

    Assert.Equal("action_unavailable", Code(response));
    Assert.Contains("no button was pressed", Message(response), StringComparison.Ordinal);
    Assert.Contains("Invoke pattern", Message(response), StringComparison.Ordinal);
    Assert.Empty(dialog.CoordinateCalls);
  }

  /// <summary>An app with no dialog open is APP_NOT_FOUND listing the windows that app does
  ///     show, so the caller sees what is there instead of guessing.</summary>
  [Fact]
  public void NoDialog_IsAppNotFoundListingTheWindowsThatExist()
  {
    FileDialogCandidate[] windows =
    [
      new(1, 4242, "Main Window", "Chrome_WidgetWin_1"),
      new(2, 4242, "Settings", "Chrome_WidgetWin_1"),
    ];

    BrokerResponse response = FileDialogDriver.NoDialog(4242, windows);

    Assert.Equal("app_not_found", Code(response));
    Assert.Contains("pid 4242", Message(response), StringComparison.Ordinal);
    Assert.Contains("'Main Window'", Message(response), StringComparison.Ordinal);
    Assert.Contains("'Settings'", Message(response), StringComparison.Ordinal);
  }

  /// <summary>Only a window of the target app whose class is a dialog counts, so a plain
  ///     window of that app is never mistaken for one.</summary>
  [Fact]
  public void DialogsFor_SelectsOnlyDialogClassWindowsOfTheTargetApp()
  {
    FileDialogCandidate[] windows =
    [
      new(1, 4242, "Main Window", "Chrome_WidgetWin_1"),
      new(2, 4242, "Open", "#32770"),
      new(3, 9999, "Save As", "#32770"),
    ];

    IReadOnlyList<FileDialogCandidate> dialogs = FileDialogDriver.DialogsFor(windows, 4242);

    _ = Assert.Single(dialogs);
    Assert.Equal("Open", dialogs[0].Title);
  }

  /// <summary>THE defect that made file_dialog useless for a browser upload: the dialog IS on
  ///     screen and belongs to a DIFFERENT process of the same app.
  ///     <para>Proven on a live desktop. Chrome's upload picker is a #32770 "Open" window
  ///     owned by pid 9292 while the browser window the caller named is pid 29040 - both
  ///     chrome.exe. The enumeration dropped owned windows before the pid filter ran, so
  ///     file_dialog answered APP_NOT_FOUND and listed window titles that did not include the
  ///     dialog the user was looking at. Naming the owning pid did not help either, because
  ///     the owned window was gone before the pid was consulted.</para>
  ///     <para>Ownership is what makes it findable: the dialog is reachable by following the
  ///     chain from the app's own window, which is what this asserts.</para></summary>
  [Fact]
  public void DialogsFor_FindsADialogOwnedByAnotherProcessOfTheSameApp()
  {
    FileDialogCandidate[] windows =
    [
      new(1, 29040, "form probe - Google Chrome", "Chrome_WidgetWin_1"),
      new(2, 9292, "Open", "#32770") { OwnerPid = 29040 },
    ];

    IReadOnlyList<FileDialogCandidate> dialogs = FileDialogDriver.DialogsFor(windows, 29040);

    _ = Assert.Single(dialogs);
    Assert.Equal("Open", dialogs[0].Title);
    Assert.Equal(9292, dialogs[0].Pid);
  }

  /// <summary>A dialog owned by an unrelated application is NOT this app's dialog, so one
  ///     application's file picker is never driven on another's behalf.</summary>
  [Fact]
  public void DialogsFor_IgnoresADialogOwnedByAnUnrelatedApp()
  {
    FileDialogCandidate[] windows =
    [
      new(1, 29040, "form probe - Google Chrome", "Chrome_WidgetWin_1"),
      new(2, 7777, "Open", "#32770") { OwnerPid = 8888 },
    ];

    Assert.Empty(FileDialogDriver.DialogsFor(windows, 29040));
  }

  /// <summary>An unowned dialog of the app's own pid is still found: the ownership rule adds a
  ///     way to match, it does not replace the pid match.</summary>
  [Fact]
  public void DialogsFor_StillFindsTheAppsOwnUnownedDialog()
  {
    FileDialogCandidate[] windows = [new(1, 4242, "Open", "#32770")];

    _ = Assert.Single(FileDialogDriver.DialogsFor(windows, 4242));
  }

  /// <summary>The address bar is never the file-name field - it is an Edit with a Value
  ///     pattern whose content is a folder, so matching it would type the path into the wrong
  ///     control. The named Edit wins over the ComboBox that shares its label.</summary>
  [Fact]
  public void SelectFileNameField_NeverChoosesTheAddressBar()
  {
    FileNameFieldCandidate[] candidates =
    [
      new(FileDialogDriver.AddressBarAutomationId, "Address", "Edit", true),
      new("1148", "File name:", "ComboBox", false),
      new("1152", "File name:", "Edit", false),
    ];

    Assert.Equal(2, FileDialogDriver.SelectFileNameField(candidates));
  }

  /// <summary>The shape a real Chrome open dialog actually has: the file-name Edit is nested
  ///     inside the file-name ComboBox and the two carry DIFFERENT AutomationIds (1148 for the
  ///     combo, 1152 for the edit). Deciding by id alone reaches the ComboBox and stops, and
  ///     the ComboBox accepts a Value write and discards it, so the read-back fails and every
  ///     browser upload is refused. The named Edit must win.</summary>
  [Fact]
  public void SelectFileNameField_PrefersTheNamedEditOverTheComboBoxWithADifferentId()
  {
    FileNameFieldCandidate[] candidates =
    [
      new(FileDialogDriver.AddressBarAutomationId, "Address", "Edit", true),
      new("1148", "File name:", "ComboBox", true),
      new("1152", "File name:", "Edit", true),
    ];

    Assert.Equal(2, FileDialogDriver.SelectFileNameField(candidates));
  }

  /// <summary>A dialog that names its ComboBox but gives the Edit no name still resolves to
  ///     the Edit, because an Edit carrying a known file-name id is the control that renders
  ///     the path.</summary>
  [Fact]
  public void SelectFileNameField_PrefersAnEditCarryingAKnownIdOverTheComboBox()
  {
    FileNameFieldCandidate[] candidates =
    [
      new("1148", "File name:", "ComboBox", true),
      new("1152", "", "Edit", true),
    ];

    Assert.Equal(1, FileDialogDriver.SelectFileNameField(candidates));
  }

  /// <summary>With no AutomationId match the accessible name decides, and the address bar
  ///     is still excluded even though it is the only other editable Edit.</summary>
  [Fact]
  public void SelectFileNameField_FallsBackToTheNameAndExcludesTheAddressBar()
  {
    FileNameFieldCandidate[] candidates =
    [
      new(FileDialogDriver.AddressBarAutomationId, "Address", "Edit", true),
      new("9999", "File name:", "Edit", true),
    ];

    Assert.Equal(1, FileDialogDriver.SelectFileNameField(candidates));
  }

  /// <summary>Two lone editable Edits and no id or name is a guess, and a guess types the
  ///     path into the wrong control, so the field is not resolved at all.</summary>
  [Fact]
  public void SelectFileNameField_RefusesToGuessBetweenTwoEditableEdits()
  {
    FileNameFieldCandidate[] candidates =
    [
      new("1", "First", "Edit", true),
      new("2", "Second", "Edit", true),
    ];

    Assert.Equal(-1, FileDialogDriver.SelectFileNameField(candidates));
  }

  /// <summary>A lone editable Edit IS the field, so a dialog whose ids this tool does not
  ///     know is still driven rather than refused.</summary>
  [Fact]
  public void SelectFileNameField_AcceptsALoneEditableEdit()
  {
    FileNameFieldCandidate[] candidates = [new("9999", "Name", "Edit", true)];

    Assert.Equal(0, FileDialogDriver.SelectFileNameField(candidates));
  }

  /// <summary>A modern Windows open dialog gives the file-name ComboBox and its editable
  ///     child Edit the SAME AutomationId, and the ComboBox advertises a Value pattern that
  ///     accepts the write and discards it. Choosing the ComboBox therefore reports a field
  ///     that cannot be written, which is what refused every browser upload. The Edit wins.
  ///     </summary>
  [Fact]
  public void SelectFileNameField_PrefersTheEditOverTheComboBoxThatSharesItsId()
  {
    FileNameFieldCandidate[] candidates =
    [
      new("1148", "File name:", "ComboBox", true),
      new("1148", "File name:", "Edit", true),
    ];

    Assert.Equal(1, FileDialogDriver.SelectFileNameField(candidates));
  }
}
