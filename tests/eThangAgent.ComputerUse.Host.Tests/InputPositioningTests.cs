using System.Text.Json;

namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>Fix round 5 (F1/F3): a click or scroll that names a target must ACT at
///     that target. Coordinate targets dispatch a real MOVE|ABSOLUTE|VIRTUALDESK row
///     (the drag path's move machinery) BEFORE the button/wheel rows; element targets
///     route through the UIA element path (invoke / scroll pattern); horizontal wheel
///     scroll is an honest typed action_unavailable. The send sinks are recording
///     doubles, so the wire tests prove the dispatch targeted the requested point
///     while dispatching NO real input; the row shapes are pinned over injected
///     extents (the same seam DragSequencePinTests uses).</summary>
public class InputPositioningTests
{
  // ---- F1: click row shapes over injected extents ----

  [Fact]
  public void ClickRows_CoordinateTarget_MoveRowPrecedesButtonRows_AtTheNormalizedPoint()
  {
    NativeInput.TaggedMouseRow[] rows = NativeInput.BuildClickRows("left", 100, 50, cx: 1000, cy: 500);
    Assert.True(rows.Length >= 3, "a targeted click is move + down + up");
    Assert.Equal(0x0001u | 0x8000u | 0x4000u, rows[0].Flags); // MOVE | ABSOLUTE | VIRTUALDESK
    Assert.Equal(6554, rows[0].Dx); // round(100 * 65535 / 1000)
    Assert.Equal(6554, rows[0].Dy); // round(50 * 65535 / 500)
    Assert.Equal("down", rows[^2].Role);
    Assert.Equal("up", rows[^1].Role);
  }

  [Fact]
  public void ClickRows_DegenerateExtents_YieldNoRows_NeverADegenerateEvent()
  {
    NativeInput.TaggedMouseRow[] rows = NativeInput.BuildClickRows("left", 10, 10, cx: 0, cy: 0);
    Assert.Empty(rows);
  }

  // ---- F3: wheel row over injected pages ----

  [Theory]
  [InlineData("up", 2, 240u)]          // two pages up: +2 * WHEEL_DELTA
  [InlineData("down", 3, 4294966936u)] // three pages down: -360 as uint32
  public void WheelRow_DirectionAndPages_MapToSignedMouseData(string direction, int pages, uint expected)
  {
    NativeInput.TaggedMouseRow row = NativeInput.BuildWheelRow(direction, pages);
    Assert.Equal(0x0800u, row.Flags);      // MOUSEEVENTF_WHEEL
    Assert.Equal(expected, row.MouseData); // signed pages * WHEEL_DELTA(120)
    Assert.Equal(0, row.Dx);
    Assert.Equal(0, row.Dy);
  }

  [Fact]
  public void WheelDelta_Is120() => Assert.Equal(120, NativeInput.WheelDelta);

  // ---- F1 wire: the recording click sink sees the resolved point ----

  [Fact]
  public void Click_CoordinateTarget_DispatchesMoveThenButton_AtTheRequestedPoint_NoRealInput()
  {
    PipeServer server = FakeConnectionFactory.WithRecordingClick(foreground: 4242);
    _ = server.Dispatch(0, "authenticate", JsonElement.Parse("{\"token\":\"t\"}"), connectionId: 1);
    _ = server.Dispatch(2, "controller_takeover", null, connectionId: 1);
    BrokerResponse reply = server.Dispatch(3, "click",
        JsonElement.Parse("{\"x\":100,\"y\":50}"), connectionId: 1);
    Assert.Null(reply.Error);
    Assert.Equal(1, server.InputDispatch.ClickCalls);
    Assert.Equal((100, 50), server.InputDispatch.LastClickPoint);
    Assert.Equal("left", server.InputDispatch.LastClickButton);
  }

  [Fact]
  public void Click_ElementTarget_RoutesThroughTheElementPath_Invoke()
  {
    PipeServer server = FakeConnectionFactory.WithRecordingClick(foreground: 4242);
    CountingElementOps ops = new();
    server.InputDispatch.SetElementOps(ops);
    _ = server.Dispatch(0, "authenticate", JsonElement.Parse("{\"token\":\"t\"}"), connectionId: 1);
    _ = server.Dispatch(2, "controller_takeover", null, connectionId: 1);
    BrokerResponse reply = server.Dispatch(3, "click",
        JsonElement.Parse("{\"element\":7}"), connectionId: 1);
    Assert.Null(reply.Error);
    Assert.Equal([7], ops.Invoked);
    Assert.Equal(0, server.InputDispatch.ClickCalls); // the element path, never the pointer path
  }

  [Fact]
  public void Click_UnresolvableElementTarget_IsTypedInvalidRequest_NothingDispatched()
  {
    PipeServer server = FakeConnectionFactory.WithRecordingClick(foreground: 4242);
    _ = server.Dispatch(0, "authenticate", JsonElement.Parse("{\"token\":\"t\"}"), connectionId: 1);
    _ = server.Dispatch(2, "controller_takeover", null, connectionId: 1);
    BrokerResponse reply = server.Dispatch(3, "click",
        JsonElement.Parse("{\"element\":77}"), connectionId: 1);
    _ = Assert.NotNull(reply.Error);
    Assert.Equal("invalid_request", reply.Error.Value.Code);
    Assert.Equal(0, server.InputDispatch.ClickCalls);
    Assert.Equal(0, server.InputDispatch.SendInputCalls);
  }

  [Fact]
  public void Click_EventStrategy_MismatchedForeground_RefusesBeforeAnyRow()
  {
    PipeServer server = FakeConnectionFactory.WithRecordingClick(foreground: 1);
    _ = server.Dispatch(0, "authenticate", JsonElement.Parse("{\"token\":\"t\"}"), connectionId: 1);
    _ = server.Dispatch(2, "controller_takeover", null, connectionId: 1);
    BrokerResponse reply = server.Dispatch(3, "click",
        JsonElement.Parse("{\"x\":5,\"y\":6,\"strategy\":\"event\",\"app_ref\":{\"pid\":4242}}"), connectionId: 1);
    _ = Assert.NotNull(reply.Error);
    Assert.Equal("foreground_required", reply.Error.Value.Code);
    Assert.Equal(0, server.InputDispatch.ClickCalls);
    Assert.Equal(0, server.InputDispatch.SendInputCalls);
  }

  // ---- F3 wire: scroll ----

  /// <summary>A coordinate scroll over a region that carries a Scroll pattern is POSITIONED
  ///     by percentage through that pattern, so scroll_amount means the same thing whatever
  ///     the content: the wheel is never used, because a notch moves a content-dependent
  ///     amount (measured at 1.3%-2.2% of a live Chrome page) and nothing at all once the
  ///     region is at its end.</summary>
  [Fact]
  public void Scroll_Vertical_CoordinateTarget_PositionsTheRegionByPercent_NotTheWheel()
  {
    PipeServer server = FakeConnectionFactory.WithRecordingClick(foreground: 4242);
    CountingElementOps ops = new() { ScrollableAtPoint = 9 };
    server.InputDispatch.SetElementOps(ops);
    _ = server.Dispatch(0, "authenticate", JsonElement.Parse("{\"token\":\"t\"}"), connectionId: 1);
    _ = server.Dispatch(2, "controller_takeover", null, connectionId: 1);
    BrokerResponse reply = server.Dispatch(3, "scroll",
        JsonElement.Parse("{\"x\":12,\"y\":34,\"scroll_direction\":\"down\",\"scroll_amount\":40}"), connectionId: 1);
    Assert.Null(reply.Error);
    Assert.Equal([(9, "down", 40)], ops.Scrolled);
    Assert.Equal(0, server.InputDispatch.ScrollCalls);
    Assert.Equal(("down", 40), server.InputDispatch.LastScrollRequest);
  }

  /// <summary>A point with no scrollable region behind it falls back to the wheel, driven by a
  ///     notch count derived from the measured notch size rather than by the percentage
  ///     itself.</summary>
  [Fact]
  public void Scroll_CoordinateTargetWithNoRegionBehindIt_FallsBackToTheWheel()
  {
    PipeServer server = FakeConnectionFactory.WithRecordingClick(foreground: 4242);
    server.InputDispatch.SetElementOps(new CountingElementOps());
    _ = server.Dispatch(0, "authenticate", JsonElement.Parse("{\"token\":\"t\"}"), connectionId: 1);
    _ = server.Dispatch(2, "controller_takeover", null, connectionId: 1);
    BrokerResponse reply = server.Dispatch(3, "scroll",
        JsonElement.Parse("{\"x\":12,\"y\":34,\"scroll_direction\":\"down\",\"scroll_amount\":50}"), connectionId: 1);
    Assert.Null(reply.Error);
    Assert.Equal(1, server.InputDispatch.ScrollCalls);
    Assert.Equal((12, 34), server.InputDispatch.LastScrollPoint);
    Assert.Equal(("down", 50), server.InputDispatch.LastScrollRequest);
  }

  /// <summary>The notch conversion is measured, not invented: one notch moves about 1.8% of a
  ///     page, so a percentage becomes a notch count by that measured size.</summary>
  [Theory]
  [InlineData(1, 1)]
  [InlineData(18, 10)]
  [InlineData(50, 28)]
  public void NotchesFor_ConvertsAPercentageByTheMeasuredNotchSize(int percent, int expected) =>
    Assert.Equal(expected, InputDispatch.NotchesFor(percent));

  [Fact]
  public void Scroll_ElementTarget_RoutesThroughTheElementPath_ScrollPattern()
  {
    PipeServer server = FakeConnectionFactory.WithRecordingClick(foreground: 4242);
    CountingElementOps ops = new();
    server.InputDispatch.SetElementOps(ops);
    _ = server.Dispatch(0, "authenticate", JsonElement.Parse("{\"token\":\"t\"}"), connectionId: 1);
    _ = server.Dispatch(2, "controller_takeover", null, connectionId: 1);
    BrokerResponse reply = server.Dispatch(3, "scroll",
        JsonElement.Parse("{\"element\":7,\"scroll_direction\":\"down\",\"scroll_amount\":1}"), connectionId: 1);
    Assert.Null(reply.Error);
    Assert.Equal([(7, "down", 1)], ops.Scrolled);
    Assert.Equal(0, server.InputDispatch.ScrollCalls); // element path, never the wheel path
  }

  [Fact]
  public void Scroll_Horizontal_CoordinateTarget_IsTypedActionUnavailable_NothingDispatched()
  {
    PipeServer server = FakeConnectionFactory.WithRecordingClick(foreground: 4242);
    _ = server.Dispatch(0, "authenticate", JsonElement.Parse("{\"token\":\"t\"}"), connectionId: 1);
    _ = server.Dispatch(2, "controller_takeover", null, connectionId: 1);
    BrokerResponse reply = server.Dispatch(3, "scroll",
        JsonElement.Parse("{\"x\":1,\"y\":2,\"scroll_direction\":\"left\",\"scroll_amount\":1}"), connectionId: 1);
    _ = Assert.NotNull(reply.Error);
    Assert.Equal("action_unavailable", reply.Error.Value.Code);
    Assert.Contains("horizontal", reply.Error.Value.Message, StringComparison.Ordinal);
    Assert.Equal(0, server.InputDispatch.ScrollCalls);
    Assert.Equal(0, server.InputDispatch.SendInputCalls);
  }

  [Fact]
  public void Scroll_UnresolvableTarget_IsTypedInvalidRequest_NothingDispatched()
  {
    PipeServer server = FakeConnectionFactory.WithRecordingClick(foreground: 4242);
    _ = server.Dispatch(0, "authenticate", JsonElement.Parse("{\"token\":\"t\"}"), connectionId: 1);
    _ = server.Dispatch(2, "controller_takeover", null, connectionId: 1);
    BrokerResponse reply = server.Dispatch(3, "scroll",
        JsonElement.Parse("{\"scroll_direction\":\"up\",\"scroll_amount\":1}"), connectionId: 1);
    _ = Assert.NotNull(reply.Error);
    Assert.Equal("invalid_request", reply.Error.Value.Code);
    Assert.Equal(0, server.InputDispatch.ScrollCalls);
  }
}

/// <summary>Element-op double wired through SetElementOps: journals invoke, focus, and
///     scroll calls so the element ROUTE is provable without a live UIA tree.</summary>
internal sealed class CountingElementOps : IElementBoundsResolver, IElementActionSink
{
  public List<int> Invoked { get; } = [];
  public List<string?> Boxes { get; } = [];
  public List<(int Element, string Direction, int Percent)> Scrolled { get; } = [];
  public List<int> Focused { get; } = [];
  public List<(int Element, string Value)> Selected { get; } = [];

  /// <summary>The element a coordinate scroll lands on, or -1 for a point with no
  ///     scrollable region behind it (the wheel fallback).</summary>
  public int ScrollableAtPoint { get; set; } = -1;

  public bool TryResolveBoundsCenter(int element, out int centerX, out int centerY)
  {
    centerX = 100;
    centerY = 90;
    return true;
  }

  public bool TryResolveScrollableAt(int screenX, int screenY, out int element)
  {
    element = ScrollableAtPoint;
    return element >= 0;
  }

  public BrokerResponse Invoke(int element, string? box)
  {
    Invoked.Add(element);
    Boxes.Add(box);
    return BrokerResponse.Accepted();
  }

  public BrokerResponse Focus(int element)
  {
    Focused.Add(element);
    return BrokerResponse.Accepted();
  }

  public BrokerResponse ScrollPercent(int element, string direction, int percent)
  {
    Scrolled.Add((element, direction, percent));
    return BrokerResponse.Accepted();
  }

  public BrokerResponse SelectOption(int element, string value)
  {
    Selected.Add((element, value));
    return BrokerResponse.Selected(value);
  }
}
