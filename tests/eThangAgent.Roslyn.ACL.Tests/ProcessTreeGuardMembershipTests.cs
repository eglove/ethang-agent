namespace eThangAgent.Roslyn.ACL.Tests;

// The membership rules over a sampled process list. A recorded parent id is just a number:
// when a parent exits its id can be reused by a member of the guarded tree, and unrelated
// processes still name that id as their parent. A child can never have started before its
// parent, so an edge whose child predates the member it names is stale and not counted.
public sealed class ProcessTreeGuardMembershipTests
{
  private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

  [Fact]
  public void TreeMembers_CountsTheRootAndItsDescendants()
  {
    ProcessTreeGuard.ProcessSample[] sample =
    [
      new(10, 5, T0),
      new(11, 10, T0.AddSeconds(1)),
      new(12, 11, T0.AddSeconds(2)),
      new(13, 99, T0.AddSeconds(1)),
    ];

    HashSet<int> members = ProcessTreeGuard.TreeMembers(sample, rootId: 10, rootStartedAt: T0);

    Assert.Equal([10, 11, 12], [.. members.Order()]);
  }

  [Fact]
  public void TreeMembers_IgnoresAStaleChildThatPredatesItsRecordedParent()
  {
    ProcessTreeGuard.ProcessSample[] sample =
    [
      new(10, 5, T0),
      new(20, 10, T0.AddSeconds(-30)),
      new(21, 20, T0.AddSeconds(-29)),
    ];

    HashSet<int> members = ProcessTreeGuard.TreeMembers(sample, rootId: 10, rootStartedAt: T0);

    Assert.Equal([10], [.. members.Order()]);
  }

  [Fact]
  public void TreeMembers_StaleBranch_DoesNotHideALaterRealChild()
  {
    ProcessTreeGuard.ProcessSample[] sample =
    [
      new(10, 5, T0),
      new(20, 10, T0.AddSeconds(-30)),
      new(11, 10, T0.AddSeconds(1)),
      new(12, 11, T0.AddSeconds(2)),
    ];

    HashSet<int> members = ProcessTreeGuard.TreeMembers(sample, rootId: 10, rootStartedAt: T0);

    Assert.Equal([10, 11, 12], [.. members.Order()]);
  }

  [Fact]
  public void TreeMembers_RootIsAlwaysCounted_EvenWhenTheSampleOmitsIt()
  {
    ProcessTreeGuard.ProcessSample[] sample =
    [
      new(11, 10, T0.AddSeconds(1)),
    ];

    HashSet<int> members = ProcessTreeGuard.TreeMembers(sample, rootId: 10, rootStartedAt: T0);

    Assert.Equal([10, 11], [.. members.Order()]);
  }
}
