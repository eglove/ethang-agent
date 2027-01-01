using eThangAgent.CapabilityDomain;
using eThangAgent.ToolDomain;

namespace eThangAgent.Roslyn.ACL.Tests;

// The engine hands its own earlier capture back to the snapshot seam as the previous
// evidence, so the seam confirms an unchanged tree from metadata instead of reading and
// hashing every file again on each exec.
public class ExecSnapshotReuseTests
{
  private sealed class RecordingSnapshotAccess : IWorkspaceSnapshotAccess
  {
    public List<(WorkspaceSnapshot Returned, WorkspaceSnapshot? Previous)> Calls { get; } = [];

    public Task<WorkspaceSnapshot> CaptureAsync(string workspaceRoot, CancellationToken ct = default) =>
        CaptureAsync(workspaceRoot, previous: null, ct);

    public Task<WorkspaceSnapshot> CaptureAsync(string workspaceRoot, WorkspaceSnapshot? previous,
        CancellationToken ct = default)
    {
      WorkspaceSnapshot snapshot = WorkspaceSnapshot.Create(workspaceRoot,
          new Dictionary<string, WorkspaceFileFingerprint>(StringComparer.OrdinalIgnoreCase));
      Calls.Add((snapshot, previous));
      return Task.FromResult(snapshot);
    }
  }

  private static CSharpScriptExecEngine Engine(Func<string> root, IWorkspaceSnapshotAccess snapshots) =>
      new(CapabilityRegistry.Create([]), workspaceRoot: root, snapshots: snapshots);

  [Fact]
  public async Task Execute_AfterSnapshot_ReusesTheBeforeSnapshot()
  {
    RecordingSnapshotAccess snapshots = new();
    CSharpScriptExecEngine engine = Engine(() => @"C:\ws", snapshots);

    _ = await engine.ExecuteAsync(new ExecProgram("return 1;"), TestContext.Current.CancellationToken);

    Assert.Equal(2, snapshots.Calls.Count);
    Assert.Null(snapshots.Calls[0].Previous);
    Assert.Same(snapshots.Calls[0].Returned, snapshots.Calls[1].Previous);
  }

  [Fact]
  public async Task Execute_SecondRun_ReusesThePreviousRunsLastSnapshot()
  {
    RecordingSnapshotAccess snapshots = new();
    CSharpScriptExecEngine engine = Engine(() => @"C:\ws", snapshots);

    _ = await engine.ExecuteAsync(new ExecProgram("return 1;"), TestContext.Current.CancellationToken);
    WorkspaceSnapshot lastOfFirstRun = snapshots.Calls[1].Returned;
    _ = await engine.ExecuteAsync(new ExecProgram("return 2;"), TestContext.Current.CancellationToken);

    Assert.Equal(4, snapshots.Calls.Count);
    Assert.Same(lastOfFirstRun, snapshots.Calls[2].Previous);
    Assert.Same(snapshots.Calls[2].Returned, snapshots.Calls[3].Previous);
  }

  [Fact]
  public async Task Execute_DifferentRoot_ReusesNothing()
  {
    RecordingSnapshotAccess snapshots = new();
    string root = @"C:\one";
    CSharpScriptExecEngine engine = Engine(() => root, snapshots);

    _ = await engine.ExecuteAsync(new ExecProgram("return 1;"), TestContext.Current.CancellationToken);
    root = @"C:\two";
    _ = await engine.ExecuteAsync(new ExecProgram("return 2;"), TestContext.Current.CancellationToken);

    Assert.Null(snapshots.Calls[2].Previous);
  }
}
