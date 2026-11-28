using System.Text.Json;

namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>The pointer trail: what a dispatch records, what an observation reports, and
///     that reading it clears it. The cursor read and the send hooks are injected, so no
///     live desktop is involved.</summary>
public class PointerTrailTests
{
  private static PointerTrail TrailAt(int x, int y) => new(() => (x, y));

  [Fact]
  public void Record_ThenDrain_ReportsTheEventAndTheCursor()
  {
    PointerTrail trail = TrailAt(640, 300);

    trail.Record(new PointerEventRecord("click", 640, 300, Button: "left"));
    (int? cursorX, int? cursorY, IReadOnlyList<PointerEventRecord> events) = trail.Drain();

    Assert.Equal(640, cursorX);
    Assert.Equal(300, cursorY);
    PointerEventRecord recorded = Assert.Single(events);
    Assert.Equal("click", recorded.Kind);
    Assert.Equal((640, 300), (recorded.X, recorded.Y));
    Assert.Equal("left", recorded.Button);
  }

  [Fact]
  public void Drain_ClearsTheTrail_SoTheNextObservationReportsNoEvents()
  {
    // The trail is not persisted: a stale marker would point at a control that has moved.
    PointerTrail trail = TrailAt(1, 1);
    trail.Record(new PointerEventRecord("click", 10, 10, Button: "left"));
    _ = trail.Drain();

    (_, _, IReadOnlyList<PointerEventRecord> second) = trail.Drain();

    Assert.Empty(second);
  }

  [Fact]
  public void Record_KeepsAtMostTenEvents_DroppingTheOldest()
  {
    PointerTrail trail = TrailAt(0, 0);
    for (int i = 0; i < 13; i++)
    {
      trail.Record(new PointerEventRecord("click", i, i, Button: "left"));
    }

    (_, _, IReadOnlyList<PointerEventRecord> events) = trail.Drain();

    Assert.Equal(PointerTrail.MaxEvents, events.Count);
    Assert.Equal((3, 3), (events[0].X, events[0].Y));
    Assert.Equal((12, 12), (events[^1].X, events[^1].Y));
  }

  [Fact]
  public void Drain_ReportsAnUnavailableCursor_WhenTheReadFails()
  {
    PointerTrail trail = new(() => throw new InvalidOperationException("no cursor"));

    (int? cursorX, int? cursorY, _) = trail.Drain();

    Assert.Null(cursorX);
    Assert.Null(cursorY);
  }

  [Fact]
  public void Record_StampsEachEventWithTheStateTheLatestObservationReported()
  {
    // The event names the observation it was decided against, so a reader can tell whether
    // the click happened before or after the tree it is looking at.
    PointerTrail trail = TrailAt(0, 0);
    trail.NoteState("s-7");

    trail.Record(new PointerEventRecord("click", 10, 10, Button: "left"));
    (_, _, IReadOnlyList<PointerEventRecord> events) = trail.Drain();

    Assert.Equal("s-7", Assert.Single(events).StateId);
  }

  [Fact]
  public void Record_StampsNoState_BeforeAnyObservationHasBeenReported()
  {
    PointerTrail trail = TrailAt(0, 0);

    trail.Record(new PointerEventRecord("click", 10, 10, Button: "left"));
    (_, _, IReadOnlyList<PointerEventRecord> events) = trail.Drain();

    Assert.Null(Assert.Single(events).StateId);
  }

  [Fact]
  public void Points_ListsBothEndpointsForADrag_AndOneForAnythingElse()
  {
    Assert.Equal([(10, 10), (40, 40)], new PointerEventRecord("drag", 10, 10, 40, 40, "left").Points);
    Assert.Equal([(10, 10)], new PointerEventRecord("click", 10, 10, Button: "left").Points);
    Assert.Equal([(10, 10)], new PointerEventRecord("scroll", 10, 10, Direction: "down").Points);
  }

  // ---- the dispatcher records every dispatched pointer event with its resolved point ----

  [Fact]
  public void Click_RecordsOneClickEvent_AtTheResolvedPoint()
  {
    List<PointerEventRecord> recorded = [];
    InputDispatch dispatch = Dispatch(recorded);

    BrokerResponse reply = dispatch.Click(JsonElement.Parse("{\"x\":640,\"y\":300}"), targetPid: -1);

    Assert.Null(reply.Error);
    PointerEventRecord click = Assert.Single(recorded);
    Assert.Equal("click", click.Kind);

    Assert.Equal((640, 300), (click.X, click.Y));
    Assert.Equal("left", click.Button);
  }

  [Fact]
  public void Drag_RecordsOneDragEvent_WithBothEndpoints_NeverTwoClicks()
  {
    List<PointerEventRecord> recorded = [];
    InputDispatch dispatch = Dispatch(recorded);

    BrokerResponse reply = dispatch.Drag(
        JsonElement.Parse("{\"x\":100,\"y\":100,\"to_x\":400,\"to_y\":400}"), targetPid: -1);

    Assert.Null(reply.Error);
    _ = Assert.Single(recorded);
    PointerEventRecord drag = recorded[0];
    Assert.Equal("drag", drag.Kind);
    Assert.Equal((100, 100), (drag.X, drag.Y));
    Assert.Equal((400, 400), (drag.ToX, drag.ToY));
    Assert.DoesNotContain(recorded, e => e.Kind == "click");
  }

  [Fact]
  public void Scroll_RecordsOneScrollEvent_CarryingItsDirection()
  {
    List<PointerEventRecord> recorded = [];
    InputDispatch dispatch = Dispatch(recorded);

    BrokerResponse reply = dispatch.Scroll(
        JsonElement.Parse("{\"x\":200,\"y\":250,\"scroll_direction\":\"down\"}"), targetPid: -1);

    Assert.Null(reply.Error);
    _ = Assert.Single(recorded);
    PointerEventRecord scroll = recorded[0];
    Assert.Equal("scroll", scroll.Kind);
    Assert.Equal((200, 250), (scroll.X, scroll.Y));
    Assert.Equal("down", scroll.Direction);
  }

  [Fact]
  public void RefusedDispatch_RecordsNothing()
  {
    // Nothing reached a delivery hook, so nothing is claimed to have landed.
    List<PointerEventRecord> recorded = [];
    InputDispatch dispatch = Dispatch(recorded);

    BrokerResponse reply = dispatch.Click(JsonElement.Parse("{\"element\":7}"), targetPid: -1);

    Assert.Equal("invalid_request", reply.Error?.Code);
    Assert.Empty(recorded);
  }

  /// <summary>A dispatcher whose three pointer hooks record instead of injecting, and whose
  ///     pointer trail is the list under test.</summary>
  private static InputDispatch Dispatch(List<PointerEventRecord> recorded) =>
    new(new InputDispatchServices(
        () => -1,
        new InputHooks(
            SendChord: _ => true,
            SendText: _ => true,
            SendDrag: (_, _, _, _, _) => true,
            SendMouseButtonAt: (_, _, _) => true,
            SendWheelAt: (_, _, _, _) => true),
        DoubleBacked: true,
        PointerTrail: recorded.Add));
}
