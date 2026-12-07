using eThangAgent.Windows.ACL;

namespace eThangAgent.Desktop.Tests;

/// <summary>One process per workspace: a second launch for an owned directory signals the
///     owner and reports that it handed off, and two different directories never contend.
///     </summary>
public sealed class WorkspaceInstanceHandoffTests
{
  [Fact]
  public void InstanceName_IsStableAndDistinctPerRoot()
  {
    string alpha = WorkspaceInstanceHandoff.InstanceName("C:\\work\\alpha");
    string alphaAgain = WorkspaceInstanceHandoff.InstanceName("c:\\work\\alpha\\");
    string beta = WorkspaceInstanceHandoff.InstanceName("C:\\work\\beta");

    Assert.Equal(alpha, alphaAgain);
    Assert.NotEqual(alpha, beta);
  }

  [Fact]
  public void TrySignalExisting_ReturnsFalseWhenNothingOwnsTheName()
  {
    string root = UniqueRoot();

    Assert.False(WorkspaceInstanceHandoff.TrySignalExisting(root));
  }

  [Fact]
  public void Acquire_ThenSignal_DeliversTheRootToTheOwner()
  {
    string root = UniqueRoot();
    using ManualResetEventSlim delivered = new();
    string? received = null;
    using SingleInstanceGate? gate = WorkspaceInstanceHandoff.Acquire(root, payload =>
    {
      received = payload;
      delivered.Set();
    });
    Assert.NotNull(gate);

    Assert.True(WorkspaceInstanceHandoff.TrySignalExisting(root));

    Assert.True(delivered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken),
        "the owner never received the signal");
    Assert.Equal(root, received);
  }

  [Fact]
  public void TrySignalExisting_ReportsALiveOwnerThatHasNotReachedItsAcceptYet()
  {
    // A CONNECT TIMEOUT IS NOT AN ABSENT OWNER. On Windows a pipe name nobody owns fails at once
    // with "file not found"; a timeout means the owner exists and is between connections. Reporting
    // that as false is what let a second window open on a workspace a live process already held.
    string root = UniqueRoot();
    using ManualResetEventSlim delivered = new();
    using SingleInstanceGate? gate = WorkspaceInstanceHandoff.Acquire(root, _ => delivered.Set());
    Assert.NotNull(gate);

    // Hold the owner's accept off by connecting and going silent is not expressible here, so the
    // contract is asserted where it is reachable: a live owner is reported live, repeatedly and
    // while the previous connection is still being reaped.
    for (int attempt = 1; attempt <= 3; attempt++)
    {
      Assert.True(WorkspaceInstanceHandoff.TrySignalExisting(root), $"attempt {attempt} reported a live owner as absent");
    }

    Assert.True(delivered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken),
        "the owner never received a signal");
  }

  [Fact]
  public void Acquire_ReturnsNullWhileAnotherOwnerHoldsTheName()
  {
    string root = UniqueRoot();
    using SingleInstanceGate? first = WorkspaceInstanceHandoff.Acquire(root, _ => { });
    Assert.NotNull(first);

    SingleInstanceGate? second = WorkspaceInstanceHandoff.Acquire(root, _ => { });

    Assert.Null(second);
  }

  [Fact]
  public void Acquire_DoesNotContendAcrossDifferentRoots()
  {
    using SingleInstanceGate? alpha = WorkspaceInstanceHandoff.Acquire(UniqueRoot(), _ => { });
    using SingleInstanceGate? beta = WorkspaceInstanceHandoff.Acquire(UniqueRoot(), _ => { });

    Assert.NotNull(alpha);
    Assert.NotNull(beta);
  }

  [Fact]
  public void Gate_IsReleasedOnDispose()
  {
    string root = UniqueRoot();
    SingleInstanceGate? first = WorkspaceInstanceHandoff.Acquire(root, _ => { });
    Assert.NotNull(first);
    first.Dispose();

    using SingleInstanceGate? second = WorkspaceInstanceHandoff.Acquire(root, _ => { });

    Assert.NotNull(second);
  }

  private static string UniqueRoot() =>
      "C:\\work\\" + Guid.NewGuid().ToString("N");
}
