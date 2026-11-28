using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace eThangAgent.ComputerUse.Host;

/// <summary>The real foreground-identity read: the process's executable file name and its
///     main window title. Every failure mode a dead or protected process produces - a
///     missing process, a refused module read, a window without text - resolves to the
///     facts it could not read rather than throwing.</summary>
internal static partial class ForegroundIdentityRead
{
  /// <summary>The identity of one pid: the exe file name from the process's main module
  ///     and the title of the first visible top-level window it owns.</summary>
  internal static ForegroundIdentity Read(int pid)
  {
    return pid <= 0
      ? ForegroundIdentity.Unavailable
      : new ForegroundIdentity(ExeName(pid), WindowTitle(pid));
  }

  private static string? ExeName(int pid)
  {
    try
    {
      using Process process = Process.GetProcessById(pid);
      string path = process.MainModule?.FileName ?? string.Empty;
      return path.Length == 0 ? null : AppIdentity.Resolve(pid, path, _ => null).ExeName;
    }
    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
    {
      return null;
    }
  }

  private static string? WindowTitle(int pid)
  {
    nint found = 0;
    bool Handler(nint window, nint parameter)
    {
      _ = parameter;
      _ = GetWindowThreadProcessId(window, out int owner);
      if (owner != pid || !IsWindowVisible(window))
      {
        return true;
      }

      found = window;
      return false;
    }

    _ = EnumWindows(Handler, 0);
    if (found == 0)
    {
      return null;
    }

    int length = GetWindowTextLength(found);
    if (length <= 0)
    {
      return null;
    }

    StringBuilder text = new(length + 1);
    _ = GetWindowText(found, text, text.Capacity);
    string title = text.ToString();
    return title.Length == 0 ? null : title;
  }

  private delegate bool EnumWindowsProc(nint window, nint parameter);

  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [LibraryImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool EnumWindows(EnumWindowsProc callback, nint parameter);

  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [LibraryImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool IsWindowVisible(nint window);

  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [LibraryImport("user32.dll")]
  private static partial uint GetWindowThreadProcessId(nint window, out int pid);

  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [LibraryImport("user32.dll", EntryPoint = "GetWindowTextLengthW")]
  private static partial int GetWindowTextLength(nint window);

#pragma warning disable SYSLIB1054, CA1838 // Named decision (RealBrokerObserver precedent): LibraryImport cannot marshal StringBuilder; DllImport with CharSet.Unicode plus a char buffer marshals identically here.
  [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static extern int GetWindowText(nint window, [Out] StringBuilder text, int maxCount);
#pragma warning restore SYSLIB1054
};
