using System.Globalization;
using eThangAgent.TestSupport;
using FlaUI.Core.AutomationElements;

namespace eThangAgent.ComputerUse.Host.Tests.Desktop;

/// <summary>file_dialog driven end to end against a REAL Win32 common dialog: the broker's own
///     resolver, the real window enumeration that has to find the dialog, and the real UIA
///     surface that writes the path and presses the button.
///     <para>The defect this pins was a search that could not see the window it was looking
///     for. A browser's upload picker is a #32770 dialog owned by a helper process of the same
///     browser, and the enumeration dropped owned windows before the search ran, so the answer
///     was 'no dialog is open' while the dialog was on screen. A fake window list cannot
///     reproduce that: the list is the thing that was wrong.</para>
///     <para>Opt-in: it needs a desktop session that can show a window. Run it with
///     ETHANG_COMPUTER_USE_DESKTOP=1 and --filter-trait "Category=OptIn".</para></summary>
[Trait("Category", "OptIn")]
public class FileDialogOnADesktopTests
{
  private const string OptInVariable = "ETHANG_COMPUTER_USE_DESKTOP";

  private static void RequireDesktop() =>
    OptInTest.SkipUnlessEnabled(OptInVariable,
        "and a desktop session that can show a window (these drive a real file dialog through UIA).");

  /// <summary>The enumeration sees an owned #32770 dialog at all: the fact the search depends
  ///     on, asked of the live desktop rather than of a fixture.
  ///     <para>A real OpenFileDialog is owned by the form that shows it, so if the enumeration
  ///     dropped owned windows this dialog would be absent from the list it produces - which
  ///     is exactly what made a browser's upload picker invisible.</para></summary>
  [Fact]
  public void TopLevelWindows_SeesAnOwnedDialog_AndNamesThePidThatOwnsIt()
  {
    RequireDesktop();
    using OpenDialogProbe probe = new();

    List<FileDialogCandidate> windows = WindowFacts.TopLevelWindows();

    FileDialogCandidate dialog = Assert.Single(windows, w => w.Handle == probe.DialogHandle);
    Assert.Equal("#32770", dialog.ClassName);
    Assert.NotEqual(0, dialog.OwnerPid);

    // The dialog is owned by the form that showed it. The two pids may be the same process
    // (a WinForms dialog lives in its owner's process) or different ones (a browser's picker
    // lives in a helper process), so the assertion is on the RELATIONSHIP, not on inequality:
    // what matters is that the search can follow ownership from the app's window to the dialog.
    Assert.Contains(WindowFacts.TopLevelWindows(), w => w.Pid == dialog.OwnerPid);
  }

  /// <summary>The dialog is FOUND by the app's pid even though the dialog belongs to a
  ///     different process: Chrome's picker is owned by a helper process, so a search that
  ///     matched on the app's pid alone answered app_not_found on a live desktop.</summary>
  [Fact]
  public void DialogsFor_FindsTheOwnedDialog_FromTheOwnerPid()
  {
    RequireDesktop();
    using OpenDialogProbe probe = new();

    IReadOnlyList<FileDialogCandidate> dialogs =
        FileDialogDriver.DialogsFor(WindowFacts.TopLevelWindows(), probe.OwnerPid);

    Assert.Contains(dialogs, d => d.Handle == probe.DialogHandle);
  }

  /// <summary>The file-name field of a REAL dialog is a control that carries a Value pattern,
  ///     which is what makes the path writable at all.
  ///     <para>Proven on a live desktop: a Win32 open dialog's file name is a ComboBox whose
  ///     editable child Edit carries the pattern, so a search that stopped at the ComboBox
  ///     found no Value pattern and refused every upload with 'the file-name field exposes no
  ///     Value pattern' - the dialog was found, and then could not be driven.</para>
  ///     <para>The write itself is not exercised here: a UIA call cannot drive a MODAL dialog
  ///     from inside its own process, because the provider never answers while the modal loop
  ///     owns the thread. That is a property of testing in-process, not of the action - the
  ///     drive sequence is pinned end to end over a fake surface in FileDialogDriverTests.
  ///     </para></summary>
  [Fact]
  public void FileDialog_OnARealDialog_FindsAFileNameFieldThatCarriesAValuePattern()
  {
    RequireDesktop();
    using OpenDialogProbe probe = new();
    using Uia3Session uia = new();
    AutomationElement dialog = uia.FromHandle(probe.DialogHandle)!;

    // Some descendants of a real dialog do not support AutomationId at all, so each fact is
    // read defensively - which is what the production surface does too.
    AutomationElement[] descendants = dialog.FindAllDescendants();
    List<FileNameFieldCandidate> candidates = [];
    foreach (AutomationElement descendant in descendants)
    {
      candidates.Add(new FileNameFieldCandidate(
          Fact(descendant, static e => e.AutomationId),
          Fact(descendant, static e => e.Name),
          descendant.ControlType.ToString(),
          descendant.Patterns.Value.IsSupported));
    }

    int chosen = FileDialogDriver.SelectFileNameField(candidates);
    Assert.True(chosen >= 0, "the real dialog's file-name field was not identified");

    // The chosen control, or a child of it, must carry the Value pattern the write goes
    // through - which is what the surface resolves before writing.
    AutomationElement field = descendants[chosen];
    bool writable = field.Patterns.Value.IsSupported
        || field.FindAllDescendants().Any(static child => child.Patterns.Value.IsSupported);
    Assert.True(writable, $"the identified field '{field.Name}' ({field.ControlType}) carries no Value pattern, so the path could never be written");
  }

  /// <summary>An app with no dialog open still answers app_not_found naming the windows it
  ///     does show, so the refusal stays followable now that owned windows are enumerated.
  ///     </summary>
  [Fact]
  public void FileDialog_WithNoDialogOpen_IsTheTypedRefusal()
  {
    RequireDesktop();
    using DesktopWindow window = new(() => new ProbeForm());
    FileDialogResolver resolver = new(
        handle => new Uia3Session().FromHandle(handle),
        WindowFacts.ForegroundPid,
        WindowFacts.WindowsOfPid,
        WindowFacts.TitleOf);

    BrokerResponse response = resolver.Run(
        System.Text.Json.JsonElement.Parse(
            $"{{\"path\":\"C:\\\\probe.txt\",\"app_ref\":{{\"pid\":{Environment.ProcessId}}}}}"),
        _ => true,
        Thread.Sleep);

    Assert.Equal("app_not_found", response.Error?.Code);
  }

  /// <summary>One element fact, or an empty string when the element does not support it.
  ///     </summary>
  private static string Fact(AutomationElement element, Func<AutomationElement, string> read)
  {
    try
    {
      return read(element) ?? string.Empty;
    }
    catch (Exception ex) when (ex is FlaUI.Core.Exceptions.FlaUIException or System.Runtime.InteropServices.COMException)
    {
      return string.Empty;
    }
  }

  /// <summary>A form that shows a real OpenFileDialog on its own UI thread and hands the test
  ///     the dialog's handle, its pid, and the pid of the window that owns it.</summary>
  private sealed class OpenDialogProbe : IDisposable
  {
    private readonly DesktopWindow _window;

    internal OpenDialogProbe()
    {
      // The owner form and the dialog are both owned by the window harness: it creates the
      // owner on the UI thread and disposes it as the window closes, and the dialog is
      // disposed by the using block in ShowIt. Nothing here outlives the probe.
      _window = new DesktopWindow(
          () =>
          {
            Form owner = new() { Text = "eThang owner " + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) };

            // Posted rather than shown inline: ShowDialog runs a modal message loop that does
            // not return until the dialog closes, so showing it inside the Shown handler would
            // block every handler after this one - including the harness's own 'ready' signal.
            owner.Shown += (_, _) => _ = owner.BeginInvoke(() => ShowIt(owner));
            return owner;
          });

      DialogHandle = WaitForDialog();
      (DialogPid, OwnerPid) = PidsOf(DialogHandle);
    }

    /// <summary>Shows the dialog modally on the UI thread. It is disposed when the dialog
    ///     closes, which is what the driver's button press makes it do.</summary>
    private static void ShowIt(Form owner)
    {
      using OpenFileDialog dialog = new()
      {
        Title = "eThang open probe " + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
      };
      _ = dialog.ShowDialog(owner);
    }

    internal nint DialogHandle { get; }

    internal int DialogPid { get; }

    internal int OwnerPid { get; }

    public void Dispose() => _window.Dispose();

    private static nint WaitForDialog()
    {
      DateTimeOffset deadline = DateTimeOffset.UtcNow + TestCeiling.Value;
      while (DateTimeOffset.UtcNow < deadline)
      {
        FileDialogCandidate? found = WindowFacts.TopLevelWindows()
            .FirstOrDefault(w => w.ClassName == "#32770" && w.Title.StartsWith("eThang open probe", StringComparison.Ordinal));
        if (found is not null)
        {
          return found.Handle;
        }

        Thread.Sleep(50);
      }

      throw new InvalidOperationException("the probe file dialog never appeared within the test ceiling");
    }

    private static (int DialogPid, int OwnerPid) PidsOf(nint dialog)
    {
      FileDialogCandidate candidate = WindowFacts.TopLevelWindows().Single(w => w.Handle == dialog);
      return (candidate.Pid, candidate.OwnerPid);
    }
  }
}
