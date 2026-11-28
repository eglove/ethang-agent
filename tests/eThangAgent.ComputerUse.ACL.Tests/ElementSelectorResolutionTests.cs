using System.Text.Json;
using eThangAgent.ToolDomain;
using eThangAgent.Vision.ACL;

namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>A role-and-name selector resolves in the ACL, against the ledger's latest
///     observation, and travels to the app as an element index - so the broker protocol is
///     untouched and the host needs no change. Every expectation is asserted through the
///     real resolution path over a real ledger, with no pipe and no broker process.</summary>
public class ElementSelectorResolutionTests
{
  private const int Pid = 1234;
  private const int WindowId = 77;

  private static string Row(int index, string role, string title, int x, int y, int w, int h) =>
      RowOf(index, role, title, [x, y, w, h], null);

  /// <summary>One row carrying a handle, so a handle target is resolved against the same wire
  ///     shape the host emits.</summary>
  private static string HandledRow(int index, string role, string title, string handle) =>
      RowOf(index, role, title, [100, 100, 80, 24], handle);

  private static string RowOf(int index, string role, string title, int[] bounds, string? handle) =>
      "{\"index\":" + index + ",\"role\":\"" + role + "\",\"kind\":\"control\","
      + "\"title\":\"" + title + "\",\"value\":null,\"bounds\":[" + bounds[0] + "," + bounds[1] + "," + bounds[2] + "," + bounds[3] + "],"
      + "\"enabled\":true,\"editable\":false,\"actions\":[],\"focused\":false,\"selected\":false,"
      + "\"pressable\":true,\"has_menu\":false"
      + (handle is null ? "" : ",\"handle\":\"" + handle + "\"")
      + "}";

  private static string CaptureJson(params string[] rows) =>
      "{\"id\":1,\"result\":{\"state_id\":\"s-1\",\"snapshot_mode\":\"full\","
      + "\"app\":{\"pid\":" + Pid + ",\"name\":\"app\"},"
      + "\"window\":{\"title\":\"w\",\"window_id\":" + WindowId + ",\"bounds\":[0,0,800,600],"
      + "\"surface_kind\":\"window\",\"surface_lifecycle\":\"stable\"},"
      + "\"elements\":[" + string.Join(",", rows) + "]}}";

  /// <summary>An access over a real ledger, populated by one capture the model saw. The
  ///     supervisor is never connected: nothing here takes a wire round trip.</summary>
  private static BrokerComputerAccess AccessWith(out BrokerSupervisor supervisor, params string[] rows)
  {
    BrokerComputerAccess access = AccessNeverObserved(out supervisor);
    BrokerReply reply = BrokerReply.Parse(CaptureJson(rows)) ?? throw new InvalidOperationException("fixture parse failed");
    _ = access.CaptureToObservation(reply);
    return access;
  }

  /// <summary>An access whose ledger holds no observation of the window at all, so a target has
  ///     nothing to resolve against.</summary>
  private static BrokerComputerAccess AccessNeverObserved(out BrokerSupervisor supervisor)
  {
    supervisor = new BrokerSupervisor("C:\\no\\such\\host.exe", "ethang-selector-test", "t");
    return new(supervisor, new VisionAccess());
  }

  private static ComputerAppRef App => ComputerAppRef.ByPid(Pid, WindowId);

  private static ComputerCommand.Click ClickOn(ComputerTarget target) =>
      new(target, App);

  /// <summary>Example 1: one button reads 'Open', so the click resolves to that element and
  ///     the index - not the selector - is what the broker receives.</summary>
  [Fact]
  public async Task Selector_ResolvesToOneElement_AndTheResolvedIndexTravelsOnTheWire()
  {
    BrokerComputerAccess access = AccessWith(out _,
        Row(0, "window", "Doc", 0, 0, 800, 600),
        Row(4, "button", "Open", 100, 100, 80, 24),
        Row(5, "button", "Cancel", 190, 100, 80, 24));
    await using (access.ConfigureAwait(true))
    {
      ComputerOutcome.Failure? failure = access.ResolvePrimaryTarget(
          ClickOn(ComputerTarget.Selector("Button", "Open")),
          ComputerTarget.Selector("Button", "Open"), out BrokerComputerAccess.ResolvedTarget resolved);

      Assert.Null(failure);
      Assert.Equal(4, resolved.ElementIndex);
      Assert.Null(resolved.Hit);

      JsonElement wire = BrokerComputerAccess.ParametersFor(
          ClickOn(ComputerTarget.Selector("Button", "Open")), resolved, BrokerComputerAccess.ResolvedTarget.None);
      Assert.Equal(4, wire.GetProperty("element").GetInt32());
    }
  }

  /// <summary>Example 2: two buttons read 'Open', so the resolution is ambiguous and the
  ///     failure lists both candidates with their indices and boxes - the caller picks one.
  ///     </summary>
  [Fact]
  public async Task Selector_MatchingTwoElements_IsAmbiguousAndNothingIsDispatched()
  {
    BrokerComputerAccess access = AccessWith(out _,
        Row(2, "button", "Open", 100, 100, 80, 24),
        Row(7, "button", "Open", 400, 300, 90, 30));
    await using (access.ConfigureAwait(true))
    {
      ComputerTarget selector = ComputerTarget.Selector("Button", "Open");
      ComputerOutcome.Failure? failure = access.ResolvePrimaryTarget(
          ClickOn(selector), selector, out BrokerComputerAccess.ResolvedTarget resolved);

      Assert.NotNull(failure);
      Assert.Equal(ComputerErrorCodes.AmbiguousElement, failure.Code);
      Assert.Contains("index 2", failure.Message, StringComparison.Ordinal);
      Assert.Contains("index 7", failure.Message, StringComparison.Ordinal);
      Assert.Null(resolved.ElementIndex);
    }
  }

  /// <summary>Example 3: no button reads 'Save', so the failure is ELEMENT_UNAVAILABLE and
  ///     names the role and name that were searched.</summary>
  [Fact]
  public async Task Selector_WithNoMatch_IsElementUnavailableNamingTheSelector()
  {
    BrokerComputerAccess access = AccessWith(out _,
        Row(1, "button", "Open", 100, 100, 80, 24));
    await using (access.ConfigureAwait(true))
    {
      ComputerTarget selector = ComputerTarget.Selector("Button", "Save");
      ComputerOutcome.Failure? failure = access.ResolvePrimaryTarget(
          ClickOn(selector), selector, out _);

      Assert.NotNull(failure);
      Assert.Equal(ComputerErrorCodes.ElementUnavailable, failure.Code);
      Assert.Contains("role 'Button' and name 'Save'", failure.Message, StringComparison.Ordinal);
    }
  }

  /// <summary>A selector against a window that was never observed tells the caller to observe
  ///     first rather than reporting an empty match set.</summary>
  [Fact]
  public async Task Selector_WithNoObservationOnRecord_SaysObserveFirst()
  {
    BrokerComputerAccess access = AccessWith(out _);
    await using (access.ConfigureAwait(true))
    {
      ComputerTarget selector = ComputerTarget.Selector("Button", "Open");
      ComputerOutcome.Failure? failure = access.ResolvePrimaryTarget(
          ClickOn(selector), selector, out _);

      Assert.NotNull(failure);
      Assert.Equal(ComputerErrorCodes.ElementUnavailable, failure.Code);
      Assert.Contains("observe first", failure.Message, StringComparison.Ordinal);
    }
  }

  /// <summary>A drag resolves its 'to' selector by the same rules, and the resolved index
  ///     travels under the drag's own wire key.</summary>
  [Fact]
  public async Task DragToSelector_ResolvesAndTravelsAsTheToElement()
  {
    BrokerComputerAccess access = AccessWith(out _,
        Row(3, "edit", "Name", 10, 40, 200, 24),
        Row(9, "listitem", "Reports", 10, 80, 200, 24));
    await using (access.ConfigureAwait(true))
    {
      ComputerCommand.Drag drag = new(ComputerTarget.Element(3), ComputerTarget.Selector("listitem", "Reports"), App);
      ComputerOutcome.Failure? failure = access.ResolveDragToTarget(
          drag, drag.To, out BrokerComputerAccess.ResolvedTarget resolved);

      Assert.Null(failure);
      Assert.Equal(9, resolved.ElementIndex);

      JsonElement wire = BrokerComputerAccess.ParametersFor(drag,
          new BrokerComputerAccess.ResolvedTarget(3, null), resolved);
      Assert.Equal(3, wire.GetProperty("element").GetInt32());
      Assert.Equal(9, wire.GetProperty("to_element").GetInt32());
    }
  }

  /// <summary>A handle resolves against the LATEST observation, so the index that travels on
  ///     the wire is the element's current one - 115 after the tree was renumbered, not the 71
  ///     the caller last saw. The handle itself never reaches the broker: the wire carries an
  ///     element index, exactly as an indexed target does.</summary>
  [Fact]
  public async Task Handle_ResolvesToTheCurrentIndex_AndOnlyTheIndexTravelsOnTheWire()
  {
    BrokerComputerAccess access = AccessWith(out _,
        HandledRow(71, "button", "Open", "1a2b"),
        HandledRow(72, "button", "Cancel", "1a2c"));
    await using (access.ConfigureAwait(true))
    {
      // A second observation renumbered the tree around the same control.
      BrokerReply renumbered = BrokerReply.Parse(CaptureJson(
          Row(0, "pane", "Sidebar", 0, 0, 200, 600),
          HandledRow(115, "button", "Open", "1a2b")))!;
      _ = access.CaptureToObservation(renumbered);

      ComputerCommand.Click click = ClickOn(ComputerTarget.ByHandle("1a2b"));
      ComputerOutcome.Failure? failure = access.ResolvePrimaryTarget(
          click, click.Target, out BrokerComputerAccess.ResolvedTarget resolved);

      Assert.Null(failure);
      Assert.Equal(115, resolved.ElementIndex);

      JsonElement wire = BrokerComputerAccess.ParametersFor(click, resolved, BrokerComputerAccess.ResolvedTarget.None);
      Assert.Equal(115, wire.GetProperty("element").GetInt32());
      Assert.False(wire.TryGetProperty("handle", out _));
      Assert.DoesNotContain("1a2b", wire.GetRawText(), StringComparison.Ordinal);
    }
  }

  /// <summary>A handle the latest observation does not carry is ELEMENT_UNAVAILABLE naming it,
  ///     and nothing is dispatched - a window that closed is exactly this case.</summary>
  [Fact]
  public async Task Handle_AbsentFromTheLatestObservation_IsElementUnavailableNamingIt()
  {
    BrokerComputerAccess access = AccessWith(out _,
        HandledRow(4, "button", "Open", "1a2b"));
    await using (access.ConfigureAwait(true))
    {
      ComputerCommand.Click click = ClickOn(ComputerTarget.ByHandle("deadbeef"));
      ComputerOutcome.Failure? failure = access.ResolvePrimaryTarget(
          click, click.Target, out BrokerComputerAccess.ResolvedTarget resolved);

      Assert.NotNull(failure);
      Assert.Equal(ComputerErrorCodes.ElementUnavailable, failure.Code);
      Assert.Contains("'deadbeef'", failure.Message, StringComparison.Ordinal);
      Assert.Null(resolved.ElementIndex);
    }
  }

  /// <summary>A handle target on a window never observed is told to observe first, rather than
  ///     being reported as a handle that does not exist.</summary>
  [Fact]
  public async Task Handle_WithNoObservationOnRecord_SaysObserveFirst()
  {
    BrokerComputerAccess access = AccessNeverObserved(out _);
    await using (access.ConfigureAwait(true))
    {
      ComputerCommand.Click click = ClickOn(ComputerTarget.ByHandle("1a2b"));
      ComputerOutcome.Failure? failure = access.ResolvePrimaryTarget(click, click.Target, out _);

      Assert.NotNull(failure);
      Assert.Equal(ComputerErrorCodes.ElementUnavailable, failure.Code);
      Assert.Contains("observe first", failure.Message, StringComparison.Ordinal);
    }
  }

  /// <summary>An indexed target still resolves exactly as it did: the selector form is an
  ///     addition, not a replacement, and the index it names is the index that travels.
  ///     </summary>
  [Fact]
  public async Task IndexedTarget_StillResolvesToTheIndexItNames()
  {
    BrokerComputerAccess access = AccessWith(out _,
        Row(6, "button", "Open", 100, 100, 80, 24));
    await using (access.ConfigureAwait(true))
    {
      ComputerTarget indexed = ComputerTarget.Element(6);
      ComputerOutcome.Failure? failure = access.ResolvePrimaryTarget(
          ClickOn(indexed), indexed, out BrokerComputerAccess.ResolvedTarget resolved);

      Assert.Null(failure);
      Assert.Equal(6, resolved.ElementIndex);
    }
  }
}
