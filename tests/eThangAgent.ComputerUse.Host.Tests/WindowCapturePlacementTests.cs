namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>The capture seam's own policy: the platform's raster is placed inside the window
///     rect at the offset its visible bounds sit at, so the raster covers the same region the
///     GDI path renders, and the GDI path runs only when the platform gave no raster.</summary>
public class WindowCapturePlacementTests
{
  private static WindowRaster Solid(int width, int height, byte value)
  {
    byte[] pixels = new byte[width * height * 4];
    for (int i = 0; i < pixels.Length; i += 4)
    {
      pixels[i] = value;
      pixels[i + 1] = value;
      pixels[i + 2] = value;
      pixels[i + 3] = 255;
    }

    return new WindowRaster(pixels, width, height);
  }

  private static byte AlphaAt(WindowRaster raster, int x, int y) =>
      raster.Bgra[(((y * raster.Width) + x) * 4) + 3];

  [Fact]
  public void Place_FrameFillingTheRect_IsReturnedAsItIs()
  {
    WindowRaster frame = Solid(4, 4, 200);
    Assert.Same(frame, WindowCapture.Place(frame, 4, 4, (0, 0)));
  }

  [Fact]
  public void Place_FrameSmallerThanTheRect_LandsAtTheOffset()
  {
    WindowRaster placed = WindowCapture.Place(Solid(2, 2, 200), 4, 4, (1, 1));
    Assert.Equal(4, placed.Width);
    Assert.Equal(4, placed.Height);
    Assert.Equal(255, AlphaAt(placed, 1, 1));
    Assert.Equal(255, AlphaAt(placed, 2, 2));
    Assert.Equal(0, AlphaAt(placed, 0, 0));
    Assert.Equal(0, AlphaAt(placed, 3, 3));
  }

  [Fact]
  public void Place_FrameLargerThanTheRect_IsClipped()
  {
    WindowRaster placed = WindowCapture.Place(Solid(4, 4, 200), 2, 2, (0, 0));
    Assert.Equal(2, placed.Width);
    Assert.Equal(2, placed.Height);
    Assert.Equal(255, AlphaAt(placed, 1, 1));
  }

  [Fact]
  public void Place_NegativeOffset_ClipsFromTheLeftAndTop()
  {
    WindowRaster placed = WindowCapture.Place(Solid(2, 2, 200), 2, 2, (-1, -1));
    Assert.Equal(255, AlphaAt(placed, 0, 0));
    Assert.Equal(0, AlphaAt(placed, 1, 1));
  }

  [Fact]
  public void FirstRaster_PlatformRasterWins_AndTheFallbackDoesNotRun()
  {
    WindowRaster platform = Solid(2, 2, 200);
    WindowRaster? chosen = WindowCapture.FirstRaster(platform, () => throw new InvalidOperationException("the fallback ran"));
    Assert.Same(platform, chosen);
  }

  [Fact]
  public void FirstRaster_NoPlatformRaster_UsesTheFallback()
  {
    WindowRaster fallback = Solid(2, 2, 90);
    Assert.Same(fallback, WindowCapture.FirstRaster(null, () => fallback));
  }

  [Fact]
  public void Capture_NoWindow_IsNothing() => Assert.Null(WindowCapture.Capture(0, 100, 100));

  [Fact]
  public void ToBitmap_CarriesTheRastersPixels()
  {
    WindowRaster raster = new([10, 20, 30, 255, 40, 50, 60, 255], 2, 1);
    using Bitmap bmp = WindowCapture.ToBitmap(raster);
    Assert.Equal(2, bmp.Width);
    Assert.Equal(1, bmp.Height);
    Assert.Equal(Color.FromArgb(255, 30, 20, 10), bmp.GetPixel(0, 0));
    Assert.Equal(Color.FromArgb(255, 60, 50, 40), bmp.GetPixel(1, 0));
  }
}
