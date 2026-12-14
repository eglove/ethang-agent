using eThangAgent.ToolDomain;

namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>Golden renderer contract (the batch brief, task 14): full pages, delta
///     summaries, the no_change sentence, priority trimming with sparse indices and
///     re-added ancestors, the surface line, value truncation, newline flattening,
///     and the flag order. Every expected string is pinned verbatim.</summary>
public class TreeTextRendererTests
{
  private static readonly CaptureAppApp Notepad =
      new(1234, "Notepad", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", "Notepad.exe");

  private static readonly CaptureAppWindow MainWindow =
      new("Untitled - Notepad", 77, [10, 20, 800, 600], "window", "stable");

  private static CaptureAppElement El(int index, string role, string kind, string? title = null,
      string? value = null, int[]? bounds = null, bool enabled = true, bool editable = false,
      string[]? actions = null, bool focused = false, bool selected = false, bool pressable = false,
      bool hasMenu = false, CaptureAppScroll? scroll = null, string? handle = null)
  {
    return new(index, role, kind, title, value, bounds ?? [0, 0, 10, 10], enabled, editable,
        actions ?? [], focused, selected, pressable, hasMenu, null, null, null)
    {
      Scroll = scroll,
      Handle = handle,
    };
  }

  private static CaptureAppResult Capture(string stateId, string mode, string? baseStateId,
      CaptureAppWindow window, params CaptureAppElement[] elements) =>
      new(stateId, mode, baseStateId, Notepad, window, elements, null, null);

  private static string Lines(params string[] lines) => string.Join("\n", lines);

  /// <summary>The header sentence an observation with no screenshot carries: its boxes are
  ///     window-relative, and the header says so.</summary>
  private const string WindowRelativeBoxes =
      "boxes: every row ends with box=[x,y,w,h] in WINDOW-RELATIVE pixels - the window's own top-left corner is 0,0, and no screenshot accompanied this observation.";

  /// <summary>The header sentence an observation that delivered a raster carries: its boxes are
  ///     delivered-raster pixels, the space a coordinate target accepts.</summary>
  private const string RasterBoxes =
      "boxes: every row ends with box=[x,y,w,h] in DELIVERED-RASTER pixels - the same space a coordinate target accepts, so an element's box is usable as-is.";

  /// <summary>Every row that carries a handle renders it as #&lt;handle&gt; immediately before
  ///     the role, so the token a handle target takes is readable straight off the row. A row
  ///     whose runtime id could not be read renders no token at all rather than a placeholder
  ///     that would look addressable and never resolve.</summary>
  [Fact]
  public void Full_RendersTheHandleImmediatelyBeforeTheRole_AndNothingWhenThereIsNone()
  {
    CaptureAppResult capture = Capture("s-1", "full", null, MainWindow,
        El(71, "button", "button", "Open", bounds: [15, 30, 60, 24], actions: ["press"],
            pressable: true, handle: "1a2b"),
        El(72, "edit", "edit", "Name", bounds: [15, 60, 120, 24], editable: true));

    string text = TreeTextRenderer.Render(capture);

    string expected = Lines(
        "state_id s-1",
        "app: Microsoft.WindowsNotepad_8wekyb3d8bbwe!App pid=1234 \"Notepad\"",
        "window: \"Untitled - Notepad\" id=77 bounds=[10,20,800,600]",
        WindowRelativeBoxes,
        "elements (2):",
        " [71] #1a2b button \"Open\" (pressable default_action) box=[5,10,60,24]",
        " [72] edit \"Name\" (editable) box=[5,40,120,24]");
    Assert.Equal(expected, text);
  }

  /// <summary>The handle token is the row's own, not a re-derivation: a delta row carries the
  ///     handle of the element it names, so a changed row is still addressable by handle.
  ///     </summary>
  [Fact]
  public void Delta_RendersTheHandleOnEveryChangedRow()
  {
    CaptureAppResult capture = Capture("s-2", "delta", "s-1", MainWindow,
        El(115, "button", "button", "Open", bounds: [15, 30, 60, 24], actions: ["press"],
            pressable: true, handle: "1a2b"));

    string text = TreeTextRenderer.Render(capture);

    Assert.Contains("~ [115] #1a2b button \"Open\" (pressable default_action) box=[5,10,60,24]",
        text, StringComparison.Ordinal);
  }

  [Fact]
  public void Full_RendersHeaderRowsFlagsAndActions_InCanonicalShape()
  {
    CaptureAppResult capture = Capture("s-1", "full", null, MainWindow,
        El(0, "window", "window", "Untitled - Notepad", bounds: [10, 20, 800, 600], hasMenu: true),
        El(1, "pane", "pane", "", bounds: [12, 22, 796, 560]),
        El(2, "button", "button", "OK", bounds: [15, 30, 60, 24], actions: ["press"], pressable: true),
        El(3, "edit", "edit", "Name", "Ada", [15, 60, 120, 24], editable: true, focused: true),
        El(4, "edit", "edit", "Log", "0123456789012345678901234567890123456789012345678901234567890123456789",
            [15, 90, 120, 24], editable: true),
        El(5, "button", "button", "Multi\nline", bounds: [15, 120, 60, 24],
            actions: ["press", "custom"], pressable: true),
        El(6, "listitem", "item", "Leaf", bounds: [16, 150, 80, 24],
            actions: ["expand", "collapse"], selected: true));

    string text = TreeTextRenderer.Render(capture);

    string expected = Lines(
        "state_id s-1",
        "app: Microsoft.WindowsNotepad_8wekyb3d8bbwe!App pid=1234 \"Notepad\"",
        "window: \"Untitled - Notepad\" id=77 bounds=[10,20,800,600]",
        WindowRelativeBoxes,
        "elements (7):",
        " [0] window \"Untitled - Notepad\" (has_menu) box=[0,0,800,600]",
        "  [1] pane box=[2,2,796,560]",
        "   [2] button \"OK\" (pressable default_action) box=[5,10,60,24]",
        "   [3] edit \"Name\" = \"Ada\" (editable focused) box=[5,40,120,24]",
        "   [4] edit \"Log\" = \"012345678901234567890123456789012345678901234567890123456789…\" (editable) box=[5,70,120,24]",
        "   [5] button \"Multi line\" (pressable default_action) actions=[custom] box=[5,100,60,24]",
        "   [6] listitem \"Leaf\" (selected) actions=[expand,collapse] box=[6,130,80,24]");
    Assert.Equal(expected, text);
  }

  /// <summary>An observation of a window that is not the one holding the foreground says so and
  ///     names the window that is: input aimed at a background window is refused, so the caller
  ///     learns which window it is competing with before it acts.</summary>
  [Fact]
  public void Full_StatesWhenTheObservedWindowIsNotTheForeground_AndNamesTheWindowThatIs()
  {
    CaptureAppResult capture = Capture("s-1", "full", null, MainWindow,
        El(0, "window", "window", "Untitled - Notepad", bounds: [10, 20, 800, 600])) with
    {
      Foreground = new CaptureAppFocus(4321, "Guide - Google Chrome", "chrome.exe") { WindowId = 999 },
    };

    string text = TreeTextRenderer.Render(capture);

    Assert.Contains(
        "foreground: NOT the foreground window - pid 4321 id 999 \"chrome.exe\" \"Guide - Google Chrome\" holds it; input aimed at this window is refused unless it can be brought forward",
        text, StringComparison.Ordinal);
  }

  /// <summary>The window that holds the foreground says so in one sentence, so the observation
  ///     states the fact rather than leaving it to be inferred from the absence of a warning.
  ///     </summary>
  [Fact]
  public void Full_StatesWhenTheObservedWindowHoldsTheForeground()
  {
    CaptureAppResult capture = Capture("s-1", "full", null, MainWindow,
        El(0, "window", "window", "Untitled - Notepad", bounds: [10, 20, 800, 600])) with
    {
      Foreground = new CaptureAppFocus(1234, "Untitled - Notepad", "Notepad.exe") { WindowId = 77 },
    };

    string text = TreeTextRenderer.Render(capture);

    Assert.Contains("foreground: this window holds the foreground", text, StringComparison.Ordinal);
  }
  /// <summary>A control's accessible name can be the whole document: a checkbox on a web page
  ///     carries the page text as its name. A name longer than the cap renders its first 200
  ///     characters followed by an ellipsis and a name_len token carrying the full length, so
  ///     one row cannot cost thousands of characters and the caller can see it was cut.
  ///     </summary>
  [Fact]
  public void Full_TruncatesALongName_AndStatesItsFullLength()
  {
    CaptureAppResult capture = Capture("s-1", "full", null, MainWindow,
        El(88, "checkbox", "checkbox", new string('x', 7134), bounds: [15, 30, 60, 24]));

    string text = TreeTextRenderer.Render(capture);

    string shown = new('x', 200);
    Assert.Contains(
        " [88] checkbox \"" + shown + "\u2026\" name_len=7134 box=[5,10,60,24]", text, StringComparison.Ordinal);
  }

  /// <summary>A name at the cap renders whole and carries no name_len token: the token means
  ///     the name was cut, so it never appears on a name that was not.
  ///     </summary>
  [Fact]
  public void Full_RendersANameAtTheCap_WholeAndWithNoLengthToken()
  {
    string atCap = new('y', 200);
    CaptureAppResult capture = Capture("s-1", "full", null, MainWindow,
        El(88, "checkbox", "checkbox", atCap, bounds: [15, 30, 60, 24]));

    string text = TreeTextRenderer.Render(capture);

    Assert.Contains(" [88] checkbox \"" + atCap + "\" box=[5,10,60,24]", text, StringComparison.Ordinal);
    Assert.DoesNotContain("name_len", text, StringComparison.Ordinal);
  }

  [Fact]
  public void Delta_RendersChangedRowsOnly_WithSnapshotHeaderAndClosingSentence()
  {
    CaptureAppResult capture = Capture("s-2", "delta", "s-1", MainWindow,
        El(3, "edit", "edit", "Name", "Ada Lovelace", [15, 60, 120, 24], editable: true, focused: true),
        El(6, "listitem", "item", "Leaf", bounds: [16, 150, 80, 24],
            actions: ["expand", "collapse"], selected: true));

    string text = TreeTextRenderer.Render(capture);

    string expected = Lines(
        "state_id s-2",
        "app: Microsoft.WindowsNotepad_8wekyb3d8bbwe!App pid=1234 \"Notepad\"",
        "window: \"Untitled - Notepad\" id=77 bounds=[10,20,800,600]",
        WindowRelativeBoxes,
        "ax_snapshot: mode=delta base_state_id=s-1 elements=2",
        "elements (2):",
        "~ [3] edit \"Name\" = \"Ada Lovelace\" (editable focused) box=[5,40,120,24]",
        "~ [6] listitem \"Leaf\" (selected) actions=[expand,collapse] box=[6,130,80,24]",
        "Unchanged rows are omitted: no element was added or removed, so element order and every index are identical to s-1 and remain valid under state_id s-2.");
    Assert.Equal(expected, text);
  }

  [Fact]
  public void NoChange_RendersHeaderAndTheSingleSentence()
  {
    CaptureAppResult capture = Capture("s-4", "no_change", "s-3", MainWindow);

    string text = TreeTextRenderer.Render(capture);

    string expected = Lines(
        "state_id s-4",
        "app: Microsoft.WindowsNotepad_8wekyb3d8bbwe!App pid=1234 \"Notepad\"",
        "window: \"Untitled - Notepad\" id=77 bounds=[10,20,800,600]",
        WindowRelativeBoxes,
        "No material accessibility change since s-3: the accessibility element list, its order, and every index are identical. " +
        "A page that visibly changed while its accessibility tree did not (a canvas, a cross-origin frame, a dialog that closed without a tree event) looks exactly like this - " +
        "re-observe with force=true to re-scan and get the full tree, or take the next action if the tree is what you needed.");
    Assert.Equal(expected, text);
  }

  [Fact]
  public void ScreenshotScale_StatesTheRasterPixelContract_NotAScreenMultiplier()
  {
    // A coordinate target takes DELIVERED-RASTER pixels. The header used to hand out a
    // screen-space multiplier the target does not accept, so a model that followed it
    // clicked away from where it meant. The header now states the space it takes.
    CaptureAppResult capture = new("s-1", "full", null, Notepad, MainWindow, [],
        new CaptureAppScreenshot(string.Empty, 1280, 704, null, Blank: false), null);

    string text = TreeTextRenderer.Render(capture);

    Assert.Contains(
        "screenshot: 1280x704 pixels for a 800x600 window (the window is 0.625x this raster).",
        text, StringComparison.Ordinal);
    Assert.Contains(
        "coordinates: x and y are DELIVERED-RASTER pixels, 0..1279 across and 0..703 down",
        text, StringComparison.Ordinal);
    Assert.Contains("Do NOT multiply by 0.625", text, StringComparison.Ordinal);
  }

  [Fact]
  public void ScreenshotScale_ReportsTheDeliveredRaster_NotTheBrokerRaster()
  {
    // The broker's PNG is 1936 wide but the model receives a 1280-wide re-encode.
    // Stating the broker's dimensions would name bounds the model cannot address.
    CaptureAppResult capture = new("s-1", "full", null, Notepad, MainWindow, [],
        new CaptureAppScreenshot(string.Empty, 1936, 1056, null, Blank: false), null);

    string text = TreeTextRenderer.Render(capture, deliveredWidth: 1280, deliveredHeight: 698);

    Assert.Contains("screenshot: 1280x698 pixels", text, StringComparison.Ordinal);
    Assert.Contains("0..1279 across and 0..697 down", text, StringComparison.Ordinal);
  }

  [Fact]
  public void ScreenshotScale_NamesTheZoomedRegion_WhenTheObservationIsACrop()
  {
    CaptureAppResult capture = new("s-1", "full", null, Notepad, MainWindow, [],
        new CaptureAppScreenshot(string.Empty, 1936, 1056, null, Blank: false), null);

    string text = TreeTextRenderer.Render(capture, deliveredWidth: 1280, deliveredHeight: 698,
        region: new VisionRect(200, 300, 400, 200));

    Assert.Contains("zoomed to region 200,300 400x200", text, StringComparison.Ordinal);
  }

  [Fact]
  public void ScreenshotScale_IsAbsentWhenNoScreenshotAccompaniesTheObservation()
  {
    string text = TreeTextRenderer.Render(Capture("s-1", "full", null, MainWindow));

    Assert.DoesNotContain("screenshot:", text, StringComparison.Ordinal);
  }

  [Fact]
  public void SurfaceLine_RendersForModalKinds_AndForNonStableWindows_HidesForPlainWindows()
  {
    CaptureAppResult savePanel = Capture("s-1", "full", null,
        new CaptureAppWindow("Save As", 77, [10, 20, 800, 600], "save_panel", "stable"),
        El(0, "pane", "pane", "Save As", bounds: [10, 20, 800, 600]));
    Assert.Contains("\nsurface: kind=save_panel lifecycle=stable", TreeTextRenderer.Render(savePanel), StringComparison.Ordinal);

    CaptureAppResult replaced = Capture("s-1", "full", null,
        new CaptureAppWindow("Untitled - Notepad", 77, [10, 20, 800, 600], "window", "replaced"),
        El(0, "pane", "pane", bounds: [10, 20, 800, 600]));
    Assert.Contains("\nsurface: kind=window lifecycle=replaced", TreeTextRenderer.Render(replaced), StringComparison.Ordinal);

    CaptureAppResult plain = Capture("s-1", "full", null, MainWindow,
        El(0, "pane", "pane", bounds: [10, 20, 800, 600]));
    Assert.DoesNotContain("surface:", TreeTextRenderer.Render(plain), StringComparison.Ordinal);
  }

  [Fact]
  public void Trimming_KeepsTopPriorityElements_ReaddsAncestors_RestoresIndexOrder_AndNotesSparseness()
  {
    List<CaptureAppElement> elements = [El(0, "pane", "pane", "Root", bounds: [0, 0, 2000, 4000])];
    for (int i = 1; i <= 1599; i++)
    {
      elements.Add(El(i, "button", "button", "Button " + i,
          bounds: [i % 50 * 30, i / 50 * 30, 28, 28], actions: ["press"], pressable: true));
    }

    elements.Add(El(1600, "edit", "edit", "Search", "q", [0, 990, 200, 24],
        editable: true, focused: true));
    CaptureAppResult capture = Capture("s-1", "full", null, MainWindow, [.. elements]);

    string text = TreeTextRenderer.Render(capture);

    // Buttons carrying the ubiquitous press rank 600 (pressable 200 + default_action
    // 240 + leaf 100 + title 60); the focused edit ranks 520. Top-1500 = buttons
    // 1..1500 (index ASC breaks score ties); the root pane is re-added as an
    // ancestor -> 1501 shown; hidden = buttons 1501..1599 + the edit = 100.
    Assert.StartsWith("state_id s-1", text, StringComparison.Ordinal);
    Assert.Contains("note: 1501 of 1601 elements shown (selected by priority, ancestors kept) - indices are sparse; 100 hidden.", text, StringComparison.Ordinal);
    Assert.Contains("elements (1501):", text, StringComparison.Ordinal);
    Assert.Contains(" [0] pane \"Root\"", text, StringComparison.Ordinal);
    Assert.Contains("  [1] button \"Button 1\"", text, StringComparison.Ordinal);
    Assert.Contains("  [1500] button \"Button 1500\" (pressable default_action)", text, StringComparison.Ordinal);
    Assert.DoesNotContain("[1501]", text, StringComparison.Ordinal);
    Assert.DoesNotContain("[1599]", text, StringComparison.Ordinal);
    Assert.DoesNotContain("[1600]", text, StringComparison.Ordinal);
    int button1500Pos = text.IndexOf("[1500]", StringComparison.Ordinal);
    int button1499Pos = text.IndexOf("[1499]", StringComparison.Ordinal);
    Assert.True(button1500Pos > button1499Pos, "rows must be re-sorted by index");
  }

  [Fact]
  public void Trimming_ZeroAreaElementsLose_WeightedScoringDecidesTheCut()
  {
    List<CaptureAppElement> elements =
    [
      El(0, "button", "button", "A", bounds: [0, 0, 10, 10], actions: ["press"], pressable: true),
      El(1, "button", "button", "B", bounds: [20, 0, 10, 10], actions: ["press"], pressable: true),
      El(2, "pane", "pane", "Zero", bounds: [0, 0, 0, 0]),
    ];
    CaptureAppResult capture = Capture("s-1", "full", null, MainWindow, [.. elements]);

    string text = TreeTextRenderer.Render(capture, maxElements: 2);

    Assert.Contains("note: 2 of 3 elements shown (selected by priority, ancestors kept) - indices are sparse; 1 hidden.", text, StringComparison.Ordinal);
    Assert.Contains("[0] button \"A\"", text, StringComparison.Ordinal);
    Assert.Contains("[1] button \"B\"", text, StringComparison.Ordinal);
    Assert.DoesNotContain("[2]", text, StringComparison.Ordinal);
  }


  [Fact]
  public void BoxToken_IsTheElementScreenBoundsMinusTheWindowOrigin_WhenNoScreenshotWasDelivered()
  {
    // window bounds [100,50,1280,698], no screenshot, element screen bounds [200,150,80,24]
    BoxSpace boxes = TreeTextRenderer.BoxSpaceFor(
        Capture("s-1", "full", null, new CaptureAppWindow("W", 9, [100, 50, 1280, 698], "window", "stable")),
        deliveredWidth: null, deliveredHeight: null);

    Assert.Equal("box=[100,100,80,24]", TreeTextRenderer.BoxToken([200, 150, 80, 24], boxes));
  }

  [Fact]
  public void BoxToken_IsDeliveredRasterPixels_WhenTheRasterMatchesTheWindow()
  {
    // window bounds [100,50,1280,698], delivered raster 1280x698, element [200,150,80,24]
    CaptureAppResult capture = new("s-1", "full", null, Notepad,
        new CaptureAppWindow("W", 9, [100, 50, 1280, 698], "window", "stable"), [],
        new CaptureAppScreenshot(string.Empty, 1280, 698, null, Blank: false), null);
    BoxSpace boxes = TreeTextRenderer.BoxSpaceFor(capture, 1280, 698);

    Assert.Equal("box=[100,100,80,24]", TreeTextRenderer.BoxToken([200, 150, 80, 24], boxes));
  }

  [Fact]
  public void BoxToken_ScalesIntoTheDeliveredRaster_WhenTheRasterIsDownscaled()
  {
    // same window, delivered raster 640x349, same element -> half the raster, so half the box
    CaptureAppResult capture = new("s-1", "full", null, Notepad,
        new CaptureAppWindow("W", 9, [100, 50, 1280, 698], "window", "stable"), [],
        new CaptureAppScreenshot(string.Empty, 1280, 698, null, Blank: false), null);
    BoxSpace boxes = TreeTextRenderer.BoxSpaceFor(capture, 640, 349);

    Assert.Equal("box=[50,50,40,12]", TreeTextRenderer.BoxToken([200, 150, 80, 24], boxes));
  }

  [Fact]
  public void BoxToken_ScalesTheAxesIndependently_BecauseADownscaleNeedNotBeUniform()
  {
    CaptureAppResult capture = new("s-1", "full", null, Notepad,
        new CaptureAppWindow("W", 9, [100, 50, 1280, 698], "window", "stable"), [],
        new CaptureAppScreenshot(string.Empty, 1280, 698, null, Blank: false), null);
    BoxSpace boxes = TreeTextRenderer.BoxSpaceFor(capture, 640, 698);

    // x and w halve; y and h do not.
    Assert.Equal("box=[50,100,40,24]", TreeTextRenderer.BoxToken([200, 150, 80, 24], boxes));
  }

  [Fact]
  public void BoxToken_RendersAZeroAreaElementAsAllZeroes()
  {
    BoxSpace boxes = new(100, 50, 1280, 698, 0, 0);

    Assert.Equal("box=[0,0,0,0]", TreeTextRenderer.BoxToken([0, 0, 0, 0], boxes));
  }

  [Fact]
  public void BoxToken_NeverRendersAZeroSize_ForAThinElement()
  {
    // A 1-pixel element in a 4x downscale floors to 0 and is lifted to 1.
    BoxSpace boxes = new(0, 0, 1280, 698, 320, 174);

    Assert.Equal("box=[0,0,1,1]", TreeTextRenderer.BoxToken([1, 1, 1, 1], boxes));
  }

  [Fact]
  public void BoxToken_FloorsTheOrigin_RatherThanRounding()
  {
    // 3/4 of 3 is 2.25, which floors to 2.
    BoxSpace boxes = new(0, 0, 4, 4, 3, 3);

    Assert.Equal("box=[2,2,1,1]", TreeTextRenderer.BoxToken([3, 3, 1, 1], boxes));
  }

  [Fact]
  public void BoxToken_KeepsAnElementThatHangsOffTheWindow_InsteadOfClampingIt()
  {
    BoxSpace boxes = new(100, 50, 1280, 698, 0, 0);

    Assert.Equal("box=[-20,-10,40,20]", TreeTextRenderer.BoxToken([80, 40, 40, 20], boxes));
  }

  [Fact]
  public void BoxSpaceFor_FallsBackToTheBrokersRaster_WhenNoDeliveredSizeIsGiven()
  {
    CaptureAppResult capture = new("s-1", "full", null, Notepad,
        new CaptureAppWindow("W", 9, [100, 50, 1280, 698], "window", "stable"), [],
        new CaptureAppScreenshot(string.Empty, 640, 349, null, Blank: false), null);

    BoxSpace boxes = TreeTextRenderer.BoxSpaceFor(capture, null, null);

    Assert.Equal(640, boxes.RasterWidth);
    Assert.Equal(349, boxes.RasterHeight);
  }

  [Fact]
  public void BoxSpaceFor_IsWindowRelative_WhenTheCaptureCarriesNoScreenshot()
  {
    BoxSpace boxes = TreeTextRenderer.BoxSpaceFor(
        Capture("s-1", "full", null, new CaptureAppWindow("W", 9, [100, 50, 1280, 698], "window", "stable")),
        deliveredWidth: 640, deliveredHeight: 349);

    Assert.Equal(0, boxes.RasterWidth);
    Assert.Equal(0, boxes.RasterHeight);
    Assert.Equal(100, boxes.WindowX);
  }

  [Fact]
  public void BoxSpaceSentence_NamesTheSpace_AndDiffersBetweenTheTwoCases()
  {
    string raster = TreeTextRenderer.BoxSpaceSentence(new BoxSpace(100, 50, 1280, 698, 640, 349));
    string window = TreeTextRenderer.BoxSpaceSentence(new BoxSpace(100, 50, 1280, 698, 0, 0));

    Assert.Equal(RasterBoxes, raster);
    Assert.Equal(WindowRelativeBoxes, window);
    Assert.NotEqual(raster, window);
  }

  [Fact]
  public void Full_StatesTheRasterSpaceAndRendersBoxesInIt_WhenAScreenshotWasDelivered()
  {
    CaptureAppResult capture = new("s-1", "full", null, Notepad,
        new CaptureAppWindow("W", 9, [100, 50, 1280, 698], "window", "stable"),
        [El(0, "button", "button", "OK", bounds: [200, 150, 80, 24], actions: ["press"], pressable: true)],
        new CaptureAppScreenshot(string.Empty, 1280, 698, null, Blank: false), null);

    string text = TreeTextRenderer.Render(capture, deliveredWidth: 640, deliveredHeight: 349);

    Assert.Contains(RasterBoxes, text, StringComparison.Ordinal);
    Assert.Contains(" [0] button \"OK\" (pressable default_action) box=[50,50,40,12]", text,
        StringComparison.Ordinal);
  }

  [Fact]
  public void Full_RendersTheBoxAfterTheActionsList_AndBeforeTheLineBreak()
  {
    CaptureAppResult capture = Capture("s-1", "full", null, MainWindow,
        El(0, "listitem", "item", "Leaf", bounds: [16, 150, 80, 24],
            actions: ["expand", "collapse"], selected: true));

    string text = TreeTextRenderer.Render(capture);

    Assert.EndsWith(" [0] listitem \"Leaf\" (selected) actions=[expand,collapse] box=[6,130,80,24]",
        text, StringComparison.Ordinal);
  }

  [Fact]
  public void Full_ListsAZeroAreaElement_WithAnAllZeroBox()
  {
    CaptureAppResult capture = Capture("s-1", "full", null, MainWindow,
        El(0, "pane", "pane", "Zero", bounds: [0, 0, 0, 0]));

    string text = TreeTextRenderer.Render(capture);

    Assert.Contains(" [0] pane \"Zero\" box=[0,0,0,0]", text, StringComparison.Ordinal);
  }

  [Fact]
  public void Delta_StatesTheBoxSpaceAndRendersBoxesOnEveryChangedRow()
  {
    CaptureAppResult capture = Capture("s-2", "delta", "s-1", MainWindow,
        El(3, "edit", "edit", "Name", "Ada", [15, 60, 120, 24], editable: true));

    string text = TreeTextRenderer.Render(capture);

    Assert.Contains(WindowRelativeBoxes, text, StringComparison.Ordinal);
    Assert.Contains("~ [3] edit \"Name\" = \"Ada\" (editable) box=[5,40,120,24]", text,
        StringComparison.Ordinal);
  }

  [Fact]
  public void NoChange_StatesTheBoxSpace_EvenThoughItRendersNoRows()
  {
    string text = TreeTextRenderer.Render(Capture("s-4", "no_change", "s-3", MainWindow));

    Assert.Contains(WindowRelativeBoxes, text, StringComparison.Ordinal);
  }

  [Fact]
  public void Full_APageOfFourHundredRows_StaysWithinTheStatedCeiling()
  {
    List<CaptureAppElement> elements = [];
    for (int i = 0; i < 400; i++)
    {
      elements.Add(El(i, "button", "button", "Button " + i,
          bounds: [i % 40 * 30, i / 40 * 30, 28, 28], actions: ["press"], pressable: true));
    }

    CaptureAppResult capture = Capture("s-1", "full", null, MainWindow, [.. elements]);

    string text = TreeTextRenderer.Render(capture);

    Assert.True(text.Length <= 120_000,
        $"a 400-row page rendered {text.Length} characters, over the 120,000 ceiling");
    // Every one of the 400 rows carries its box, so the token is unconditional.
    string[] rows = [.. text.Split('\n')
        .Where(line => line.TrimStart().StartsWith('[', StringComparison.Ordinal))];
    Assert.Equal(400, rows.Length);
    Assert.All(rows, row => Assert.Contains(" box=[", row, StringComparison.Ordinal));
    // The window origin is [10,20], so the first element's screen [0,0] reads as [-10,-20].
    Assert.Contains("box=[-10,-20,28,28]", text, StringComparison.Ordinal);
    Assert.Contains("box=[1160,250,28,28]", text, StringComparison.Ordinal);
  }

  [Fact]
  public void DisabledFlag_AndFullFlagOrder_RenderInCanonicalSequence()
  {
    CaptureAppResult capture = Capture("s-1", "full", null, MainWindow,
        El(0, "button", "button", "Broken", bounds: [0, 0, 40, 20], enabled: false,
            editable: true, actions: ["press"], pressable: true, hasMenu: true, selected: true));

    string text = TreeTextRenderer.Render(capture);

    Assert.Contains(" [0] button \"Broken\" (pressable editable has_menu selected default_action disabled)", text, StringComparison.Ordinal);
  }

  [Fact]
  public void Depth_IsDerivedFromBoundsContainment_UpToTheTwentyFourCap()
  {
    CaptureAppResult capture = Capture("s-1", "full", null, MainWindow,
        El(0, "pane", "pane", "Root", bounds: [0, 0, 800, 600]),
        El(1, "pane", "pane", "Mid", bounds: [10, 10, 700, 500]),
        El(2, "button", "button", "Deep", bounds: [20, 20, 60, 24], actions: ["press"], pressable: true));

    string text = TreeTextRenderer.Render(capture);

    Assert.Contains(" [0] pane \"Root\"", text, StringComparison.Ordinal);
    Assert.Contains("  [1] pane \"Mid\"", text, StringComparison.Ordinal);
    Assert.Contains("   [2] button \"Deep\"", text, StringComparison.Ordinal);
  }

  /// <summary>A document scrolled 45% down with 20% of its content visible: the row carries
  ///     the position and the visible share, and the header says the region is partway down
  ///     with more below - the fact a caller needs to know before scrolling again.</summary>
  [Fact]
  public void Scroll_PartwayDown_RendersRowTokenAndHeaderLine()
  {
    CaptureAppResult capture = Capture("s-1", "full", null, MainWindow,
        El(0, "document", "control", "Results", bounds: [0, 0, 800, 600],
            scroll: new CaptureAppScroll(45, 20, false, CaptureAppScroll.NoScroll)));

    string text = TreeTextRenderer.Render(capture);

    Assert.Contains("scroll: [0] \"Results\" 45% down, more below (scroll=45%/20%)", text, StringComparison.Ordinal);
    Assert.Contains("box=[-10,-20,800,600] scroll=45%/20%", text, StringComparison.Ordinal);
  }

  /// <summary>The same document scrolled to the end: the header says so, because a caller
  ///     that cannot tell the end from the middle scrolls a region that will not move.</summary>
  [Fact]
  public void Scroll_AtTheEnd_SaysSoInsteadOfMoreBelow()
  {
    CaptureAppResult capture = Capture("s-1", "full", null, MainWindow,
        El(0, "document", "control", "Results", bounds: [0, 0, 800, 600],
            scroll: new CaptureAppScroll(80, 20, false, CaptureAppScroll.NoScroll)));

    string text = TreeTextRenderer.Render(capture);

    Assert.Contains("scroll: [0] \"Results\" at the end, nothing below (scroll=80%/20%)", text, StringComparison.Ordinal);
    Assert.DoesNotContain("more below", text, StringComparison.Ordinal);
  }

  /// <summary>The top of a region: position 0 is stated as the top, not as '0% down'.</summary>
  [Fact]
  public void Scroll_AtTheTop_SaysAtTheTop()
  {
    CaptureAppResult capture = Capture("s-1", "full", null, MainWindow,
        El(0, "document", "control", "Results", bounds: [0, 0, 800, 600],
            scroll: new CaptureAppScroll(0, 25, false, CaptureAppScroll.NoScroll)));

    string text = TreeTextRenderer.Render(capture);

    Assert.Contains("scroll: [0] \"Results\" at the top (scroll=0%/25%)", text, StringComparison.Ordinal);
  }

  /// <summary>A horizontally scrollable table at 0% horizontal states the horizontal extent
  ///     in the same token: a table scrolled off to the side is as invisible as one scrolled
  ///     down, and the caller needs the position on both axes from the one row.</summary>
  [Fact]
  public void Scroll_HorizontallyScrollable_CarriesTheHorizontalPart()
  {
    string? token = TreeTextRenderer.ScrollToken(10, 40, horizontallyScrollable: true, horizontalPercent: 0);

    Assert.Equal("scroll=10%/40% horizontal=0%", token);
  }

  /// <summary>A non-scrollable element renders no token: UIA's no-scroll sentinel means the
  ///     axis does not scroll, so there is no position to disclose.</summary>
  [Fact]
  public void ScrollToken_NoScrollSentinel_ReturnsNull()
  {
    Assert.Null(TreeTextRenderer.ScrollToken(CaptureAppScroll.NoScroll, 100, false, CaptureAppScroll.NoScroll));
    Assert.Null(TreeTextRenderer.ScrollToken(null, 100, false, null));
  }

  [Fact]
  public void ScrollToken_RoundsPercentagesToWholeNumbers()
  {
    Assert.Equal("scroll=45%/20%", TreeTextRenderer.ScrollToken(45.3, 20.4, false, null));
    Assert.Equal("scroll=46%/21%", TreeTextRenderer.ScrollToken(45.5, 20.5, false, null));
  }

  /// <summary>An element with no scroll pattern renders no token and contributes no header
  ///     line, so an observation of a surface with no scrollable region is unchanged.</summary>
  [Fact]
  public void Scroll_NonScrollableElement_RendersNoTokenAndNoHeaderLine()
  {
    CaptureAppResult capture = Capture("s-1", "full", null, MainWindow,
        El(0, "button", "button", "OK", bounds: [0, 0, 60, 24], actions: ["press"], pressable: true));

    string text = TreeTextRenderer.Render(capture);

    Assert.DoesNotContain("scroll", text, StringComparison.Ordinal);
    Assert.Contains(" [0] button \"OK\" (pressable default_action) box=[-10,-20,60,24]", text, StringComparison.Ordinal);
  }

  /// <summary>Every scrollable element gets its own header line, each naming its index, so a
  ///     caller with two scrolled regions can tell which one is where.</summary>
  [Fact]
  public void Scroll_TwoScrollableElements_RenderOneLineEach()
  {
    CaptureAppResult capture = Capture("s-1", "full", null, MainWindow,
        El(0, "pane", "pane", "Sidebar", bounds: [0, 0, 200, 600],
            scroll: new CaptureAppScroll(0, 90, false, CaptureAppScroll.NoScroll)),
        El(1, "document", "control", "Results", bounds: [200, 0, 600, 600],
            scroll: new CaptureAppScroll(50, 10, false, CaptureAppScroll.NoScroll)));

    string text = TreeTextRenderer.Render(capture);

    Assert.Contains("scroll: [0] \"Sidebar\" at the top (scroll=0%/90%)", text, StringComparison.Ordinal);
    Assert.Contains("scroll: [1] \"Results\" 50% down, more below (scroll=50%/10%)", text, StringComparison.Ordinal);
  }

  /// <summary>The three wordings are produced by one pure function, so the end condition
  ///     cannot drift between the header and the token.</summary>
  [Fact]
  public void ScrollPositionText_NamesTopPartwayAndEnd()
  {
    Assert.Equal("at the top", TreeTextRenderer.ScrollPositionText(0, 100));
    Assert.Equal("45% down, more below", TreeTextRenderer.ScrollPositionText(45, 20));
    Assert.Equal("at the end, nothing below", TreeTextRenderer.ScrollPositionText(90, 10));
  }

  /// <summary>An untitled region still renders a header line: the index is what addresses it,
  ///     and an empty title is no reason to withhold the position.</summary>
  [Fact]
  public void ScrollSummary_UntitledElement_StillRendersTheIndex()
  {
    string? line = TreeTextRenderer.ScrollSummary(7, null, new CaptureAppScroll(30, 30, false, CaptureAppScroll.NoScroll));

    Assert.Equal("scroll: [7] \"\" 30% down, more below (scroll=30%/30%)", line);
  }
}
