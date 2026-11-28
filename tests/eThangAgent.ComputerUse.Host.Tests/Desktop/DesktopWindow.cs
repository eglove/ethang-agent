using System.Runtime.InteropServices;
using eThangAgent.TestSupport;

namespace eThangAgent.ComputerUse.Host.Tests.Desktop;

/// <summary>Stands one real window up on its own UI thread and hands the test its handle.
///     <para>The window is created, shown and pumped on a dedicated STA thread, because a
///     WinForms window only exists while its thread runs a message loop. The handle is
///     published once the window is visible, so a test that has the handle has a window UIA
///     can attach to. Disposal posts a close and joins that thread, so a test cannot leak a
///     window into the next one.</para>
///     <para>This is the only place in the suite that owns a window, which is why it is the
///     only place that has to reason about a message loop.</para></summary>
internal sealed partial class DesktopWindow : IDisposable
{
  private const uint WmClose = 0x0010;

  private readonly Thread _thread;
  private readonly ManualResetEventSlim _shown = new(initialState: false);
  private readonly ManualResetEventSlim _closed = new(initialState: false);
  private Exception? _startupFailure;

  /// <summary>Stands the window up and waits for it to be visible.</summary>
  /// <param name="create">Builds the form. Runs on the UI thread, so it may touch controls.
  ///     </param>
  /// <param name="onClosed">Runs on the UI thread after the message loop ends, which is the
  ///     only safe place to read a control's final state.</param>
  internal DesktopWindow(Func<Form> create, Action<Form>? onClosed = null)
  {
    ArgumentNullException.ThrowIfNull(create);
    _thread = new Thread(() => Run(create, onClosed))
    {
      IsBackground = true,
      Name = "probe-window",
    };
    _thread.SetApartmentState(ApartmentState.STA);
    _thread.Start();

    // The ceiling, not a latency contract: a window that never appears fails here instead
    // of hanging the run.
    if (!_shown.Wait(TestCeiling.Value))
    {
      throw new InvalidOperationException("the probe window did not become visible within the test ceiling");
    }

    if (_startupFailure is not null)
    {
      throw new InvalidOperationException("the probe window failed to start", _startupFailure);
    }
  }

  /// <summary>The window's native handle, valid until the window is disposed.</summary>
  internal nint Handle { get; private set; }

  /// <summary>The window's title, as the form set it.</summary>
  internal string Title { get; private set; } = string.Empty;

  /// <summary>Closes the window and joins its thread.
  ///     <para>Any window this process OWNS is closed first. A modal dialog - a file picker,
  ///     which is what a probe of the file-dialog path shows - runs its own message loop and
  ///     ignores a close aimed at the form that owns it, so closing the owner alone leaves the
  ///     dialog on screen and the UI thread inside the modal loop forever. That is a window a
  ///     test leaks onto the user's desktop and a teardown that waits out the whole ceiling for
  ///     every test that opened one.</para></summary>
  public void Dispose()
  {
    CloseOwnedWindows();
    if (Handle != 0)
    {
      _ = PostMessage(Handle, WmClose, 0, 0);
    }

    _ = _closed.Wait(TestCeiling.Value);
    _shown.Dispose();
    _closed.Dispose();
  }

  /// <summary>Closes every window THIS window owns, which is how a modal dialog it opened is
  ///     dismissed.
  ///     <para>The owner HANDLE is what is matched, not the owner pid. A pid names the whole
  ///     process, so matching on it would close a dialog another test in the same process had
  ///     open - which is exactly what happened when two desktop test classes ran in parallel:
  ///     one class's teardown dismissed the other's file dialog mid-test.</para></summary>
  private void CloseOwnedWindows()
  {
    foreach (FileDialogCandidate window in WindowFacts.TopLevelWindows())
    {
      if (window.OwnerHandle != 0 && window.OwnerHandle == Handle)
      {
        _ = PostMessage(window.Handle, WmClose, 0, 0);
      }
    }
  }

  private void Run(Func<Form> create, Action<Form>? onClosed)
  {
    try
    {
      using Form form = create();

      // The handle is captured as soon as it exists, and 'ready' is signalled from Shown.
      // Both are subscribed AFTER the factory has built the form, so neither may depend on
      // running before a handler the factory attached: a factory whose Shown handler blocks -
      // a modal dialog, for instance - would otherwise prevent this one from ever running and
      // the constructor would wait out the whole ceiling for a window that is already up.
      form.HandleCreated += (_, _) => Handle = form.Handle;
      form.Shown += (_, _) =>
      {
        Title = form.Text;
        _shown.Set();
      };
      Application.Run(form);
      onClosed?.Invoke(form);
    }
#pragma warning disable CA1031 // A failure on the UI thread has to reach the test thread, and this is what carries it.
    catch (Exception ex)
#pragma warning restore CA1031
    {
      _startupFailure = ex;
      _shown.Set();
    }
    finally
    {
      _closed.Set();
    }
  }

  [LibraryImport("user32.dll", EntryPoint = "PostMessageW"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool PostMessage(nint window, uint message, nint wParam, nint lParam);
}
