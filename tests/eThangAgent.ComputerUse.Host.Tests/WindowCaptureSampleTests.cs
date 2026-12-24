namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>The raster sample: a coarse grid of the window's colours, one RGB triple per
///     cell taken at the cell's centre, with rows that keep the cells roughly square.</summary>
public class WindowCaptureSampleTests
{
  private static byte[] Solid(int width, int height, byte b, byte g, byte r)
  {
    byte[] pixels = new byte[width * height * 4];
    for (int i = 0; i < pixels.Length; i += 4)
    {
      pixels[i] = b;
      pixels[i + 1] = g;
      pixels[i + 2] = r;
      pixels[i + 3] = 255;
    }

    return pixels;
  }

  private static void SetRed(byte[] pixels, int width, int x, int y, byte red) =>
      pixels[(((y * width) + x) * 4) + 2] = red;

  [Fact]
  public void SampleGrid_ASolidRaster_IsOneColourInRgbOrder()
  {
    byte[] rgb = WindowCapture.SampleGrid(Solid(8, 8, 10, 20, 30), 8, 8, columns: 2, rows: 2);
    Assert.Equal([30, 20, 10, 30, 20, 10, 30, 20, 10, 30, 20, 10], rgb);
  }

  [Fact]
  public void SampleGrid_TakesEachCellsCentre()
  {
    // A 4x4 raster on a 2x2 grid samples the pixels (1,1), (3,1), (1,3) and (3,3).
    byte[] pixels = Solid(4, 4, 0, 0, 0);
    SetRed(pixels, 4, 3, 3, 200);

    byte[] rgb = WindowCapture.SampleGrid(pixels, 4, 4, columns: 2, rows: 2);

    Assert.Equal(200, rgb[9]);
    Assert.Equal(0, rgb[6]);
  }

  [Fact]
  public void SampleGrid_ARasterTooSmallForItsGrid_FailsClosed() =>
      Assert.Throws<ArgumentException>(() => WindowCapture.SampleGrid(new byte[4], 8, 8, columns: 2, rows: 2));

  [Fact]
  public void SampleRows_KeepsCellsRoughlySquare() =>
      Assert.Equal(18, WindowCapture.SampleRows(1920, 1080, 32));

  [Fact]
  public void SampleRows_ARasterWithNoArea_IsZero() =>
      Assert.Equal(0, WindowCapture.SampleRows(0, 1080, 32));
};
