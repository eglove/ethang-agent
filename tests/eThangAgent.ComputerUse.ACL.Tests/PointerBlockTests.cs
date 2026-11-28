namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>The pointer block: where the cursor is, where clicks and drags landed, and the
///     overlay markers that must name the same pixels. Every expectation is asserted through
///     the pure functions over a literal block - no live desktop, no broker.</summary>
public class PointerBlockTests
{
  private static readonly CaptureAppApp Notepad =
      new(1234, "Notepad", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", "Notepad.exe");

  private static readonly CaptureAppWindow MainWindow =
      new("Untitled - Notepad", 77, [10, 20, 800, 600], "window", "stable");

  private static CaptureAppElement El(int index, string role, string kind, string? title,
      int[] bounds) => new(index, role, kind, title, null, bounds, true, false, [], false, false,
          false, false, null, null, null);

  private static CaptureAppPointerEvent Click(int x, int y, string button = "left") =>
      new("click", x, y, null, null, button, null, "s-1");

  private static CaptureAppPointerEvent Drag(int x, int y, int toX, int toY) =>
      new("drag", x, y, toX, toY, "left", null, "s-1");

  private static CaptureAppPointerEvent Scroll(int x, int y, string direction) =>
      new("scroll", x, y, null, null, null, direction, "s-1");

  private static CaptureAppPointerBlock Block(int? cursorX, int? cursorY,
      params CaptureAppPointerEvent[] events) => new(cursorX, cursorY, events);

  private static string Lines(params string[] lines) => string.Join("\n", lines);

  // ---- the four examples from the brief, asserted verbatim ----

  [Fact]
  public void PointerLines_AClickAtAScreenPoint_NamesTheCursorAndTheNumberedEvent()
  {
    // window [10,20,800,600], no raster: window-relative, so (640,300) -> (630,280).
    BoxSpace boxes = new(10, 20, 800, 600, 0, 0);

    string text = TreeTextRenderer.PointerLines(Block(640, 300, Click(640, 300)), boxes);

    Assert.Equal(Lines(
        "pointer: cursor=(630,280)",
        "at 1: click left (630,280)"), text);
  }

  [Fact]
  public void PointerLines_ADrag_IsOneEventCarryingBothEndpoints()
  {
    BoxSpace boxes = new(0, 0, 800, 600, 0, 0);

    string text = TreeTextRenderer.PointerLines(Block(400, 400, Drag(100, 100, 400, 400)), boxes);

    Assert.Equal(Lines(
        "pointer: cursor=(400,400)",
        "at 1: drag left (100,100) -> (400,400)"), text);
    // One event, not two clicks: exactly one `at` line.
    _ = Assert.Single(text.Split('\n'), line => line.StartsWith("at ", StringComparison.Ordinal));
  }

  [Fact]
  public void PointerLines_WithNoEventsSinceThePreviousObservation_SaysSoInOneLine()
  {
    BoxSpace boxes = new(10, 20, 800, 600, 0, 0);

    string text = TreeTextRenderer.PointerLines(Block(640, 300), boxes);

    Assert.Equal("pointer: cursor=(630,280) - no pointer events since the previous observation.", text);
    Assert.DoesNotContain("at 1", text, StringComparison.Ordinal);
  }

  [Fact]
  public void PointerLines_IsEmpty_WhenTheCaptureCarriedNoPointerBlock() =>
    Assert.Equal(string.Empty, TreeTextRenderer.PointerLines(null, new BoxSpace(0, 0, 800, 600, 0, 0)));

  [Fact]
  public void PointerLines_NumbersEventsFromOne_NewestLast()
  {
    BoxSpace boxes = new(0, 0, 800, 600, 0, 0);

    string text = TreeTextRenderer.PointerLines(
        Block(20, 20, Click(10, 10), Scroll(20, 20, "down"), Click(30, 30, "right")), boxes);

    Assert.Equal(Lines(
        "pointer: cursor=(20,20)",
        "at 1: click left (10,10)",
        "at 2: scroll down (20,20)",
        "at 3: click right (30,30)"), text);
  }

  [Fact]
  public void PointerLines_StatesTheCursorAsUnavailable_WhenItCouldNotBeRead()
  {
    string text = TreeTextRenderer.PointerLines(Block(null, null, Click(10, 10)),
        new BoxSpace(0, 0, 800, 600, 0, 0));

    Assert.StartsWith("pointer: cursor=(unavailable)", text, StringComparison.Ordinal);
  }

  [Fact]
  public void PointerLines_ScalesIntoTheDeliveredRaster_LikeTheRowsBoxes()
  {
    // window [100,50,1280,698], delivered raster 640x349: half. (740,750) -> (320,350).
    BoxSpace boxes = new(100, 50, 1280, 698, 640, 349);

    string text = TreeTextRenderer.PointerLines(Block(740, 750, Click(740, 750)), boxes);

    Assert.Equal(Lines(
        "pointer: cursor=(320,350)",
        "at 1: click left (320,350)"), text);
  }

  // ---- the header carries the block, in every snapshot mode ----

  [Fact]
  public void Render_StatesThePointerBlock_EvenWithNoScreenshot()
  {
    // Behaviour: the pointer block appears whether or not a raster was delivered; only the
    // overlay is absent. The block sits after the boxes sentence.
    CaptureAppResult capture = new("s-1", "full", null, Notepad, MainWindow,
        [El(0, "button", "button", "OK", [15, 30, 60, 24])], null, null)
    { PointerBlock = Block(640, 300, Click(640, 300)) };

    string text = TreeTextRenderer.Render(capture);

    Assert.Contains("\npointer: cursor=(630,280)\nat 1: click left (630,280)\n", text, StringComparison.Ordinal);
  }

  [Fact]
  public void Render_StatesThePointerBlock_OnADeltaAndOnANoChangeAnswer()
  {
    CaptureAppResult delta = new("s-2", "delta", "s-1", Notepad, MainWindow, [], null, null)
    { PointerBlock = Block(640, 300) };
    CaptureAppResult noChange = new("s-3", "no_change", "s-2", Notepad, MainWindow, [], null, null)
    { PointerBlock = Block(640, 300) };

    Assert.Contains("pointer: cursor=(630,280)", TreeTextRenderer.Render(delta), StringComparison.Ordinal);
    Assert.Contains("pointer: cursor=(630,280)", TreeTextRenderer.Render(noChange), StringComparison.Ordinal);
  }

  [Fact]
  public void Render_OmitsThePointerBlock_WhenTheBrokerReportedNone()
  {
    CaptureAppResult capture = new("s-1", "full", null, Notepad, MainWindow, [], null, null);

    Assert.DoesNotContain("pointer:", TreeTextRenderer.Render(capture), StringComparison.Ordinal);
  }

  // ---- the overlay's points: one per point an `at` line names ----

  [Fact]
  public void MarkerPoints_NamesOneMarkerPerPointAnAtLineNames_AndTheCursor()
  {
    // cursor + one click (one point) + one drag (both endpoints) = 4 markers.
    CaptureAppPointerBlock block = Block(20, 20, Click(10, 10), Drag(30, 30, 40, 40));

    IReadOnlyList<(int X, int Y, int Label)> points =
        TreeTextRenderer.MarkerPoints(block, [0, 0, 800, 600], 800, 600);

    Assert.Equal([(20, 20, PointerOverlay.CursorLabel), (10, 10, 1), (30, 30, 2), (40, 40, 2)], points);
  }

  [Fact]
  public void MarkerPoints_DrawsNoOverlay_WhenNoRasterWasDelivered() =>
    Assert.Empty(TreeTextRenderer.MarkerPoints(Block(20, 20, Click(10, 10)), [0, 0, 800, 600], 0, 0));

  [Fact]
  public void MarkerPoints_MapsAScreenPointToTheSameRasterPointBoxTokenWould()
  {
    // The two spaces cannot drift: a marker at screen (740,750) must land on the pixel an
    // element whose origin is (740,750) renders as its box origin.
    int[] window = [100, 50, 1280, 698];
    CaptureAppPointerBlock block = Block(740, 750, Click(740, 750));

    IReadOnlyList<(int X, int Y, int Label)> points =
        TreeTextRenderer.MarkerPoints(block, window, 640, 349);
    BoxSpace boxes = TreeTextRenderer.BoxSpaceFor(window, 640, 349);
    string box = TreeTextRenderer.BoxToken([740, 750, 80, 24], boxes);

    Assert.Equal("box=[320,350,40,12]", box);
    Assert.Equal((320, 350, PointerOverlay.CursorLabel), points[0]);
    Assert.Equal((320, 350, 1), points[1]);
  }

  [Fact]
  public void MarkerPoints_CountMatchesThePointsTheAtLinesName()
  {
    // The overlay and the text are one fact stated twice: every point an `at` line names
    // carries a marker, and the cursor carries one of its own.
    CaptureAppPointerBlock block = Block(20, 20, Click(10, 10), Drag(30, 30, 40, 40), Scroll(50, 50, "down"));
    string text = TreeTextRenderer.PointerLines(block, new BoxSpace(0, 0, 800, 600, 0, 0));

    int namedPoints = text.Split('\n')
        .Where(line => line.StartsWith("at ", StringComparison.Ordinal))
        .Sum(line => line.Split('(').Length - 1);
    IReadOnlyList<(int X, int Y, int Label)> markers =
        TreeTextRenderer.MarkerPoints(block, [0, 0, 800, 600], 800, 600);

    Assert.Equal(4, namedPoints);
    Assert.Equal(namedPoints + 1, markers.Count);
    Assert.Equal(PointerOverlay.CursorLabel, markers[0].Label);
  }

  [Fact]
  public void MarkerPoints_IsEmpty_WhenTheCaptureCarriedNoPointerBlock() =>
    Assert.Empty(TreeTextRenderer.MarkerPoints(null, [0, 0, 800, 600], 800, 600));
}
