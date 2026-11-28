using System.Windows.Media;
using System.Windows.Media.Imaging;
using eThangAgent.ToolDomain;
using eThangAgent.Vision.ACL;

namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>The per-window memory of the last delivered raster size: it is keyed by window, so
///     two windows observed alternately do not report a spurious size change, and it is updated
///     only by a delivery that actually happened, so a withheld screenshot cannot poison the next
///     comparison. Driven through the real capture path over a synthetic raster, so the memory is
///     asserted where the model sees it - in the header.</summary>
public class DeliveredSizeMemoryTests
{
  private static readonly string D = char.ToString((char)34);

  private static string J(string name) => D + name + D;

  private static string CaptureJson(int pid, int windowId, int rasterWidth, int rasterHeight,
      bool blank, string stateId = "s-1") =>
      "{" + J("id") + ":1," + J("result") + ":{" + J("state_id") + ":" + J(stateId) + ","
      + J("snapshot_mode") + ":" + J("full") + ","
      + J("app") + ":{" + J("pid") + ":" + pid + "," + J("name") + ":" + J("app") + "},"
      + J("window") + ":{" + J("title") + ":" + J("w") + "," + J("window_id") + ":" + windowId + ","
      + J("bounds") + ":[0,0," + rasterWidth + "," + rasterHeight + "],"
      + J("surface_kind") + ":" + J("window") + "," + J("surface_lifecycle") + ":" + J("stable") + "},"
      + J("elements") + ":[]," + J("screenshot") + ":{" + J("data") + ":" + J(SolidPngBase64(rasterWidth, rasterHeight)) + ","
      + J("width") + ":" + rasterWidth + "," + J("height") + ":" + rasterHeight + ","
      + J("blank") + ":" + (blank ? "true" : "false") + "}}}";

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

  private static ComputerOutcome.Observation Observe(BrokerComputerAccess access, string json)
  {
    BrokerReply reply = BrokerReply.Parse(json) ?? throw new InvalidOperationException("parse failed");
    return Assert.IsType<ComputerOutcome.Observation>(access.CaptureToObservation(reply));
  }

  private static BrokerComputerAccess NewAccess(out BrokerSupervisor supervisor)
  {
    supervisor = new BrokerSupervisor("C:\\no\\such\\host.exe", "ethang-size-memory-test", "t");
    return new BrokerComputerAccess(supervisor, new VisionAccess());
  }

  /// <summary>Two windows observed alternately: each keeps its own remembered size, so neither
  ///     reports a spurious size change on the second observation.</summary>
  [Fact]
  public async Task RememberedSize_IsPerWindow_TwoWindowsAlternatingReportNoSpuriousChange()
  {
    BrokerComputerAccess access = NewAccess(out BrokerSupervisor supervisor);
    try
    {
      await using (access.ConfigureAwait(true))
      {
        _ = Observe(access, CaptureJson(pid: 1, windowId: 10, rasterWidth: 1280, rasterHeight: 698, blank: false));
        _ = Observe(access, CaptureJson(pid: 2, windowId: 20, rasterWidth: 900, rasterHeight: 500, blank: false));

        ComputerOutcome.Observation first = Observe(access,
            CaptureJson(pid: 1, windowId: 10, rasterWidth: 1280, rasterHeight: 698, blank: false, stateId: "s-2"));
        ComputerOutcome.Observation second = Observe(access,
            CaptureJson(pid: 2, windowId: 20, rasterWidth: 900, rasterHeight: 500, blank: false, stateId: "s-3"));

        Assert.DoesNotContain("size changed:", first.TreeText, StringComparison.Ordinal);
        Assert.DoesNotContain("size changed:", second.TreeText, StringComparison.Ordinal);
      }
    }
    finally
    {
      await supervisor.DisposeAsync().ConfigureAwait(true);
    }
  }

  /// <summary>A withheld screenshot leaves the remembered size exactly as it was: the next
  ///     observation of that window compares against the last raster the model actually saw.</summary>
  [Fact]
  public async Task WithheldScreenshot_LeavesTheRememberedSizeUnchanged()
  {
    BrokerComputerAccess access = NewAccess(out BrokerSupervisor supervisor);
    try
    {
      await using (access.ConfigureAwait(true))
      {
        _ = Observe(access, CaptureJson(pid: 1, windowId: 10, rasterWidth: 1280, rasterHeight: 698, blank: false));

        ComputerOutcome.Observation withheld = Observe(access,
            CaptureJson(pid: 1, windowId: 10, rasterWidth: 400, rasterHeight: 300, blank: true, stateId: "s-2"));
        Assert.NotNull(withheld.WithheldReason);
        Assert.DoesNotContain("size changed:", withheld.TreeText, StringComparison.Ordinal);

        ComputerOutcome.Observation next = Observe(access,
            CaptureJson(pid: 1, windowId: 10, rasterWidth: 1280, rasterHeight: 698, blank: false, stateId: "s-3"));
        Assert.DoesNotContain("size changed:", next.TreeText, StringComparison.Ordinal);
      }
    }
    finally
    {
      await supervisor.DisposeAsync().ConfigureAwait(true);
    }
  }

  /// <summary>The memory does its job across a real size change: the second observation of the
  ///     same window states the size the first one delivered.</summary>
  [Fact]
  public async Task ASizeChange_StatesThePreviousSize()
  {
    BrokerComputerAccess access = NewAccess(out BrokerSupervisor supervisor);
    try
    {
      await using (access.ConfigureAwait(true))
      {
        _ = Observe(access, CaptureJson(pid: 1, windowId: 10, rasterWidth: 1280, rasterHeight: 698, blank: false));

        ComputerOutcome.Observation smaller = Observe(access,
            CaptureJson(pid: 1, windowId: 10, rasterWidth: 640, rasterHeight: 349, blank: false, stateId: "s-2"));

        Assert.Contains(
            "size changed: the previous observation of this window delivered 1280x698 pixels and this one delivered 640x349 - a coordinate read from that earlier image is not valid for this one; read the coordinate off THIS image.",
            smaller.TreeText, StringComparison.Ordinal);
      }
    }
    finally
    {
      await supervisor.DisposeAsync().ConfigureAwait(true);
    }
  }

  /// <summary>The memory's own contract, with no capture: a null delivery records nothing, so a
  ///     withheld raster cannot become the baseline for the next comparison.</summary>
  [Fact]
  public void Record_IgnoresANullDelivery_AndKeepsTheLastDeliveredSize()
  {
    DeliveredSizeMemory memory = new();
    LedgerKey window = new(1, 10);

    Assert.Null(memory.Previous(window));

    memory.Record(window, new DeliveredScreenshot(1280, 698, [], "x", 75));
    Assert.Equal((1280, 698), memory.Previous(window));

    memory.Record(window, null);
    Assert.Equal((1280, 698), memory.Previous(window));

    memory.Record(window, new DeliveredScreenshot(640, 349, [], "x", 75));
    Assert.Equal((640, 349), memory.Previous(window));

    Assert.Null(memory.Previous(new LedgerKey(2, 20)));
  }
}
