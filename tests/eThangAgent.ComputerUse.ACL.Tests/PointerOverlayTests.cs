using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>The overlay is drawn whenever a screenshot is delivered, and the marker count
///     matches the `at` line count. The raster is a synthetic solid PNG built with WPF
///     imaging itself, so the assertion is over real pixels rather than a mock.</summary>
public class PointerOverlayTests
{
  [Fact]
  public void Encode_DrawsAMarkerAtEachPointTheAtLinesName()
  {
    // Two markers over a solid raster: the pixels under them must change, and the pixels
    // elsewhere must not.
    byte[] png = SolidPng(400, 300, Colors.CornflowerBlue);
    PointerOverlay overlay = new([(100, 100, 1), (300, 200, 2)]);

    DeliveredScreenshot marked = ScreenshotEncoder.Encode(png, overlay);
    DeliveredScreenshot plain = ScreenshotEncoder.Encode(png);

    Assert.Equal(plain.Width, marked.Width);
    Assert.NotEqual(plain.Base64, marked.Base64);
    Assert.True(DiffersAt(marked, plain, 100, 100), "marker 1's pixel must be painted");
    Assert.True(DiffersAt(marked, plain, 300, 200), "marker 2's pixel must be painted");
    Assert.False(DiffersAt(marked, plain, 20, 280), "a pixel no marker names must be untouched");
  }

  [Fact]
  public void Encode_WithNoOverlay_DeliversTheSameRasterAsBefore()
  {
    byte[] png = SolidPng(200, 150, Colors.DarkGreen);

    Assert.Equal(ScreenshotEncoder.Encode(png).Base64,
        ScreenshotEncoder.Encode(png, PointerOverlay.None).Base64);
  }

  [Fact]
  public void EncodeRegion_ProjectsAMarkerOntoTheZoomedCrop()
  {
    // The crop is (100,100)-(200,200) of the source, resampled to fill 1280. A marker at
    // source (150,150) is the crop's centre, so it must land near the delivered centre.
    byte[] png = SolidPng(400, 300, Colors.CornflowerBlue);
    PointerOverlay overlay = new([(150, 150, 1)]);

    DeliveredScreenshot marked = ScreenshotEncoder.EncodeRegion(png, new ToolDomain.VisionRect(100, 100, 100, 100), overlay);
    DeliveredScreenshot plain = ScreenshotEncoder.EncodeRegion(png, new ToolDomain.VisionRect(100, 100, 100, 100));

    int centreX = marked.Width / 2;
    int centreY = marked.Height / 2;
    Assert.True(DiffersAt(marked, plain, centreX, centreY), "the crop's centre must carry the marker");
    Assert.False(DiffersAt(marked, plain, 2, 2), "a corner the marker does not name must be untouched");
  }

  [Fact]
  public void Project_DropsAMarkerOutsideTheCrop_RatherThanClampingIt()
  {
    // A clamped marker would name a pixel the event never landed on.
    Assert.Null(PointerOverlay.Project((50, 50, 1), new Int32Rect(100, 100, 100, 100), 100, 100, 1280, 1280));
    Assert.Null(PointerOverlay.Project((250, 150, 1), new Int32Rect(100, 100, 100, 100), 100, 100, 1280, 1280));
    Assert.Equal((0, 0, 1), PointerOverlay.Project((100, 100, 1), new Int32Rect(100, 100, 100, 100), 100, 100, 1280, 1280));
  }

  [Fact]
  public void Project_MapsTheSourcePixelOntoTheDeliveredRaster() =>
    // A 200x100 source delivered at 400x200 doubles, so source (10,20) -> (20,40).
    Assert.Equal((20, 40, 3), PointerOverlay.Project((10, 20, 3), default, 200, 100, 400, 200));

  /// <summary>True when the two deliveries differ at one pixel: the JPEG rasters are
  ///     decoded back to pixels and compared at that point.</summary>
  private static bool DiffersAt(DeliveredScreenshot left, DeliveredScreenshot right, int x, int y)
  {
    byte[] a = Pixels(left);
    byte[] b = Pixels(right);
    int stride = left.Width * 4;
    int at = (y * stride) + (x * 4);
    return a[at] != b[at] || a[at + 1] != b[at + 1] || a[at + 2] != b[at + 2];
  }

  private static byte[] Pixels(DeliveredScreenshot delivered)
  {
    BitmapFrame frame = BitmapFrame.Create(new MemoryStream(delivered.Jpeg),
        BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
    FormatConvertedBitmap converted = new(frame, PixelFormats.Pbgra32, null, 0);
    byte[] pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4];
    converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
    return pixels;
  }

  private static byte[] SolidPng(int width, int height, Color colour)
  {
    int stride = width * 4;
    byte[] pixels = new byte[stride * height];
    for (int i = 0; i < pixels.Length; i += 4)
    {
      pixels[i] = colour.B;
      pixels[i + 1] = colour.G;
      pixels[i + 2] = colour.R;
      pixels[i + 3] = colour.A;
    }

    BitmapSource source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
    PngBitmapEncoder encoder = new();
    encoder.Frames.Add(BitmapFrame.Create(source));
    using MemoryStream ms = new();
    encoder.Save(ms);
    return ms.ToArray();
  }
}
