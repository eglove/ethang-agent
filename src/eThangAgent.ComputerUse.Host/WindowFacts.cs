using System.Runtime.InteropServices;
using System.Text;

namespace eThangAgent.ComputerUse.Host;

/// <summary>The broker's window facts, read through Win32: the visible top-level windows
///     with their owning pid, title, class name, and rect, plus the foreground pid. The
///     observation surface and the file-dialog search read the same enumeration, so the two
///     can never disagree about which windows an app shows.</summary>
internal static partial class WindowFacts
{
  /// <summary>The GW_OWNER relationship: the window that owns this one, or 0.</summary>
  private const uint GwOwner = 4;

  /// <summary>Every visible top-level window, in enumeration order, INCLUDING owned ones,
  ///     each carrying the pid of its owner. A window that fails mid-read (dead, hung,
  ///     protected) is skipped rather than aborting the walk.
  ///     <para>Owned windows are enumerated rather than dropped because a browser's file
  ///     picker is one: it is a #32770 window owned by a helper process of the same browser,
  ///     so an enumeration that dropped owned windows made it invisible to the file-dialog
  ///     search while it was plainly on screen. Whether a window counts as top-level for a
  ///     given purpose is the caller's decision, and <see cref="WindowsOfPid"/> is the
  ///     caller that still wants only the app's own.</para></summary>
  internal static List<FileDialogCandidate> TopLevelWindows()
  {
    List<FileDialogCandidate> windows = [];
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
        nint owner = GetWindow(hwnd, GwOwner);
        windows.Add(new FileDialogCandidate(hwnd, pid, Title(hwnd), ClassName(hwnd))
        {
          OwnerPid = OwnerPidOf(owner),
          OwnerHandle = owner,
        });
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

  /// <summary>The visible unowned windows of one pid, as handles, in enumeration order: the
  ///     app's own windows, which is what a 'the app now shows' question means.</summary>
  internal static IReadOnlyList<nint> WindowsOfPid(int pid) =>
    [.. TopLevelWindows().Where(w => w.Pid == pid && w.OwnerPid == 0).Select(static w => w.Handle)];

  /// <summary>The pid of the given owner window, or 0 when there is no owner.</summary>
  private static int OwnerPidOf(nint owner)
  {
    if (owner == 0)
    {
      return 0;
    }

    _ = GetWindowThreadProcessId(owner, out int pid);
    return pid;
  }

  /// <summary>A window's title, or null when it has none.</summary>
  internal static string? TitleOf(nint window)
  {
    string title = Title(window);
    return title.Length == 0 ? null : title;
  }

  /// <summary>The pid that owns the foreground window, or -1 when none does.</summary>
  internal static int ForegroundPid()
  {
    nint window = GetForegroundWindow();
    _ = GetWindowThreadProcessId(window, out int pid);
    return pid;
  }

  /// <summary>A window's class name, empty when it cannot be read.</summary>
  internal static string ClassNameOf(nint window) => ClassName(window);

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
  private static partial nint GetWindow(nint hwnd, uint relationship);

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
