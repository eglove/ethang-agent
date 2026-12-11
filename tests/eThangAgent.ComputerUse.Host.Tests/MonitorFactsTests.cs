using System.Globalization;
using System.Text.Json;

namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>A display is a surface a caller names by index: these pin how an index resolves,
///     what the failure says when it does not, and which windows count as being ON a display.
///     The geometry is pure, so none of it needs a live desktop.</summary>
public class MonitorFactsTests
{
  private static readonly int[] PrimaryBounds = [0, 0, 2560, 1440];
  private static readonly int[] SecondaryBounds = [2560, 0, 1920, 1080];

  private static MonitorRow Row(int index, int[] bounds, bool primary = false) =>
    new(index, "\\\\DISPLAY" + index.ToString(CultureInfo.InvariantCulture), primary, bounds, 1.0);

  /// <summary>A rect written as 'x,y,w,h', so a theory case is two readable strings rather than
  ///     eight positional integers.</summary>
  private static int[] Rect(string spec) =>
    [.. spec.Split(',').Select(part => int.Parse(part, CultureInfo.InvariantCulture))];

  [Fact]
  public void Resolve_NamesTheDisplayTheIndexPointsAt()
  {
    MonitorRow[] monitors = [Row(0, PrimaryBounds, primary: true), Row(1, SecondaryBounds)];

    Assert.True(MonitorFacts.Resolve(monitors, 1, out MonitorRow monitor, out string failure));
    Assert.Equal(1, monitor.Index);
    Assert.Equal(SecondaryBounds, monitor.Bounds);
    Assert.Equal(string.Empty, failure);
  }

  [Fact]
  public void Resolve_AnIndexPastTheEnd_ListsTheDisplaysThatExist()
  {
    MonitorRow[] monitors = [Row(0, PrimaryBounds, primary: true), Row(1, SecondaryBounds)];

    Assert.False(MonitorFacts.Resolve(monitors, 7, out _, out string failure));
    Assert.Contains("monitor 7 does not exist", failure, StringComparison.Ordinal);
    Assert.Contains("monitor 0 (primary) 2560x1440", failure, StringComparison.Ordinal);
    Assert.Contains("monitor 1 1920x1080", failure, StringComparison.Ordinal);
  }

  [Fact]
  public void Resolve_WithNoDisplays_SaysSoRatherThanListingNothing()
  {
    Assert.False(MonitorFacts.Resolve([], 0, out _, out string failure));
    Assert.Contains("no displays", failure, StringComparison.Ordinal);
  }

  [Theory]
  [InlineData("0,0,100,100|50,50,100,100", true)]       // overlapping
  [InlineData("0,0,100,100|0,0,1920,1080", true)]       // the display contains the window
  [InlineData("0,0,100,100|99,99,10,10", true)]         // one shared pixel is shared
  [InlineData("0,0,100,100|100,0,100,100", false)]      // touching edges share no pixel
  [InlineData("0,0,100,100|200,200,50,50", false)]      // disjoint
  [InlineData("0,0,0,100|0,0,100,100", false)]          // a zero-width window is on nothing
  [InlineData("-1920,0,1920,1080|-100,0,50,50", true)]  // a display left of the primary
  public void Intersects_IsPixelTruth(string pair, bool expected)
  {
    ArgumentNullException.ThrowIfNull(pair);
    string[] rects = pair.Split('|');
    Assert.Equal(expected, MonitorFacts.Intersects(Rect(rects[0]), Rect(rects[1])));
    Assert.Equal(expected, MonitorFacts.Intersects(Rect(rects[1]), Rect(rects[0])));
  }

  [Fact]
  public void CaptureMonitor_Envelope_NamesTheDisplayAndTheFocusedWindow_AndNoAppOrWindow()
  {
    using FixedWalkObserver observer = new();
    Assert.True(MonitorFacts.TryResolve(0, out MonitorRow display, out _), "this machine reports at least one display");

    JsonElement? captured = observer.CaptureMonitor(0, includeScreenshot: false, forceFull: true,
        requestedOffset: null, requestedLimit: null);

    _ = Assert.NotNull(captured);
    JsonElement envelope = captured.Value;
    Assert.Equal("full", envelope.GetProperty("snapshot_mode").GetString());
    JsonElement monitor = envelope.GetProperty("monitor");
    Assert.Equal(0, monitor.GetProperty("index").GetInt32());
    Assert.Equal(display.Primary, monitor.GetProperty("primary").GetBoolean());
    int[] bounds = [.. monitor.GetProperty("bounds").EnumerateArray().Select(v => v.GetInt32())];
    Assert.Equal(display.Bounds, bounds);
    Assert.True(envelope.TryGetProperty("focus", out _), "the observation states which window holds focus");
    Assert.True(envelope.GetProperty("elements").GetArrayLength() > 0);
    Assert.False(envelope.TryGetProperty("app", out _), "a display is not an app");
    Assert.False(envelope.TryGetProperty("window", out _), "a display is not a window");
  }

  [Fact]
  public void CaptureMonitor_AnIndexThatDoesNotExist_IsTheTypedAppRefusal()
  {
    using FixedWalkObserver observer = new();

    JsonElement? captured = observer.CaptureMonitor(99, includeScreenshot: false, forceFull: true,
        requestedOffset: null, requestedLimit: null);

    _ = Assert.NotNull(captured);
    JsonElement error = captured.Value.GetProperty("error");
    Assert.Equal("invalid_app", error.GetProperty("code").GetString());
    Assert.Contains("monitor 99 does not exist", error.GetProperty("message").GetString()!, StringComparison.Ordinal);
  }

  [Fact]
  public void CaptureMonitor_ATimedOutWalk_IsTheTypedRetryableTimeout()
  {
    using DeadWalkObserver observer = new();

    JsonElement? captured = observer.CaptureMonitor(0, includeScreenshot: false, forceFull: false,
        requestedOffset: null, requestedLimit: null);

    _ = Assert.NotNull(captured);
    Assert.Equal("timeout", captured.Value.GetProperty("error").GetProperty("code").GetString());
  }

  [Fact]
  public void CaptureMonitor_PagingDisablesDiffing_AndCarriesThePageWindow()
  {
    using FixedWalkObserver observer = new();

    JsonElement first = observer.CaptureMonitor(0, includeScreenshot: false, forceFull: false,
        requestedOffset: 0, requestedLimit: 1)!.Value;
    JsonElement second = observer.CaptureMonitor(0, includeScreenshot: false, forceFull: false,
        requestedOffset: 1, requestedLimit: 1)!.Value;

    Assert.Equal("full", first.GetProperty("snapshot_mode").GetString());
    Assert.Equal("full", second.GetProperty("snapshot_mode").GetString());
    Assert.Equal(1, second.GetProperty("element_offset").GetInt32());
    Assert.Equal(2, second.GetProperty("element_total").GetInt32());
  }
}

/// <summary>An observer whose display walk is a fixed two-row table, so the envelope is
///     asserted without a live desktop.</summary>
internal sealed class FixedWalkObserver : RealBrokerObserver
{
  private static readonly int[] WindowBounds = [0, 0, 800, 600];
  private static readonly int[] ButtonBounds = [10, 10, 40, 20];

  internal override UiaWalk? WalkMonitor(int[] bounds) =>
    new(
        [
          new { index = 0, role = "Window", kind = "window", title = "Notepad", bounds = WindowBounds },
          new { index = 1, role = "Button", kind = "button", title = "Save", bounds = ButtonBounds },
        ],
        [null, null]);
}

/// <summary>An observer whose display walk hits its deadline: nothing is fabricated.</summary>
internal sealed class DeadWalkObserver : RealBrokerObserver
{
  internal override UiaWalk? WalkMonitor(int[] bounds) => null;
}
