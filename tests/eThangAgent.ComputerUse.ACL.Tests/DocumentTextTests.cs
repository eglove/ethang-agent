using eThangAgent.ToolDomain;
using eThangAgent.Vision.ACL;

namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>The document text block assembles the accessibility tree's per-word fragments into
///     the lines they were read on, so a page's text arrives as a block instead of as hundreds of
///     one-word rows. A document-text observation renders no rows, so index targets stay gated
///     until a tree observation arrives.</summary>
public class DocumentTextTests
{
  private static readonly CaptureAppApp App = new(1234, "app", "aumid", "app.exe");

  private static readonly CaptureAppWindow Window =
      new("w", 77, [0, 0, 800, 600], "window", "stable");

  private static CaptureAppElement Text(int index, string title, int x, int y, int h = 19) =>
      new(index, "Text", "text", title, null, [x, y, 100, h], true, false, [], false, false, false, false, null, null, null);

  private static CaptureAppResult Capture(params CaptureAppElement[] elements) =>
      new("s-1", "full", null, App, Window, elements, null, null);

  /// <summary>Fragments that share a line are joined in x order, and lines follow y order: the
  ///     reading order the per-word fragmentation hides.</summary>
  [Fact]
  public void DocumentText_AssemblesWordFragmentsIntoReadingOrderLines()
  {
    CaptureAppResult capture = Capture(
        Text(1, "Windows", 10, 20),
        Text(2, "operating", 75, 20),
        Text(3, "system", 150, 20),
        Text(4, "Second", 10, 40),
        Text(5, "line", 75, 40));

    string block = TreeTextRenderer.DocumentTextBlock(capture.Elements);

    Assert.Contains("document text (2 line(s) assembled from 5 text rows in reading order):", block, StringComparison.Ordinal);
    Assert.Contains("Windows operating system\nSecond line\n", block, StringComparison.Ordinal);
  }

  /// <summary>A fragment whose box spans two lines stays on the line it STARTS: its top edge
  ///     is what places it, so a wrapped row does not drag the next line's words into its own.
  ///     </summary>
  [Fact]
  public void DocumentText_KeepsAWrappedFragmentOnTheLineItStarts()
  {
    CaptureAppResult capture = Capture(
        Text(1, "The quick", 10, 20, h: 39),
        Text(2, "brown", 120, 20),
        Text(3, "fox", 10, 40));

    string block = TreeTextRenderer.DocumentTextBlock(capture.Elements);

    Assert.Contains("The quick brown\nfox\n", block, StringComparison.Ordinal);
  }

  /// <summary>A surface whose tree carries no text rows says so instead of rendering an empty
  ///     block, and names the rows that ARE there so the caller knows what it did get.</summary>
  [Fact]
  public void DocumentText_WithNoTextRows_SaysSoAndNamesTheRowCount()
  {
    CaptureAppResult capture = Capture(
        new CaptureAppElement(1, "Button", "button", "OK", null, [10, 10, 60, 24], true, false, [], false, false, true, false, null, null, null));

    string block = TreeTextRenderer.DocumentTextBlock(capture.Elements);

    Assert.Contains("carries no text rows (1 rows present)", block, StringComparison.Ordinal);
    Assert.Contains("observe without document_text", block, StringComparison.Ordinal);
  }

  /// <summary>A row whose name is a whole document is not a text fragment: including it would
  ///     state the page a second time inside the block that already carries it.</summary>
  [Fact]
  public void DocumentText_SkipsAControlWhoseNameIsTheWholePage()
  {
    CaptureAppResult capture = Capture(
        Text(1, "Windows", 10, 20),
        new CaptureAppElement(2, "CheckBox", "checkbox", new string('x', 7000), null, [10, 40, 60, 24],
            true, false, [], false, false, true, false, null, null, null));

    string block = TreeTextRenderer.DocumentTextBlock(capture.Elements);

    Assert.Contains("1 line(s) assembled from 1 text rows", block, StringComparison.Ordinal);
    Assert.DoesNotContain("xxxx", block, StringComparison.Ordinal);
  }

  /// <summary>A document-text observation renders no rows, so the ledger records that the model
  ///     has not seen the tree: an index target is refused until a tree observation arrives,
  ///     while a role-and-name selector still resolves against the observation on record.
  ///     </summary>
  [Fact]
  public async Task DocumentTextObservation_LeavesIndexTargetsGated_ButASelectorStillResolves()
  {
    BrokerSupervisor supervisor = new("C:\\no\\such\\host.exe", "ethang-document-text-test", "t");
    BrokerComputerAccess access = new(supervisor, new VisionAccess());
    try
    {
      await using (access.ConfigureAwait(true))
      {
        BrokerReply reply = BrokerReply.Parse(CaptureJson()) ?? throw new InvalidOperationException("parse failed");
        _ = access.CaptureToObservation(reply, documentText: true);

        ComputerAppRef app = ComputerAppRef.ByPid(1234, 77);
        ComputerTarget byIndex = ComputerTarget.Element(4);
        ComputerOutcome.Failure? indexFailure = access.ResolvePrimaryTarget(
            new ComputerCommand.Click(byIndex, app), byIndex, out _);
        Assert.NotNull(indexFailure);
        Assert.Equal(ComputerErrorCodes.StaleState, indexFailure.Code);

        ComputerTarget byName = ComputerTarget.Selector("Button", "Open");
        ComputerOutcome.Failure? selectorFailure = access.ResolvePrimaryTarget(
            new ComputerCommand.Click(byName, app), byName, out BrokerComputerAccess.ResolvedTarget resolved);
        Assert.Null(selectorFailure);
        Assert.Equal(4, resolved.ElementIndex);
      }
    }
    finally
    {
      await supervisor.DisposeAsync().ConfigureAwait(true);
    }
  }

  private static string CaptureJson() =>
      "{\"id\":1,\"result\":{\"state_id\":\"s-1\",\"snapshot_mode\":\"full\","
      + "\"app\":{\"pid\":1234,\"name\":\"app\"},"
      + "\"window\":{\"title\":\"w\",\"window_id\":77,\"bounds\":[0,0,800,600],"
      + "\"surface_kind\":\"window\",\"surface_lifecycle\":\"stable\"},"
      + "\"elements\":["
      + "{\"index\":4,\"role\":\"Button\",\"kind\":\"button\",\"title\":\"Open\",\"value\":null,"
      + "\"bounds\":[100,100,80,24],\"enabled\":true,\"editable\":false,\"actions\":[],"
      + "\"focused\":false,\"selected\":false,\"pressable\":true,\"has_menu\":false}]}}";
}
