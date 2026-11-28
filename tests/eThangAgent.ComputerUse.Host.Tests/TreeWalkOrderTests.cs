using FlaUI.Core.Definitions;

namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>Walk order decides what the first page of an observe shows. A browser
///     window's control-view children lead with the tab strip, toolbar and omnibox, so a
///     page-sized slice of the walk is chrome rather than content and the document sits
///     far past it. Content-bearing subtrees are walked first.</summary>
public class TreeWalkOrderTests
{
  [Fact]
  public void ContentBearingRoles_RankBeforeChrome()
  {
    Assert.True(UiaWalk.RankFor(ControlType.Document) < UiaWalk.RankFor(ControlType.ToolBar));
    Assert.True(UiaWalk.RankFor(ControlType.Pane) < UiaWalk.RankFor(ControlType.Tab));
    Assert.True(UiaWalk.RankFor(ControlType.List) < UiaWalk.RankFor(ControlType.MenuBar));
  }

  [Fact]
  public void UnknownRole_RanksWithContent() =>
    Assert.Equal(UiaWalk.RankFor(ControlType.Document), UiaWalk.RankFor(ControlType.Custom));

  [Fact]
  public void StableWithinARank()
  {
    ControlType[] children = [ControlType.Tab, ControlType.Document, ControlType.ToolBar, ControlType.Pane];
    ControlType[] ordered = [.. UiaWalk.OrderChildren(children)];
    Assert.Equal([ControlType.Document, ControlType.Pane, ControlType.Tab, ControlType.ToolBar], ordered);
  }

  /// <summary>A scrollable region's position is read during the walk, so the row carries the
  ///     position and not merely the capability. The decision is asserted at the seam with the
  ///     pattern's own numbers: a FlaUI AutomationElement cannot be faked (its only constructor
  ///     takes a FrameworkAutomationElementBase with 62 abstract members), so the seam is what
  ///     the test drives and the production path is the thin adapter over a real element.</summary>
  [Fact]
  public void ScrollReading_SupportedPattern_ReportsPositionAndExtent()
  {
    ScrollReading reading = Assert.NotNull(UiaWalk.ScrollReadingFor(supported: true,
        verticalPercent: 45.3, verticalViewPercent: 20.4, horizontallyScrollable: false,
        horizontalPercent: -1));

    Assert.Equal(45.3, reading.VerticalPercent);
    Assert.Equal(20.4, reading.VerticalViewPercent);
    Assert.False(reading.HorizontallyScrollable);
  }

  /// <summary>A non-scrollable element yields no reading at all, so its row carries no
  ///     scroll state and the renderer states no position for it.</summary>
  [Fact]
  public void ScrollReading_UnsupportedPattern_ReportsNothing()
  {
    Assert.Null(UiaWalk.ScrollReadingFor(supported: false, verticalPercent: 0,
        verticalViewPercent: 100, horizontallyScrollable: false, horizontalPercent: -1));
  }

  /// <summary>A supported pattern whose vertical axis reports UIA's no-scroll sentinel also
  ///     yields no reading: a control that cannot scroll vertically has no position to state,
  ///     and reporting 0% would claim it sits at the top of something.</summary>
  [Fact]
  public void ScrollReading_NoScrollSentinel_ReportsNothing()
  {
    Assert.Null(UiaWalk.ScrollReadingFor(supported: true, verticalPercent: -1,
        verticalViewPercent: -1, horizontallyScrollable: true, horizontalPercent: 0));
  }

  /// <summary>A horizontally scrollable region keeps its horizontal extent alongside the
  ///     vertical position, so one row names both axes.</summary>
  [Fact]
  public void ScrollReading_HorizontallyScrollable_KeepsTheHorizontalExtent()
  {
    ScrollReading reading = Assert.NotNull(UiaWalk.ScrollReadingFor(supported: true,
        verticalPercent: 10, verticalViewPercent: 40, horizontallyScrollable: true, horizontalPercent: 0));

    Assert.True(reading.HorizontallyScrollable);
    Assert.Equal(0, reading.HorizontalPercent);
  }

  /// <summary>A handle is derived from the runtime id alone, so the same control names the same
  ///     handle however the tree was renumbered around it, and two controls never collide. The
  ///     derivation is asserted on the pure function: a FlaUI AutomationElement cannot be faked
  ///     (its only constructor takes a FrameworkAutomationElementBase with 62 abstract members),
  ///     so the production path is the thin adapter over a real element's runtime id.</summary>
  [Fact]
  public void HandleFor_IsStableForOneRuntimeId_AndDistinctForAnother()
  {
    string? first = UiaWalk.HandleFor([26, 43]);

    Assert.Equal(first, UiaWalk.HandleFor([26, 43]));
    Assert.NotEqual(first, UiaWalk.HandleFor([26, 44]));
    Assert.NotEqual(UiaWalk.HandleFor([26, 43]), UiaWalk.HandleFor([43, 26]));
  }

  /// <summary>The handle is lowercase hex of the runtime id's elements joined by '.', so a
  ///     runtime id is readable straight off the row and two ids of different length cannot
  ///     render the same token.</summary>
  [Fact]
  public void HandleFor_RendersLowercaseHexJoinedByDots()
  {
    Assert.Equal("1a.2b", UiaWalk.HandleFor([26, 43]));
    Assert.Equal("ff.0", UiaWalk.HandleFor([255, 0]));
    Assert.Equal("1a.2b.3c", UiaWalk.HandleFor([26, 43, 60]));
  }

  /// <summary>An element whose runtime id cannot be read carries no handle, so its row renders
  ///     no #token and no handle target can ever name it.</summary>
  [Fact]
  public void HandleFor_NoRuntimeId_IsNull()
  {
    Assert.Null(UiaWalk.HandleFor(null));
    Assert.Null(UiaWalk.HandleFor([]));
  }
}
