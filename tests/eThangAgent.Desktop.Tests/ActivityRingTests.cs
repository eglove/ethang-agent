using eThangAgent.Desktop.Views;

namespace eThangAgent.Desktop.Tests;

/// <summary>The activity ring's reading: one arc per kind of work running, and no arc at all
///     when nothing is.</summary>
public sealed class ActivityRingTests
{
  /// <summary>A ring nothing runs for draws no arc: it is the dim rest ring.</summary>
  [Fact]
  public void NoWork_DrawsNoArc()
    => Assert.Empty(ActivityRing.Arcs(agents: false, workflows: false));

  /// <summary>One kind of work draws one arc, in that kind's own color, with a gap so the turn
  ///     is visible.</summary>
  [Theory]
  [InlineData(true, false, true)]
  [InlineData(false, true, false)]
  public void OneKindOfWork_DrawsOneArcOfThatKind(bool agents, bool workflows, bool isAgent)
  {
    ActivityArc arc = Assert.Single(ActivityRing.Arcs(agents, workflows));

    Assert.Equal(isAgent, arc.IsAgent);
    Assert.Equal(0, arc.StartDegrees);
    Assert.InRange(arc.SweepDegrees, 1, 359);
  }

  /// <summary>Both kinds running draw two arcs, one of each kind, and they do not overlap:
  ///     the two arcs together stay inside one turn of the ring.</summary>
  [Fact]
  public void BothKinds_DrawTwoArcsThatDoNotOverlap()
  {
    IReadOnlyList<ActivityArc> arcs = ActivityRing.Arcs(agents: true, workflows: true);

    Assert.Equal(2, arcs.Count);
    _ = Assert.Single(arcs, arc => arc.IsAgent);
    _ = Assert.Single(arcs, arc => !arc.IsAgent);
    ActivityArc first = arcs[0];
    ActivityArc second = arcs[1];
    Assert.True(first.StartDegrees + first.SweepDegrees < second.StartDegrees,
        "the agents' arc must end before the workflows' arc begins");
    Assert.True(second.StartDegrees + second.SweepDegrees <= first.StartDegrees + 360,
        "the workflows' arc must close the turn without running past it");
  }
}
