using System.Text.Json;

namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>The raster sample on the wire: a capture asked for one carries a coarse grid of
///     the window's colours, and a capture that did not ask carries none.</summary>
public class RasterSampleWireTests
{
  /// <summary>The capture parameters for one app ref, with an extra member appended.
  ///     </summary>
  private static string AppRefWith(string extra) =>
      "{\"app_ref\":{\"pid\":424242}" + extra + "}";

  private static BrokerResponse Capture(string parameters)
  {
    using RasterObserver observer = new();
    PipeServer server = new(new BrokerConfig("ignored-pipe", "t"), observer);
    _ = server.Dispatch(0, "authenticate", JsonElement.Parse("{\"token\":\"t\"}"), connectionId: 1);
    return server.Dispatch(2, "capture_app", JsonElement.Parse(parameters), connectionId: 1);
  }

  [Fact]
  public void CaptureApp_RasterSampleRequested_CarriesTheGrid()
  {
    BrokerResponse reply = Capture(AppRefWith(",\"raster_sample\":true"));
    JsonElement result = reply.Result ?? throw new InvalidOperationException("no result");
    JsonElement sample = result.GetProperty("raster_sample");
    int columns = sample.GetProperty("columns").GetInt32();
    int rows = sample.GetProperty("rows").GetInt32();
    byte[] rgb = Convert.FromBase64String(sample.GetProperty("data").GetString()!);

    Assert.Equal(WindowCapture.SampleColumns, columns);
    Assert.Equal(columns * rows * 3, rgb.Length);
  }

  [Fact]
  public void CaptureApp_NoRasterSampleRequested_CarriesNone()
  {
    BrokerResponse reply = Capture(AppRefWith(""));
    JsonElement result = reply.Result ?? throw new InvalidOperationException("no result");

    Assert.True(result.TryGetProperty("raster_sample", out JsonElement sample));
    Assert.Equal(JsonValueKind.Null, sample.ValueKind);
  }
}

/// <summary>An observer over a synthetic window: the app-ref resolution is pinned and the
///     raster comes from a fixed picture, so the wire the observation builds from a raster
///     is asserted without a live desktop.</summary>
internal sealed class RasterObserver : RealBrokerObserver
{
  internal override bool TryResolveAppRef(int pid, string? name, string? aumid, int? windowId,
      out AppRefResolution resolution, out AppRefResolutionFailure? failure)
  {
    resolution = new AppRefResolution(0x1234, pid);
    failure = null;
    return true;
  }

  internal override UiaWalk? WalkElements(nint window) => new([], []);

  internal override WindowRaster? CaptureWindow(nint window, int width, int height) =>
      new([.. Enumerable.Repeat((byte)90, 64 * 64 * 4)], 64, 64);
}
