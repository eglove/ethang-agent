using System.Runtime.InteropServices;
using System.Text;

namespace eThangAgent.ComputerUse.Host;

/// <summary>One visible top-level window as the Win32 enumeration reports it: its handle,
///     owning pid, title, and window class name. A caller decides which of them count for
///     its purpose; the enumeration itself hides nothing.</summary>
internal sealed record TopLevelWindow(nint Handle, int Pid, string Title, string ClassName);

/// <summary>The broker's window facts, read through Win32: the visible top-level windows with
///     their owning pid, title, and class name, plus the foreground pid.</summary>
internal static partial class WindowFacts
{
  /// <summary>Every visible top-level window, in enumeration order, INCLUDING owned ones: an
  ///     owned window is still on screen, and a popup a control opens is owned rather than
  ///     unowned. A window that fails mid-read (dead, hung, protected) is skipped rather than
  ///     aborting the walk.</summary>
  internal static List<TopLevelWindow> TopLevelWindows()
  {
    List<TopLevelWindow> windows = [];
    bool Handler(nint hwnd, nint parameter)
    {
      _ = parameter;
      try
      {
        if (!IsWindowVisible(hwnd))
        {
          return true;
        }

        _ = GetWindowThreadProcessId(hwnd, out int pid);
        windows.Add(new TopLevelWindow(hwnd, pid, Title(hwnd), ClassName(hwnd)));
      }
#pragma warning disable CA1031 // Named decision: one dead window must not abort the enumeration.
      catch (Exception)
      {
        // skip the failing window and continue
      }
#pragma warning restore CA1031

      return true;
    }

    _ = EnumWindows(Handler, 0);
    return windows;
  }

  /// <summary>The window that holds focus, or null when none does.</summary>
  internal static TopLevelWindow? ForegroundWindow()
  {
    nint window = GetForegroundWindow();
    if (window == 0)
    {
      return null;
    }

    _ = GetWindowThreadProcessId(window, out int pid);
    return new TopLevelWindow(window, pid, Title(window), ClassName(window));
  }

  /// <summary>The pid that owns the foreground window, or -1 when none does.</summary>
  internal static int ForegroundPid()
  {
    nint window = GetForegroundWindow();
    _ = GetWindowThreadProcessId(window, out int pid);
    return pid;
  }

  private static string Title(nint hwnd)
  {
    int length = GetWindowTextLength(hwnd);
    if (length == 0)
    {
      return string.Empty;
    }

    StringBuilder sb = new(length + 1);
    _ = GetWindowText(hwnd, sb, sb.Capacity);
    return sb.ToString();
  }

  private static string ClassName(nint hwnd)
  {
    StringBuilder sb = new(256);
    _ = GetClassName(hwnd, sb, sb.Capacity);
    return sb.ToString();
  }

  private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

  [LibraryImport("user32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool EnumWindows(EnumWindowsProc handler, nint lParam);

  [LibraryImport("user32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool IsWindowVisible(nint hwnd);

  [LibraryImport("user32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static partial uint GetWindowThreadProcessId(nint hwnd, out int pid);

  [LibraryImport("user32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static partial nint GetForegroundWindow();

#pragma warning disable SYSLIB1054, CA1838 // Named decision (T12-13 precedent): LibraryImport cannot marshal StringBuilder; DllImport with CharSet.Unicode plus a char buffer marshals identically here.
  [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static extern int GetWindowText(nint hwnd, [Out] StringBuilder text, int maxCount);

  [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static extern int GetClassName(nint hwnd, [Out] StringBuilder text, int maxCount);
#pragma warning restore SYSLIB1054

  [LibraryImport("user32.dll", EntryPoint = "GetWindowTextLengthW"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static partial int GetWindowTextLength(nint hwnd);
}
