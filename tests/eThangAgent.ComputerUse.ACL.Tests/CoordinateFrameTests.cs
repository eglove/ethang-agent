using System.Windows.Media;
using System.Windows.Media.Imaging;
using eThangAgent.ToolDomain;
using eThangAgent.Vision.ACL;

namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>A coordinate target resolves against a delivered frame. The registry keeps sixteen
///     frames, so a coordinate may name the image it was read from rather than the newest one;
///     a pixel outside that image is COORDINATE_OUT_OF_RASTER naming the raster and the zoom
///     region it shows - never STALE_STATE telling the caller to observe again, which is what
///     a coordinate converted into window pixels used to get.</summary>
public class CoordinateFrameTests
{
  private const int Pid = 1234;
  private const int WindowId = 77;
  private static readonly string D = char.ToString((char)34);

  private static string J(string name) => D + name + D;

  private static string CaptureJson(int rasterWidth, int rasterHeight, string stateId = "s-1") =>
      "{" + J("id") + ":1," + J("result") + ":{" + J("state_id") + ":" + J(stateId) + ","
      + J("snapshot_mode") + ":" + J("full") + ","
      + J("app") + ":{" + J("pid") + ":" + Pid + "," + J("name") + ":" + J("app") + "},"
      + J("window") + ":{" + J("title") + ":" + J("w") + "," + J("window_id") + ":" + WindowId + ","
      + J("bounds") + ":[0,0," + rasterWidth + "," + rasterHeight + "],"
      + J("surface_kind") + ":" + J("window") + "," + J("surface_lifecycle") + ":" + J("stable") + "},"
      + J("elements") + ":[]," + J("screenshot") + ":{" + J("data") + ":" + J(SolidPngBase64(rasterWidth, rasterHeight)) + ","
      + J("width") + ":" + rasterWidth + "," + J("height") + ":" + rasterHeight + ","
      + J("blank") + ":false}}}";

  private static string SolidPngBase64(int width, int height)
  {
    int stride = width * 4;
    byte[] pixels = new byte[stride * height];
    for (int i = 0; i < pixels.Length; i += 4)
    {
      pixels[i] = 200;
      pixels[i + 1] = 120;
      pixels[i + 2] = 60;
      pixels[i + 3] = 255;
    }

    BitmapSource source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
    PngBitmapEncoder encoder = new();
    encoder.Frames.Add(BitmapFrame.Create(source));
    using MemoryStream ms = new();
    encoder.Save(ms);
    return Convert.ToBase64String(ms.ToArray());
  }

  private static BrokerComputerAccess NewAccess(out BrokerSupervisor supervisor)
  {
    supervisor = new BrokerSupervisor("C:\\no\\such\\host.exe", "ethang-coordinate-frame-test", "t");
    return new BrokerComputerAccess(supervisor, new VisionAccess());
  }

  private static ComputerOutcome.Observation Observe(BrokerComputerAccess access, string json, VisionRect? region = null)
  {
    BrokerReply reply = BrokerReply.Parse(json) ?? throw new InvalidOperationException("parse failed");
    return Assert.IsType<ComputerOutcome.Observation>(access.CaptureToObservation(reply, region));
  }

  private static ComputerAppRef App => ComputerAppRef.ByPid(Pid, WindowId);

  private static ComputerCommand.Click ClickOn(ComputerTarget target) => new(target, App);

  /// <summary>A coordinate past the delivered raster is refused as COORDINATE_OUT_OF_RASTER,
  ///     naming the raster it was resolved against and the range that image accepts, so the
  ///     caller can see the pixel it passed belongs to a different space.</summary>
  [Fact]
  public async Task Click_BeyondTheDeliveredRaster_IsCoordinateOutOfRaster_NamingTheRasterAndTheRange()
  {
    BrokerComputerAccess access = NewAccess(out BrokerSupervisor supervisor);
    try
    {
      await using (access.ConfigureAwait(true))
      {
        _ = Observe(access, CaptureJson(1280, 698));
        ComputerTarget target = ComputerTarget.Coordinate(154, 963);

        ComputerOutcome.Failure? failure = access.ResolvePrimaryTarget(ClickOn(target), target, out _);

        Assert.NotNull(failure);
        Assert.Equal(ComputerErrorCodes.CoordinateOutOfRaster, failure.Code);
        Assert.Contains("1280x698", failure.Message, StringComparison.Ordinal);
        Assert.Contains("0..1279", failure.Message, StringComparison.Ordinal);
        Assert.Contains("0..697", failure.Message, StringComparison.Ordinal);
        Assert.Contains("(154,963)", failure.Message, StringComparison.Ordinal);
      }
    }
    finally
    {
      await supervisor.DisposeAsync().ConfigureAwait(true);
    }
  }

  /// <summary>The failure names the zoom region the delivered raster shows, and its retry hint
  ///     is 'correct' - the argument needs changing, not the desktop re-observed.</summary>
  [Fact]
  public async Task Click_BeyondAZoomedRaster_NamesTheZoomRegion_AndTheHintIsCorrect()
  {
    BrokerComputerAccess access = NewAccess(out BrokerSupervisor supervisor);
    try
    {
      await using (access.ConfigureAwait(true))
      {
        _ = Observe(access, CaptureJson(974, 1047), new VisionRect(135, 955, 400, 92));
        ComputerTarget target = ComputerTarget.Coordinate(154, 963);

        ComputerOutcome.Failure? failure = access.ResolvePrimaryTarget(ClickOn(target), target, out _);

        Assert.NotNull(failure);
        Assert.Equal(ComputerErrorCodes.CoordinateOutOfRaster, failure.Code);
        Assert.Contains("1280x294", failure.Message, StringComparison.Ordinal);
        Assert.Contains("135,955 400x92", failure.Message, StringComparison.Ordinal);
        Assert.Equal("correct", ComputerErrorCodes.RetryHint(failure.Code));
      }
    }
    finally
    {
      await supervisor.DisposeAsync().ConfigureAwait(true);
    }
  }

  /// <summary>A coordinate naming an earlier frame resolves against THAT frame, so a pixel read
  ///     off a full-window image is still usable after a zoom was delivered.</summary>
  [Fact]
  public async Task Click_NamingAnEarlierFrame_ResolvesAgainstThatFrame_NotTheNewest()
  {
    BrokerComputerAccess access = NewAccess(out BrokerSupervisor supervisor);
    try
    {
      await using (access.ConfigureAwait(true))
      {
        ComputerOutcome.Observation full = Observe(access, CaptureJson(1280, 698));
        _ = Observe(access, CaptureJson(1280, 698, "s-2"), new VisionRect(0, 0, 640, 349));
        string frameId = full.Frame?.FrameId ?? throw new InvalidOperationException("no frame registered");
        ComputerTarget target = ComputerTarget.Coordinate(100, 100, frameId);

        ComputerOutcome.Failure? failure = access.ResolvePrimaryTarget(ClickOn(target), target,
            out BrokerComputerAccess.ResolvedTarget resolved);

        Assert.Null(failure);
        Assert.NotNull(resolved.Hit);
        Assert.Equal(100, resolved.Hit.Resolution.X);
        Assert.Equal(100, resolved.Hit.Resolution.Y);
      }
    }
    finally
    {
      await supervisor.DisposeAsync().ConfigureAwait(true);
    }
  }

  /// <summary>A frame id the registry does not hold is STALE_STATE naming the id, because the
  ///     image it names has expired or been evicted and a fresh observation is the way back.</summary>
  [Fact]
  public async Task Click_WithAnUnknownFrameId_IsStaleStateNamingTheFrame()
  {
    BrokerComputerAccess access = NewAccess(out BrokerSupervisor supervisor);
    try
    {
      await using (access.ConfigureAwait(true))
      {
        _ = Observe(access, CaptureJson(1280, 698));
        ComputerTarget target = ComputerTarget.Coordinate(10, 10, "frame-deadbeef");

        ComputerOutcome.Failure? failure = access.ResolvePrimaryTarget(ClickOn(target), target, out _);

        Assert.NotNull(failure);
        Assert.Equal(ComputerErrorCodes.StaleState, failure.Code);
        Assert.Contains("frame-deadbeef", failure.Message, StringComparison.Ordinal);
      }
    }
    finally
    {
      await supervisor.DisposeAsync().ConfigureAwait(true);
    }
  }

  /// <summary>The observation header names the delivered frame's id and size, so the model can
  ///     pass that id as a coordinate target's frame instead of relying on the newest image.</summary>
  [Fact]
  public void Header_NamesTheDeliveredFramesId_AndTheSizeItAddresses()
  {
    CaptureAppResult capture = new("s-1", "full", null,
        new CaptureAppApp(Pid, "app", "aumid", "app.exe"),
        new CaptureAppWindow("w", WindowId, [0, 0, 1280, 698], "window", "stable"),
        [], new CaptureAppScreenshot(string.Empty, 1280, 698, null, Blank: false), null);

    string text = TreeTextRenderer.Render(capture,
        new Delivery(1280, 698, null, null, null, true, "frame-1a2b3c4d"));

    Assert.Contains(
        "frame: frame-1a2b3c4d 1280x698 - name this id as a coordinate target's frame to address a pixel of THIS image, whatever was delivered after it; omitting frame takes the newest delivered image.",
        text, StringComparison.Ordinal);
  }
}
