using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace eThangAgent.ComputerUse.Host;

/// <summary>One captured window raster: BGRA pixels, tightly packed, and the raster's own
///     pixel size.</summary>
/// <param name="Bgra">The pixels, four bytes per pixel in blue-green-red-alpha order.</param>
/// <param name="Width">The raster's width in pixels.</param>
/// <param name="Height">The raster's height in pixels.</param>
internal sealed record WindowRaster(byte[] Bgra, int Width, int Height);

/// <summary>The window-scoped capturer: the blank-detection math and the minimize policy are
///     unit-tested; the capture paths themselves (Windows.Graphics.Capture over D3D11, and
///     the GDI PrintWindow fallback, pointer rect, DPI note) need a live desktop and are
///     deferred to integration - no unit coverage is claimed for them.</summary>
public static partial class WindowCapture
{
  /// <summary>The minimize policy: true when the caller wants pixels. Observation
  ///     (tree-only) passes false and a minimized window is captured as-is (blank).</summary>
  public static bool ShouldRestoreForCapture(bool includeScreenshot) => includeScreenshot;

  /// <summary>Blank detection over BGRA pixels: all-alpha-zero (fully transparent) or
  ///     near-uniform (every sampled pixel identical within tolerance) frames carry no
  ///     actionable content. Sampling strides keep this O(n/64) for big windows.</summary>
  public static bool IsBlank(ReadOnlySpan<byte> bgra, int stride, int height, int tolerance = 2)
  {
    if (bgra.IsEmpty || stride < 4 || height <= 0)
    {
      return true;
    }

    BlankScan scan = new(tolerance);
    int sampleStep = Math.Max(1, bgra.Length / 4 / 4096);
    for (int y = 0; y < height; y++)
    {
      int row = y * stride;
      for (int x = 0; x + 3 < stride; x += 4 * sampleStep)
      {
        int o = row + x;
        if (!scan.Sample(bgra[o], bgra[o + 1], bgra[o + 2], bgra[o + 3]))
        {
          return false; // two clearly different opaque-ish pixels: not blank
        }
      }
    }

    return scan.IsBlankSoFar; // fully transparent, or fewer than two distinct samples
  }

  /// <summary>How many columns a raster sample grid has.</summary>
  internal const int SampleColumns = 32;

  /// <summary>Samples one raster as the grid the wire carries: the row count its shape
  ///     needs, and one RGB triple per cell taken at the cell's centre, row by row.</summary>
  internal static (int Columns, int Rows, byte[] Rgb) SampleRaster(WindowRaster raster)
  {
    ArgumentNullException.ThrowIfNull(raster);
    int rows = SampleRows(raster.Width, raster.Height, SampleColumns);
    return (SampleColumns, rows, SampleGrid(raster.Bgra, raster.Width, raster.Height, SampleColumns, rows));
  }

  /// <summary>How many rows a grid of <paramref name="columns"/> columns needs to keep its
  ///     cells roughly square over a raster of this shape; zero when the raster has no area.
  ///     </summary>
  public static int SampleRows(int width, int height, int columns) =>
      width <= 0 || height <= 0 || columns <= 0
          ? 0
          : Math.Clamp((int)Math.Round(columns * (double)height / width, MidpointRounding.AwayFromZero), 4, 128);

  /// <summary>The sampled colours of one raster: one RGB triple per grid cell, taken at the
  ///     cell's centre and laid out row by row.</summary>
  public static byte[] SampleGrid(byte[] bgra, int width, int height, int columns, int rows)
  {
    ArgumentNullException.ThrowIfNull(bgra);
    if (width <= 0 || height <= 0 || columns <= 0 || rows <= 0 || bgra.Length < width * height * 4)
    {
      throw new ArgumentException("the raster does not carry width * height BGRA pixels.", nameof(bgra));
    }

    byte[] rgb = new byte[columns * rows * 3];
    for (int row = 0; row < rows; row++)
    {
      int y = Math.Min(height - 1, (int)((row + 0.5) * height / rows));
      for (int column = 0; column < columns; column++)
      {
        int x = Math.Min(width - 1, (int)((column + 0.5) * width / columns));
        WriteCell(bgra, width, x, y, rgb, ((row * columns) + column) * 3);
      }
    }

    return rgb;
  }

  /// <summary>Writes one sampled pixel's red, green and blue into the grid, in that order.
  ///     </summary>
  private static void WriteCell(byte[] bgra, int width, int x, int y, byte[] rgb, int target)
  {
    int source = ((y * width) + x) * 4;
    rgb[target] = bgra[source + 2];
    rgb[target + 1] = bgra[source + 1];
    rgb[target + 2] = bgra[source];
  }

  /// <summary>Captures one window's raster: the platform's capture first, and the GDI
  ///     PrintWindow path only when that produced nothing. Null when neither did.</summary>
  /// <param name="window">The window handle to capture.</param>
  /// <param name="width">The window's width in pixels, for the GDI path.</param>
  /// <param name="height">The window's height in pixels, for the GDI path.</param>
  internal static WindowRaster? Capture(nint window, int width, int height)
  {
    if (window == 0 || width <= 0 || height <= 0)
    {
      return null;
    }

    WindowRaster? platform = WgcWindowCapture.TryCapture(window);
    return FirstRaster(
        platform is null ? null : Place(platform, width, height, VisibleOffset(window)),
        () => CaptureWithGdi(window, width, height));
  }

  /// <summary>Places a captured frame inside the window rect at the offset the frame's own
  ///     bounds sit at, so the raster covers the same region the GDI path renders. A frame that
  ///     already fills the rect is returned as it is; what the frame does not cover is
  ///     transparent.</summary>
  /// <param name="frame">The captured frame, at its own size.</param>
  /// <param name="width">The window rect's width.</param>
  /// <param name="height">The window rect's height.</param>
  /// <param name="offset">Where the frame's top-left corner sits inside the window rect.</param>
  internal static WindowRaster Place(WindowRaster frame, int width, int height, (int X, int Y) offset)
  {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width == width && frame.Height == height && offset.X == 0 && offset.Y == 0)
    {
      return frame;
    }

    byte[] pixels = new byte[width * height * 4];
    for (int y = 0; y < frame.Height; y++)
    {
      int targetY = y + offset.Y;
      if (targetY >= 0 && targetY < height)
      {
        CopyRow(frame, y, targetY, pixels, width, offset.X);
      }
    }

    return new WindowRaster(pixels, width, height);
  }

  /// <summary>Copies one row of the frame into the placed raster, clipping it to the rect.
  ///     </summary>
  private static void CopyRow(WindowRaster frame, int sourceY, int targetY, byte[] pixels, int width,
      int offsetX)
  {
    int sourceX = Math.Max(0, -offsetX);
    int targetX = Math.Max(0, offsetX);
    int count = Math.Min(frame.Width - sourceX, width - targetX);
    if (count <= 0)
    {
      return;
    }

    Buffer.BlockCopy(frame.Bgra, ((sourceY * frame.Width) + sourceX) * 4,
        pixels, ((targetY * width) + targetX) * 4, count * 4);
  }

  /// <summary>The offset the window's visible bounds sit at inside its window rect: the
  ///     platform's capture covers the visible bounds, while the window rect also carries the
  ///     invisible resize borders. Zero when DWM cannot state the visible bounds.</summary>
  private static (int X, int Y) VisibleOffset(nint window)
  {
    int size = Marshal.SizeOf<RealBrokerObserver.NativeRect>();
    if (DwmGetWindowAttribute(window, DwmwaExtendedFrameBounds, out RealBrokerObserver.NativeRect visible, size) != 0
        || !GetWindowRect(window, out RealBrokerObserver.NativeRect rect))
    {
      return (0, 0);
    }

    return (visible._left - rect._left, visible._top - rect._top);
  }

  /// <summary>The raster a capture attempt produced: the platform's when it gave one, else
  ///     whatever the fallback yields. The fallback does not run when the platform answered.
  ///     </summary>
  /// <param name="platform">The platform capture's raster, or null.</param>
  /// <param name="fallback">The GDI path.</param>
  internal static WindowRaster? FirstRaster(WindowRaster? platform, Func<WindowRaster?> fallback)
  {
    ArgumentNullException.ThrowIfNull(fallback);
    return platform ?? fallback();
  }

  /// <summary>The GDI path: the window rendered into a bitmap through PrintWindow with
  ///     PW_RENDERFULLCONTENT, so a window that draws with hardware acceleration at least
  ///     gets its composited surface.</summary>
  private static WindowRaster? CaptureWithGdi(nint window, int width, int height)
  {
    using Bitmap bmp = new(width, height, PixelFormat.Format32bppArgb);
    using (Graphics graphics = Graphics.FromImage(bmp))
    {
      nint hdc = graphics.GetHdc();
      try
      {
        _ = PrintWindow(window, hdc, 0x00000002 /* PW_RENDERFULLCONTENT */);
      }
      finally
      {
        graphics.ReleaseHdc(hdc);
      }
    }

    return FromBitmap(bmp);
  }

  /// <summary>A raster's pixels as a bitmap, for PNG encoding.</summary>
  /// <param name="raster">The raster to encode.</param>
  internal static Bitmap ToBitmap(WindowRaster raster)
  {
    ArgumentNullException.ThrowIfNull(raster);
    Bitmap bmp = new(raster.Width, raster.Height, PixelFormat.Format32bppArgb);
    BitmapData data = bmp.LockBits(new Rectangle(0, 0, raster.Width, raster.Height),
        ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
    try
    {
      Marshal.Copy(raster.Bgra, 0, data.Scan0, raster.Bgra.Length);
    }
    finally
    {
      bmp.UnlockBits(data);
    }

    return bmp;
  }

  /// <summary>A bitmap's pixels as a tightly packed BGRA raster.</summary>
  private static WindowRaster FromBitmap(Bitmap bmp)
  {
    byte[] pixels = new byte[bmp.Width * bmp.Height * 4];
    BitmapData data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height),
        ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    try
    {
      Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
    }
    finally
    {
      bmp.UnlockBits(data);
    }

    return new WindowRaster(pixels, bmp.Width, bmp.Height);
  }

  /// <summary>Accumulates the blank-detection scan state across sampled pixels: the
  ///     any-alpha flag, the first sample's color, and the sample count. Sample
  ///     returns false the moment two clearly different opaque-ish pixels prove the
  ///     frame is not blank.</summary>
  private struct BlankScan(int tolerance)
  {
    private readonly int Tolerance { get; } = tolerance;
    private bool AnyAlpha { get; set; }
    private byte FirstB { get; set; }
    private byte FirstG { get; set; }
    private byte FirstR { get; set; }
    private bool FirstTaken { get; set; }
    private int Sampled { get; set; }

    public bool Sample(byte b, byte g, byte r, byte a)
    {
      if (a != 0)
      {
        AnyAlpha = true;
      }

      if (!FirstTaken)
      {
        FirstB = b;
        FirstG = g;
        FirstR = r;
        FirstTaken = true;
      }
      else if (Math.Abs(b - FirstB) > Tolerance || Math.Abs(g - FirstG) > Tolerance || Math.Abs(r - FirstR) > Tolerance)
      {
        return false;
      }

      Sampled++;
      return true;
    }

    /// <summary>Fully transparent, or fewer than two distinct samples.</summary>
    public readonly bool IsBlankSoFar => !AnyAlpha || Sampled <= 1;
  }

  /// <summary>DWMWA_EXTENDED_FRAME_BOUNDS: the window's visible bounds, without the
  ///     invisible resize borders.</summary>
  private const int DwmwaExtendedFrameBounds = 9;

  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [LibraryImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  internal static partial bool PrintWindow(nint hWnd, nint hdcBlt, uint nFlags);

  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [LibraryImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool GetWindowRect(nint hWnd, out RealBrokerObserver.NativeRect rect);

  [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
  [LibraryImport("dwmapi.dll")]
  private static partial int DwmGetWindowAttribute(nint hWnd, int attribute, out RealBrokerObserver.NativeRect value, int size);
}
