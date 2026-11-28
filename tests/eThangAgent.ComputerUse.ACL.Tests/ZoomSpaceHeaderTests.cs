using eThangAgent.ToolDomain;

namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>The header states the coordinate space of a zoomed region, and states when this
///     observation's raster is a different size from the previous one for the same window.
///     The two sentences are pinned verbatim through the pure functions, so the wording is
///     asserted with integers and no capture.</summary>
public class ZoomSpaceHeaderTests
{
  private static readonly CaptureAppApp Notepad =
      new(1234, "Notepad", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", "Notepad.exe");

  private static readonly CaptureAppWindow MainWindow =
      new("Untitled - Notepad", 77, [0, 0, 1280, 698], "window", "stable");

  /// <summary>A capture whose broker raster is the window's own size, so a region is expressed
  ///     in the same pixels the window occupies.</summary>
  private static CaptureAppResult Capture(int rasterWidth = 1280, int rasterHeight = 698) =>
      new("s-1", "full", null, Notepad, MainWindow, [],
          new CaptureAppScreenshot(string.Empty, rasterWidth, rasterHeight, null, Blank: false), null);

  /// <summary>Example 1: a region-zoomed observation delivering 1138x1280 after a previous
  ///     1280x698 for the same window carries both extra sentences, and the size-changed one
  ///     names the previous size.</summary>
  [Fact]
  public void ZoomedObservation_AfterADifferentSize_CarriesBothSentences()
  {
    string text = TreeTextRenderer.Render(Capture(),
        new Delivery(1138, 1280, new VisionRect(100, 100, 400, 300), 1280, 698, true));

    Assert.Contains(
        "zoom: x and y are pixels of THIS zoomed image, which shows region 100,100 400x300 of the window's raster resampled up to 1138x1280 - a coordinate target resolves a pixel from this image against that region, so the pixel you read off this image is used as-is.",
        text, StringComparison.Ordinal);
    Assert.Contains(
        "size changed: the previous observation of this window delivered 1280x698 pixels and this one delivered 1138x1280 - a coordinate read from that earlier image is not valid for this one; read the coordinate off THIS image.",
        text, StringComparison.Ordinal);
  }

  /// <summary>Example 2: an unzoomed observation at the same size twice states neither
  ///     extra sentence.</summary>
  [Fact]
  public void UnzoomedObservation_AtAnUnchangedSize_StatesNeitherSentence()
  {
    string text = TreeTextRenderer.Render(Capture(),
        new Delivery(1280, 698, null, 1280, 698, true));

    Assert.Contains("screenshot: 1280x698 pixels", text, StringComparison.Ordinal);
    Assert.DoesNotContain("zoom:", text, StringComparison.Ordinal);
    Assert.DoesNotContain("size changed:", text, StringComparison.Ordinal);
  }

  /// <summary>Example 3: a region that runs off the raster is reported as the part that was
  ///     actually delivered, not as the rect that was asked for.</summary>
  [Fact]
  public void RegionClampedToTheRaster_IsReportedAsThePartActuallyDelivered()
  {
    string text = TreeTextRenderer.Render(Capture(),
        new Delivery(1280, 640, new VisionRect(1200, 650, 400, 400), null, null, true));

    Assert.Contains("zoomed to region 1200,650 80x48 of the full raster", text, StringComparison.Ordinal);
    Assert.Contains(
        "which shows region 1200,650 80x48 of the window's raster resampled up to 1280x640",
        text, StringComparison.Ordinal);
    Assert.DoesNotContain("400x400", text, StringComparison.Ordinal);
  }

  /// <summary>The zoom sentence names the space and the region, and never claims the numbers
  ///     are window-absolute or screen coordinates - that claim is the defect being fixed.</summary>
  [Fact]
  public void ZoomSentence_NeverClaimsWindowAbsoluteOrScreenCoordinates()
  {
    string sentence = TreeTextRenderer.ZoomSpaceSentence(new VisionRect(100, 100, 400, 300), 1138, 1280);

    Assert.DoesNotContain("window-absolute", sentence, StringComparison.OrdinalIgnoreCase);
    Assert.DoesNotContain("screen", sentence, StringComparison.OrdinalIgnoreCase);
    Assert.Contains("THIS zoomed image", sentence, StringComparison.Ordinal);
    Assert.Contains("used as-is", sentence, StringComparison.Ordinal);
  }

  /// <summary>An uncropped observation has one space, so the zoom sentence is empty rather
  ///     than naming a region that was never cropped.</summary>
  [Fact]
  public void ZoomSentence_IsEmpty_WhenTheRasterWasNotCropped()
  {
    Assert.Equal(string.Empty, TreeTextRenderer.ZoomSpaceSentence(null, 1280, 698));
    Assert.Equal(string.Empty, TreeTextRenderer.ZoomSpaceSentence(new VisionRect(0, 0, 10, 10), 0, 698));
  }

  /// <summary>A first observation of a window has no previous size to compare against, so the
  ///     size-changed sentence is absent rather than naming a size that never existed.</summary>
  [Fact]
  public void SizeChangedSentence_IsAbsent_WhenNoPreviousSizeIsKnown()
  {
    Assert.Null(TreeTextRenderer.SizeChangedSentence(0, 0, 1280, 698));
    Assert.Null(TreeTextRenderer.SizeChangedSentence(1280, 0, 1280, 698));
    Assert.Null(TreeTextRenderer.SizeChangedSentence(1280, 698, 1280, 698));
  }

  /// <summary>A size change is stated with both sizes, so the model can tell which image the
  ///     stale coordinate came from.</summary>
  [Fact]
  public void SizeChangedSentence_NamesBothSizes()
  {
    string? sentence = TreeTextRenderer.SizeChangedSentence(1280, 698, 1138, 1280);

    Assert.NotNull(sentence);
    Assert.Contains("1280x698", sentence, StringComparison.Ordinal);
    Assert.Contains("1138x1280", sentence, StringComparison.Ordinal);
    Assert.Contains("not valid", sentence, StringComparison.Ordinal);
  }

  /// <summary>Behaviour 3: the scale sentence keeps naming the factor for orientation only and
  ///     keeps saying the factor is not applied to a coordinate target.</summary>
  [Fact]
  public void ScaleSentence_KeepsTheFactorForOrientationOnly()
  {
    string text = TreeTextRenderer.Render(Capture(),
        new Delivery(640, 349, new VisionRect(0, 0, 400, 300), null, null, true));

    Assert.Contains("(the window is 2x this raster)", text, StringComparison.Ordinal);
    Assert.Contains("Do NOT multiply by 2", text, StringComparison.Ordinal);
  }

  /// <summary>Behaviour 4 of the disclosure: a delta and a no_change observation state the
  ///     sentences too, so a stale coordinate is disclosed on every result shape rather than
  ///     only on a full tree.</summary>
  [Theory]
  [InlineData("delta")]
  [InlineData("no_change")]
  public void EverySnapshotMode_StatesTheZoomSentence(string mode)
  {
    CaptureAppResult capture = new("s-2", mode, "s-1", Notepad, MainWindow, [],
        new CaptureAppScreenshot(string.Empty, 1280, 698, null, Blank: false), null);

    string text = TreeTextRenderer.Render(capture,
        new Delivery(1138, 1280, new VisionRect(100, 100, 400, 300), 1280, 698, true));

    Assert.Contains("zoom: x and y are pixels of THIS zoomed image", text, StringComparison.Ordinal);
    Assert.Contains("size changed:", text, StringComparison.Ordinal);
  }

  /// <summary>A withheld raster is an image the model never received, so no size comparison is
  ///     stated against it even when the header names a size.</summary>
  [Fact]
  public void WithheldRaster_StatesNoSizeChange()
  {
    string text = TreeTextRenderer.Render(Capture(),
        new Delivery(null, null, null, 1280, 698, ScreenshotDelivered: false));

    Assert.DoesNotContain("size changed:", text, StringComparison.Ordinal);
  }
}
