using System.Text.Json;
using eThangAgent.ToolDomain;

namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>A display capture is a surface of its own: it parses from the wire, renders a
///     header that names the display and the window holding focus, and is keyed in the ledger
///     apart from every window. None of it needs a broker.</summary>
public class MonitorCaptureTests
{
  private const string Envelope = /*lang=json,strict*/ """
    {"id":9,"result":{"state_id":"s-7","snapshot_mode":"full",
     "monitor":{"index":1,"name":"\\\\.\\DISPLAY2","primary":false,"bounds":[-1920,0,1920,1080],"scale":1.5},
     "focus":{"pid":4172,"title":"Untitled - Notepad","exe":"notepad.exe"},
     "elements":[{"index":0,"role":"Window","kind":"window","title":"Untitled - Notepad",
       "bounds":[-1920,0,800,600],"enabled":true,"editable":false,"actions":[],"focused":true,
       "selected":false,"pressable":false,"has_menu":false}],
     "element_offset":0,"element_total":1,"element_truncated":false}}
    """;

  private static CaptureMonitorResult Capture() =>
    CaptureMonitorResult.From(BrokerReply.Parse(Envelope) ?? throw new InvalidOperationException("parse failed"))
    ?? throw new InvalidOperationException("capture parse failed");

  [Fact]
  public void CaptureMonitorResult_From_RoundTripsTheDisplayTheFocusAndTheTable()
  {
    CaptureMonitorResult capture = Capture();

    Assert.Equal("s-7", capture.StateId);
    Assert.Equal("full", capture.SnapshotMode);
    Assert.Equal(1, capture.Monitor.Index);
    Assert.Equal("\\\\.\\DISPLAY2", capture.Monitor.Name);
    Assert.False(capture.Monitor.Primary);
    Assert.Equal([-1920, 0, 1920, 1080], capture.Monitor.Bounds);
    Assert.Equal(1.5, capture.Monitor.Scale);
    Assert.NotNull(capture.Focus);
    Assert.Equal(4172, capture.Focus.Pid);
    Assert.Equal("Untitled - Notepad", capture.Focus.Title);
    CaptureAppElement element = Assert.Single(capture.Elements);
    Assert.Equal("Window", element.Role);
    Assert.Equal(1, capture.ElementTotal);
  }

  [Fact]
  public void CaptureMonitorResult_WithoutAMonitorObject_FailsClosed()
  {
    BrokerReply reply = BrokerReply.Parse(/*lang=json,strict*/ "{\"id\":1,\"result\":{\"state_id\":\"s-1\",\"snapshot_mode\":\"full\"}}")
      ?? throw new InvalidOperationException("parse failed");

    Assert.Null(CaptureMonitorResult.From(reply));
  }

  [Fact]
  public void ObservedSurface_AMonitorReply_IsTheMonitorCase()
  {
    ObservedSurface surface = ObservedSurface.From(BrokerReply.Parse(Envelope)!)!;

    ObservedSurface.Monitor monitor = Assert.IsType<ObservedSurface.Monitor>(surface);
    Assert.Equal(1, monitor.Capture.Monitor.Index);
  }

  [Fact]
  public void ObservedSurface_AReplyThatIsNeither_FailsClosed()
  {
    BrokerReply reply = BrokerReply.Parse(/*lang=json,strict*/ "{\"id\":1,\"result\":{\"state_id\":\"s-1\"}}")
      ?? throw new InvalidOperationException("parse failed");

    Assert.Null(ObservedSurface.From(reply));
  }

  [Fact]
  public void Render_NamesTheDisplayAndTheFocusedWindow_AndStatesTheCoordinateContract()
  {
    string text = TreeTextRenderer.Render(Capture(), new Delivery(null, null, null, null, null, false));
    string[] lines = text.Split('\n');

    Assert.Equal("state_id s-7", lines[0]);
    Assert.StartsWith("monitor: 1 \"\\\\.\\DISPLAY2\" bounds=[-1920,0,1920,1080] scale=1.5", lines[1], StringComparison.Ordinal);
    Assert.StartsWith("focus: pid=4172 \"notepad.exe\" \"Untitled - Notepad\"", lines[2], StringComparison.Ordinal);
    Assert.Contains("elements (1):", text, StringComparison.Ordinal);
  }

  [Fact]
  public void Render_WithNoFocusedWindow_SaysSoRatherThanOmittingTheLine()
  {
    CaptureMonitorResult capture = Capture() with { Focus = null };

    string text = TreeTextRenderer.Render(capture, new Delivery(null, null, null, null, null, false));

    Assert.Contains("focus: none", text, StringComparison.Ordinal);
  }

  [Fact]
  public void Render_APrimaryDisplay_SaysSo()
  {
    CaptureMonitorResult capture = Capture() with
    {
      Monitor = Capture() is { } c ? c.Monitor with { Primary = true } : throw new InvalidOperationException(),
    };

    string text = TreeTextRenderer.Render(capture, new Delivery(null, null, null, null, null, false));

    Assert.Contains("scale=1.5 primary", text, StringComparison.Ordinal);
  }

  [Fact]
  public void MonitorLines_RendersOneLinePerDisplay()
  {
    string rendered = TreeTextRenderer.MonitorLines(
        "{\"monitors\":["
        + "{\"index\":0,\"name\":\"DISPLAY1\",\"primary\":false,\"bounds\":[1920,0,1920,1080],\"scale\":1},"
        + "{\"index\":1,\"name\":\"DISPLAY3\",\"primary\":true,\"bounds\":[0,0,2560,1440],\"scale\":1.5}]}");

    string[] lines = rendered.Split('\n');
    Assert.Equal(2, lines.Length);
    Assert.Equal("monitor 0 \"DISPLAY1\" 1920x1080 at (1920,0) scale=1", lines[0]);
    Assert.Equal("monitor 1 \"DISPLAY3\" 2560x1440 at (0,0) scale=1.5 primary", lines[1]);
  }

  [Fact]
  public void MonitorLines_WithNoDisplays_SaysSo() =>
    Assert.Equal("no displays: this session reports none.", TreeTextRenderer.MonitorLines(/*lang=json,strict*/ "{\"monitors\":[]}"));

  [Fact]
  public void MonitorLines_AnUnrecognizedAnswer_PassesThroughVerbatim()
  {
    Assert.Equal("not json", TreeTextRenderer.MonitorLines("not json"));
    Assert.Equal(/*lang=json,strict*/ "{\"rows\":[]}", TreeTextRenderer.MonitorLines(/*lang=json,strict*/ "{\"rows\":[]}"));
  }

  [Fact]
  public void LedgerKey_Display_IsKeyedApartFromEveryWindow()
  {
    Assert.Equal(new LedgerKey(0, 2), LedgerKey.Display(2));
    Assert.NotEqual(new LedgerKey(4172, 2), LedgerKey.Display(2));
    Assert.NotEqual(LedgerKey.Display(1), LedgerKey.Display(2));
  }

  [Fact]
  public void ParametersFor_AMonitorRef_CarriesTheDisplayAndAsksForNoForeground()
  {
    ComputerCommand.Click command = new(ComputerTarget.Coordinate(10, 20), ComputerAppRef.ByMonitor(1));

    JsonElement wire = BrokerComputerAccess.ParametersFor(command, default, default);

    JsonElement appRef = wire.GetProperty("app_ref");
    Assert.Equal(1, appRef.GetProperty("monitor").GetInt32());
    Assert.Equal(JsonValueKind.Null, appRef.GetProperty("pid").ValueKind);
    Assert.False(wire.GetProperty("foreground").GetBoolean(), "a display has no window to bring forward");
  }

  [Fact]
  public void ObserveParameters_AnOrdinaryObserve_SendsNoPagingWindow()
  {
    JsonElement wire = BrokerComputerAccess.ObserveParameters(
        new ComputerCommand.Observe(ComputerAppRef.ByMonitor(0), IncludeScreenshot: false, DisableDiffing: false));

    Assert.False(wire.TryGetProperty("offset", out _), "a page of one element would cut every tree to a row");
    Assert.False(wire.TryGetProperty("limit", out _), "the broker's own default page is the one to use");
  }

  [Fact]
  public void ObserveParameters_ANamedPage_SendsBothKeys()
  {
    JsonElement wire = BrokerComputerAccess.ObserveParameters(
        new ComputerCommand.Observe(ComputerAppRef.ByMonitor(0), IncludeScreenshot: false, DisableDiffing: false,
            Offset: 400, Limit: 200));

    Assert.Equal(400, wire.GetProperty("offset").GetInt32());
    Assert.Equal(200, wire.GetProperty("limit").GetInt32());
  }

  [Fact]
  public void ParametersFor_AnAppRef_StillAsksForForeground()
  {
    ComputerCommand.Click command = new(ComputerTarget.Coordinate(10, 20), ComputerAppRef.ByPid(4172));

    JsonElement wire = BrokerComputerAccess.ParametersFor(command, default, default);

    Assert.True(wire.GetProperty("foreground").GetBoolean());
  }
}
