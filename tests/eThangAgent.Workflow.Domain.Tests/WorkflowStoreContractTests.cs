using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain.Tests;

/// <summary>The behaviours every <see cref="IWorkflowStore"/> implementation must hold, exercised
///     against the in-memory fake and again against the SQLite store in step 2.
///     <para>THE VERSION IS THE CONTRACT'S CENTRE. An edit increments it, a stale write is
///     refused and changes nothing, and a run keeps the version it started from - which is what
///     lets a runner notice an edit at its next node boundary and rebuild the graph from the new
///     document.</para></summary>
public class WorkflowStoreContractTests
{
  private const string Yaml = "kind: Workflow\nid: demo\nactions: []";

  private static readonly DateTimeOffset Now = new(2026, 12, 3, 20, 4, 36, TimeSpan.Zero);

  private static CancellationToken Ct => TestContext.Current.CancellationToken;

  private static WorkflowDefinition Draft(string name = "demo") =>
      WorkflowDefinition.New(name, Yaml, null, null, null, Now);

  /// <summary>The value of a result that must have succeeded, failing the test with the
  ///     domain's own message otherwise.</summary>
  private static T Ok<T>(Result<T> result)
  {
    Assert.True(result.IsSuccess, result.Error?.Message);
    return result.Value;
  }

  [Fact]
  public async Task Create_AssignsAnId_AndReturnsTheFirstVersion()
  {
    FakeWorkflowStore store = new();
    WorkflowDefinition created = Ok(await store.CreateAsync(Draft(), Ct));
    Assert.Equal(1, created.Id);
    Assert.Equal(1, created.Version);
  }

  [Fact]
  public async Task TwoEdits_ProduceTwoThenThree()
  {
    FakeWorkflowStore store = new();
    WorkflowDefinition created = Ok(await store.CreateAsync(Draft(), Ct));
    Assert.Equal(1, created.Version);

    WorkflowDefinition first = Ok(await store.UpdateAsync(
        created.WithScript("kind: Workflow\nid: one", Now.AddMinutes(1)), created.Version, Ct));
    Assert.Equal(2, first.Version);

    WorkflowDefinition second = Ok(await store.UpdateAsync(
        first.WithScript("kind: Workflow\nid: two", Now.AddMinutes(2)), first.Version, Ct));
    Assert.Equal(3, second.Version);
  }

  [Fact]
  public async Task AnUpdateWithAStaleVersion_Fails_AndChangesNothing()
  {
    FakeWorkflowStore store = new();
    WorkflowDefinition created = Ok(await store.CreateAsync(Draft(), Ct));
    _ = Ok(await store.UpdateAsync(created.WithName("two", Now.AddMinutes(1)), created.Version, Ct));

    Result<WorkflowDefinition> stale = await store.UpdateAsync(
        created.WithName("three", Now.AddMinutes(2)), created.Version, Ct);
    Assert.False(stale.IsSuccess);
    Assert.Equal("VersionConflict", stale.Error?.Code);

    WorkflowDefinition reread = Ok(await store.GetAsync(created.Id, Ct));
    Assert.Equal("two", reread.Name);
    Assert.Equal(2, reread.Version);
  }

  [Fact]
  public async Task ARunKeepsTheDefinitionVersionItStartedFrom_WhenTheDefinitionIsEdited()
  {
    FakeWorkflowStore store = new();
    WorkflowDefinition created = Ok(await store.CreateAsync(Draft(), Ct));
    WorkflowDefinition second = Ok(await store.UpdateAsync(
        created.WithScript("kind: Workflow\nid: v2", Now.AddMinutes(1)), created.Version, Ct));
    Assert.Equal(2, second.Version);

    WorkflowRun run = Ok(await store.CreateRunAsync(
        WorkflowRun.New(second.Id, second.Version, "session-1"), Ct));
    Assert.Equal(2, run.DefinitionVersion);

    WorkflowDefinition third = Ok(await store.UpdateAsync(
        second.WithScript("kind: Workflow\nid: v3", Now.AddMinutes(2)), second.Version, Ct));
    Assert.Equal(3, third.Version);

    WorkflowRun reread = Ok(await store.GetRunAsync(run.Id, Ct));
    Assert.Equal(2, reread.DefinitionVersion);
  }

  [Fact]
  public async Task ARunNamingNoWorkflow_IsRefused()
  {
    FakeWorkflowStore store = new();
    Result<WorkflowRun> refused = await store.CreateRunAsync(WorkflowRun.New(999, 1, null), Ct);
    Assert.False(refused.IsSuccess);
    Assert.Equal("WorkflowNotFound", refused.Error?.Code);
  }

  [Fact]
  public async Task AnUnknownDefinition_IsReportedAsWorkflowNotFound()
  {
    FakeWorkflowStore store = new();
    Result<WorkflowDefinition> missing = await store.GetAsync(7, Ct);
    Assert.False(missing.IsSuccess);
    Assert.Equal("WorkflowNotFound", missing.Error?.Code);
  }

  [Fact]
  public async Task AnUnknownRun_IsReportedAsRunNotFound()
  {
    FakeWorkflowStore store = new();
    Result<WorkflowRun> missing = await store.GetRunAsync(7, Ct);
    Assert.False(missing.IsSuccess);
    Assert.Equal("RunNotFound", missing.Error?.Code);
  }

  [Fact]
  public async Task ACorruptRow_IsReported_AndDoesNotBlankTheCatalog()
  {
    FakeWorkflowStore store = new();
    _ = Ok(await store.CreateAsync(Draft("healthy"), Ct));
    store.AddCorruptRow(2, "script column is not text");

    WorkflowCatalog catalog = Ok(await store.ListAsync(null, Ct));
    WorkflowDefinition only = Assert.Single(catalog.Workflows);
    Assert.Equal("healthy", only.Name);
    CorruptWorkflowRow corrupt = Assert.Single(catalog.Corrupt);
    Assert.Equal(2, corrupt.WorkflowId);
  }

  [Fact]
  public async Task ListingByStatus_KeepsOnlyWorkflowsWhoseNewestRunHasIt()
  {
    FakeWorkflowStore store = new();
    WorkflowDefinition running = Ok(await store.CreateAsync(Draft("running"), Ct));
    WorkflowDefinition idle = Ok(await store.CreateAsync(Draft("idle"), Ct));
    WorkflowRun run = Ok(await store.CreateRunAsync(WorkflowRun.New(running.Id, 1, null), Ct));
    _ = Ok(await store.UpdateRunAsync(run.Start(Now), Ct));

    WorkflowCatalog catalog = Ok(await store.ListAsync(WorkflowRunStatus.Running, Ct));
    WorkflowDefinition only = Assert.Single(catalog.Workflows);
    Assert.Equal(running.Id, only.Id);
    Assert.NotEqual(idle.Id, only.Id);
  }

  [Fact]
  public async Task Runs_AreListedNewestFirst()
  {
    FakeWorkflowStore store = new();
    WorkflowDefinition workflow = Ok(await store.CreateAsync(Draft(), Ct));
    WorkflowRun first = Ok(await store.CreateRunAsync(WorkflowRun.New(workflow.Id, 1, null), Ct));
    WorkflowRun second = Ok(await store.CreateRunAsync(WorkflowRun.New(workflow.Id, 1, null), Ct));

    IReadOnlyList<WorkflowRun> runs = Ok(await store.ListRunsAsync(workflow.Id, Ct));
    Assert.Equal([second.Id, first.Id], [.. runs.Select(run => run.Id)]);
  }

  [Fact]
  public async Task AnUnknownWorkflowHasNoRuns_AndThatIsNotAFailure()
  {
    FakeWorkflowStore store = new();
    IReadOnlyList<WorkflowRun> runs = Ok(await store.ListRunsAsync(999, Ct));
    Assert.Empty(runs);
  }

  [Fact]
  public async Task RecordNode_ReplacesTheStateForTheSameActionId()
  {
    FakeWorkflowStore store = new();
    WorkflowDefinition workflow = Ok(await store.CreateAsync(Draft(), Ct));
    WorkflowRun run = Ok(await store.CreateRunAsync(WorkflowRun.New(workflow.Id, 1, null), Ct));

    _ = Ok(await store.RecordNodeAsync(run.Id,
        WorkflowNodeState.Checked("write", WorkflowNodeStatus.Running, Now, null, null), Ct));
    _ = Ok(await store.RecordNodeAsync(run.Id,
        WorkflowNodeState.Checked("write", WorkflowNodeStatus.Succeeded, Now, Now, "done"), Ct));

    IReadOnlyList<WorkflowNodeState> states = Ok(await store.ListNodeStatesAsync(run.Id, Ct));
    WorkflowNodeState state = Assert.Single(states);
    Assert.Equal(WorkflowNodeStatus.Succeeded, state.Status);
  }

  [Fact]
  public async Task RecordNode_OnAnUnknownRun_IsRefused()
  {
    FakeWorkflowStore store = new();
    Result<WorkflowNodeState> refused = await store.RecordNodeAsync(999,
        WorkflowNodeState.Unreached("a"), Ct);
    Assert.False(refused.IsSuccess);
    Assert.Equal("RunNotFound", refused.Error?.Code);
  }

  [Fact]
  public async Task Delete_RemovesTheDefinitionAndItsRuns()
  {
    FakeWorkflowStore store = new();
    WorkflowDefinition workflow = Ok(await store.CreateAsync(Draft(), Ct));
    _ = Ok(await store.CreateRunAsync(WorkflowRun.New(workflow.Id, 1, null), Ct));
    Assert.Equal(1, store.RunCount);

    _ = Ok(await store.DeleteAsync(workflow.Id, Ct));
    Assert.Equal(0, store.WorkflowCount);
    Assert.Equal(0, store.RunCount);
  }

  [Fact]
  public async Task Delete_OnAnUnknownDefinition_IsRefused()
  {
    FakeWorkflowStore store = new();
    Result<bool> refused = await store.DeleteAsync(999, Ct);
    Assert.False(refused.IsSuccess);
    Assert.Equal("WorkflowNotFound", refused.Error?.Code);
  }
}
