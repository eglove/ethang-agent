using System.Runtime.InteropServices;

namespace eThangAgent.Desktop;

/// <summary>
/// A low-level global keyboard hook that detects Esc key presses system-wide,
/// regardless of which window has focus. Used for the Esc x2 force-cancel gesture.
/// The hook is installed on the UI thread and must be disposed to unhook.
/// </summary>
internal sealed partial class GlobalKeyboardHook : IDisposable
{
  private const int WH_KEYBOARD_LL = 13;
  private const int WM_KEYDOWN = 0x0100;
  private const int WM_SYSKEYDOWN = 0x0104;
  private const int VK_ESCAPE = 0x1B;

  private readonly nint _hookId;
  private readonly HookProc _hookProc;
  private readonly Action _onEscapeDoublePress;
  private readonly int _windowMs;
  private long _lastEscTicks;
  private bool _disposed;

  /// <summary>
  /// Callback type for the low-level keyboard hook.
  /// </summary>
  private delegate nint HookProc(int nCode, nuint wParam, nint lParam);

  [LibraryImport("user32.dll", SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static partial nint SetWindowsHookEx(int idHook, HookProc lpfn, nint hMod, uint dwThreadId);

  [LibraryImport("user32.dll", SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool UnhookWindowsHookEx(nint hhk);

  [LibraryImport("user32.dll", SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static partial nint CallNextHookEx(nint hhk, int nCode, nuint wParam, nint lParam);

  [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static partial nint GetModuleHandle(string? lpModuleName);

  /// <summary>
  /// Installs a global keyboard hook that invokes <paramref name="onEscapeDoublePress"/>
  /// when the Esc key is pressed twice within the specified time window.
  /// </summary>
  /// <param name="onEscapeDoublePress">The action to invoke when Esc x2 is detected.</param>
  /// <param name="windowMs">The time window in milliseconds within which two Esc presses count as a double press.</param>
  public GlobalKeyboardHook(Action onEscapeDoublePress, int windowMs = 1000)
  {
    _onEscapeDoublePress = onEscapeDoublePress ?? throw new ArgumentNullException(nameof(onEscapeDoublePress));
    _windowMs = windowMs;
    _hookProc = HookCallback;
    nint moduleHandle = GetModuleHandle(null);
    _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _hookProc, moduleHandle, 0);
    if (_hookId == 0)
    {
      throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }
  }

  /// <summary>
  /// The hook callback. Runs on the thread that installed the hook (the UI thread).
  /// Detects Esc key presses and invokes the callback when two occur within the window.
  /// </summary>
  private nint HookCallback(int nCode, nuint wParam, nint lParam)
  {
    if (nCode >= 0 && (wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN))
    {
      int vkCode = Marshal.ReadInt32(lParam);
      if (vkCode == VK_ESCAPE)
      {
        long now = Environment.TickCount64;
        if (now - _lastEscTicks <= _windowMs && _lastEscTicks != 0)
        {
          _lastEscTicks = 0;
          _onEscapeDoublePress();
        }
        else
        {
          _lastEscTicks = now;
        }
      }
    }
    return CallNextHookEx(_hookId, nCode, wParam, lParam);
  }

  /// <summary>
  /// Finalizer: unhook the keyboard hook if Dispose was not called.
  /// </summary>
  ~GlobalKeyboardHook()
  {
    if (_hookId != 0)
    {
      _ = UnhookWindowsHookEx(_hookId);
    }
  }

  /// <summary>
  /// Removes the global keyboard hook.
  /// </summary>
  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }
    _disposed = true;
    if (_hookId != 0)
    {
      _ = UnhookWindowsHookEx(_hookId);
    }
    GC.SuppressFinalize(this);
  }
}
