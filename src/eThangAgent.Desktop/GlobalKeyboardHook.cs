using System.ComponentModel;
using System.Runtime.InteropServices;

namespace eThangAgent.Desktop;

/// <summary>Installs a low-level Windows keyboard hook (WH_KEYBOARD_LL) that feeds Escape
///     key messages to <see cref="DoubleEscapeGesture"/> system-wide, regardless of which
///     window has focus. The hook procedure runs on the thread that installed the hook;
///     the callback must be non-blocking and is invoked when the gesture completes.</summary>
internal sealed partial class GlobalKeyboardHook : IDisposable
{
  internal const int WmKeyDown = 0x0100;
  internal const int WmKeyUp = 0x0101;
  internal const int WmSysKeyDown = 0x0104;
  internal const int WmSysKeyUp = 0x0105;
  internal const uint InjectedFlags = 0x10 | 0x02;
  internal const uint VkEscape = 0x1B;

  private const int WH_KEYBOARD_LL = 13;
  // KBDLLHOOKSTRUCT layout: vkCode at byte 0, scanCode at 4, flags at 8.
  private const int FlagsOffset = 8;

  private readonly HookProc _hookProc;
  private readonly Action _onEscapeDoublePress;
  private readonly DoubleEscapeGesture _gesture;
  private nint _hookId;
  private bool _disposed;

  private delegate nint HookProc(int nCode, nuint wParam, nint lParam);

  [LibraryImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowsHookExW"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static partial nint SetWindowsHookEx(int idHook, HookProc lpfn, nint hMod, uint dwThreadId);

  [LibraryImport("user32.dll", SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool UnhookWindowsHookEx(nint hhk);

  [LibraryImport("user32.dll", SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static partial nint CallNextHookEx(nint hhk, int nCode, nuint wParam, nint lParam);

  [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16, EntryPoint = "GetModuleHandleW"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static partial nint GetModuleHandle(string? lpModuleName);

  /// <summary>Installs the keyboard hook over <paramref name="gesture"/>; invokes
  ///     <paramref name="onEscapeDoublePress"/> when the gesture completes.</summary>
  internal GlobalKeyboardHook(DoubleEscapeGesture gesture, Action onEscapeDoublePress)
  {
    ArgumentNullException.ThrowIfNull(gesture);
    ArgumentNullException.ThrowIfNull(onEscapeDoublePress);
    _gesture = gesture;
    _onEscapeDoublePress = onEscapeDoublePress;
    _hookProc = HookCallback;
    nint moduleHandle = GetModuleHandle(null);
    _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _hookProc, moduleHandle, 0);
    if (_hookId == 0)
    {
      throw new Win32Exception(Marshal.GetLastWin32Error());
    }
  }

  /// <summary>Translates one raw keyboard message for the gesture. Returns true when the
  ///     message completes a double-press.</summary>
  internal static bool HandleKeyMessage(DoubleEscapeGesture gesture, int message, uint virtualKey, uint flags)
  {
    ArgumentNullException.ThrowIfNull(gesture);
    if (virtualKey != VkEscape)
    {
      return false;
    }

    if (message is WmKeyUp or WmSysKeyUp)
    {
      gesture.KeyUp();
      return false;
    }

    return message switch
    {
      WmKeyDown => gesture.KeyDown(injected: (flags & InjectedFlags) != 0, systemKey: false),
      WmSysKeyDown => gesture.KeyDown(injected: (flags & InjectedFlags) != 0, systemKey: true),
      _ => false,
    };
  }

  private nint HookCallback(int nCode, nuint wParam, nint lParam)
  {
    if (nCode >= 0)
    {
      uint virtualKey = unchecked((uint)Marshal.ReadInt32(lParam));
      uint flags = unchecked((uint)Marshal.ReadInt32(lParam + FlagsOffset));
      if (HandleKeyMessage(_gesture, unchecked((int)wParam), virtualKey, flags))
      {
        _onEscapeDoublePress();
      }
    }

    return CallNextHookEx(_hookId, nCode, wParam, lParam);
  }

  ~GlobalKeyboardHook() => Unhook();

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    Unhook();
    GC.SuppressFinalize(this);
  }

  private void Unhook()
  {
    nint hookId = Interlocked.Exchange(ref _hookId, 0);
    if (hookId != 0)
    {
      _ = UnhookWindowsHookEx(hookId);
    }
  }
}
