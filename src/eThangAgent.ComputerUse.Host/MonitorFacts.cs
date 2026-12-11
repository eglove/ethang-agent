using System.Runtime.InteropServices;

namespace eThangAgent.ComputerUse.Host;

/// <summary>One display as the broker sees it: the index a target names it by, the device
///     name, whether it is the primary display, its bounds in physical pixels (x, y, width,
///     height), and its effective DPI scale.</summary>
internal sealed record MonitorRow(int Index, string Name, bool Primary, int[] Bounds, double Scale);

/// <summary>The broker's display facts, read through Win32. A display is addressed by its
///     position in the enumeration, which is what a target names; the enumeration is re-read
///     on every request, so a display that was unplugged stops resolving instead of being
///     answered from a stale list.</summary>
internal static partial class MonitorFacts
{
  /// <summary>The primary-display flag in a monitor's info.</summary>
  private const uint MonInfoPrimary = 0x00000001;

  /// <summary>The effective-DPI selector: what the display is actually scaled to.</summary>
  private const int MdtEffectiveDpi = 0;

  /// <summary>Every display, in enumeration order, each carrying the index a target names it
  ///     by. An enumeration that yields nothing is an empty list rather than a failure: a
  ///     session with no display has no display to report.</summary>
  internal static List<MonitorRow> Enumerate()
  {
    List<MonitorRow> monitors = [];
    bool Collect(nint handle, nint hdc, nint rect, nint data)
    {
      _ = hdc;
      _ = rect;
      _ = data;
      MonitorInfoEx info = new() { _size = Marshal.SizeOf<MonitorInfoEx>() };
      if (!GetMonitorInfo(handle, ref info))
      {
        return true;
      }

      monitors.Add(new MonitorRow(
          monitors.Count,
          info._device,
          (info._flags & MonInfoPrimary) != 0,
          [info._monitor._left, info._monitor._top, info._monitor.Width, info._monitor.Height],
          ScaleFor(handle)));
      return true;
    }

    _ = EnumDisplayMonitors(0, 0, Collect, 0);
    return monitors;
  }

  /// <summary>Resolves one display by index against the live enumeration.</summary>
  internal static bool TryResolve(int index, out MonitorRow monitor, out string failure) =>
    Resolve(Enumerate(), index, out monitor, out failure);

  /// <summary>Resolves one display by index over a given enumeration. False with a message
  ///     naming the displays that do exist, so a caller that guessed an index is told what to
  ///     name instead.</summary>
  internal static bool Resolve(IReadOnlyList<MonitorRow> monitors, int index,
      out MonitorRow monitor, out string failure)
  {
    MonitorRow? found = monitors.FirstOrDefault(m => m.Index == index);
    if (found is not null)
    {
      monitor = found;
      failure = string.Empty;
      return true;
    }

    monitor = new MonitorRow(-1, string.Empty, false, [0, 0, 0, 0], 1);
    failure = monitors.Count == 0
      ? $"monitor {index} does not exist: this session reports no displays."
      : $"monitor {index} does not exist; this session reports {Describe(monitors)}.";
    return false;
  }

  /// <summary>The displays as one readable phrase: 'monitor 0 (primary) 2560x1440, monitor 1
  ///     1920x1080'.</summary>
  private static string Describe(IReadOnlyList<MonitorRow> monitors) =>
    string.Join(", ", monitors.Select(m =>
        $"monitor {m.Index}{(m.Primary ? " (primary)" : string.Empty)} {m.Bounds[2]}x{m.Bounds[3]}"));

  /// <summary>True when two screen rects (x, y, width, height) share at least one pixel. A
  ///     window that straddles two displays is on both, which is what a display's tree has to
  ///     say: the part of it that is on screen here is addressable here.</summary>
  internal static bool Intersects(int[] a, int[] b) =>
    a.Length >= 4 && b.Length >= 4
    && a[2] > 0 && a[3] > 0 && b[2] > 0 && b[3] > 0
    && a[0] < b[0] + b[2] && b[0] < a[0] + a[2]
    && a[1] < b[1] + b[3] && b[1] < a[1] + a[3];

  /// <summary>The display's effective DPI scale, or 1 when the read fails: a scale is
  ///     orientation for a caller reading the raster, never a coordinate conversion.</summary>
  private static double ScaleFor(nint monitor)
  {
    try
    {
      return GetDpiForMonitor(monitor, MdtEffectiveDpi, out uint dpiX, out _) == 0 && dpiX > 0
        ? dpiX / 96.0
        : 1.0;
    }
    catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
    {
      return 1.0;
    }
  }

  [StructLayout(LayoutKind.Sequential)]
  private struct MonitorRect
  {
    public int _left;
    public int _top;
    public int _right;
    public int _bottom;
    public readonly int Width => _right - _left;
    public readonly int Height => _bottom - _top;
  }

  /// <summary>The MONITORINFOEXW layout. The CharSet is UNICODE on the struct, not only on the
  ///     P/Invoke: Marshal.SizeOf reads the struct's own charset, so an ANSI-sized struct
  ///     reports a cbSize the API rejects and every display fails to resolve.</summary>
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  private struct MonitorInfoEx
  {
    public int _size;
    public MonitorRect _monitor;
    public MonitorRect _work;
    public uint _flags;

#pragma warning disable SYSLIB1054, CA1838 // Named decision: the device name is a fixed 32-char buffer inside the struct; a ByValTStr field is how that layout is expressed.
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
    public string _device;
#pragma warning restore SYSLIB1054, CA1838
  }

  private delegate bool MonitorEnumProc(nint monitor, nint hdc, nint rect, nint data);

  [LibraryImport("user32.dll", EntryPoint = "EnumDisplayMonitors"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc handler, nint data);

#pragma warning disable SYSLIB1054 // Named decision: the struct carries a fixed-size device-name buffer, which a source-generated marshaller cannot express.
  [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfoEx info);
#pragma warning restore SYSLIB1054

  [LibraryImport("shcore.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  private static partial int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);
}
