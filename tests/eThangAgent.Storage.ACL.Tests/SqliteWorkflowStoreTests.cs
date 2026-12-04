using System.Text.Json;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.WorkflowDomain;
using Microsoft.Agents.AI.Workflows;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>The workflow store and the runtime's checkpoint store, against a real SQLite file.
///     <para>Every case asserts a fact a caller depends on: the CAS refusal, the workspace
///     boundary, the node record that replaces rather than appends, and the checkpoint index
///     order the runtime's own manager reads its latest from.</para></summary>
public sealed class SqliteWorkflowStoreTests : IDisposable
{
  private const string Workspace = "C:\\ws\\alpha";
  private const string OtherWorkspace = "C:\\ws\\beta";
  private const string Yaml = "kind: Workflow\ninputs: []\nactions: []\n";

  private readonly string _dbPath = TemplateDatabase.Copy();
  private readonly AppDatabase _database;
  private readonly SqliteWorkflowStore _store;

  public SqliteWorkflowStoreTests()
  {
    _database = new AppDatabase(_dbPath);
    _store = new SqliteWorkflowStore(_database, Workspace);
  }

  public void Dispose()
  {
    GC.SuppressFinalize(this);
    // Named decision (CA1031): temp-db cleanup is best effort.
#pragma warning disable CA1031, S108 // Do not catch general exception types
    try
    {
      File.Delete(_dbPath);
    }
    catch
    {
    }
#pragma warning restore CA1031, S108
  }

  private static WorkflowDefinition Draft(string name = "deliver", int? concurrency = null,
      string? evidence = null) =>
      WorkflowDefinition.New(name, Yaml, "a workflow", concurrency, evidence, DateTimeOffset.UtcNow);

  private static T Must<T>(Result<T> result)
  {
    Assert.True(result.IsSuccess, result.Error?.Message ?? "expected success");
    return result.Value;
  }

  [Fact]
  public async Task Create_AssignsAnId_AtTheFirstVersion()
  {
    WorkflowDefinition created = Must(await _store.CreateAsync(Draft(),
        TestContext.Current.CancellationToken));

    Assert.True(created.Id > 0);
    Assert.Equal(WorkflowDefinition.FirstVersion, created.Version);
    WorkflowDefinition back = Must(await _store.GetAsync(created.Id,
        TestContext.Current.CancellationToken));
    Assert.Equal("deliver", back.Name);
    Assert.Equal(Yaml, back.Script);
    Assert.Equal(WorkflowDefinition.DefaultMaxConcurrency, back.MaxConcurrency);
  }

  [Fact]
  public async Task Create_RoundTripsConcurrencyAndEvidence()
  {
    string evidence = JsonSerializer.Serialize(new { node = "build" });
    WorkflowDefinition created = Must(await _store.CreateAsync(
        Draft(concurrency: 3, evidence: evidence),
        TestContext.Current.CancellationToken));

    WorkflowDefinition back = Must(await _store.GetAsync(created.Id,
        TestContext.Current.CancellationToken));
    Assert.Equal(3, back.MaxConcurrency);
    Assert.Equal(evidence, back.EvidenceJson);
  }

  [Fact]
  public async Task Get_UnknownId_FailsWorkflowNotFound()
  {
    Result<WorkflowDefinition> missing = await _store.GetAsync(99,
        TestContext.Current.CancellationToken);

    Assert.False(missing.IsSuccess);
    Assert.Equal("WorkflowNotFound", missing.Error.Code);
  }

  [Fact]
  public async Task Update_BumpsTheVersion_AndPersistsTheDocument()
  {
    WorkflowDefinition created = Must(await _store.CreateAsync(Draft(),
        TestContext.Current.CancellationToken));
    string edited = "kind: Workflow\ninputs: []\nactions: []\n# edited\n";

    WorkflowDefinition saved = Must(await _store.UpdateAsync(created.WithScript(edited,
        DateTimeOffset.UtcNow), created.Version, TestContext.Current.CancellationToken));

    Assert.Equal(2, saved.Version);
    WorkflowDefinition back = Must(await _store.GetAsync(created.Id,
        TestContext.Current.CancellationToken));
    Assert.Equal(2, back.Version);
    Assert.Equal(edited, back.Script);
  }

  [Fact]
  public async Task Update_WithAStaleVersion_FailsVersionConflict_AndChangesNothing()
  {
    WorkflowDefinition created = Must(await _store.CreateAsync(Draft(),
        TestContext.Current.CancellationToken));
    _ = Must(await _store.UpdateAsync(created.WithName("first", DateTimeOffset.UtcNow),
        created.Version, TestContext.Current.CancellationToken));

    Result<WorkflowDefinition> stale = await _store.UpdateAsync(
        created.WithName("second", DateTimeOffset.UtcNow), created.Version,
        TestContext.Current.CancellationToken);

    Assert.False(stale.IsSuccess);
    Assert.Equal("VersionConflict", stale.Error.Code);
    WorkflowDefinition back = Must(await _store.GetAsync(created.Id,
        TestContext.Current.CancellationToken));
    Assert.Equal("first", back.Name);
    Assert.Equal(2, back.Version);
  }

  /// <summary>Two writers race one definition at the same version: the compare-and-swap is what
  ///     makes exactly one of them win, and the loser is told why rather than silently
  ///     overwriting.</summary>
  [Fact]
  public async Task ConcurrentUpdates_OnOneVersion_ExactlyOneSucceeds()
  {
    WorkflowDefinition created = Must(await _store.CreateAsync(Draft(),
        TestContext.Current.CancellationToken));
    _ = Must(await _store.UpdateAsync(created.WithName("v2", DateTimeOffset.UtcNow),
        created.Version, TestContext.Current.CancellationToken));
    WorkflowDefinition contested = Must(await _store.GetAsync(created.Id,
        TestContext.Current.CancellationToken));
    Assert.Equal(2, contested.Version);

    Task<Result<WorkflowDefinition>> left = _store.UpdateAsync(
        contested.WithName("left", DateTimeOffset.UtcNow), contested.Version,
        TestContext.Current.CancellationToken);
    Task<Result<WorkflowDefinition>> right = _store.UpdateAsync(
        contested.WithName("right", DateTimeOffset.UtcNow), contested.Version,
        TestContext.Current.CancellationToken);
    Result<WorkflowDefinition>[] results = await Task.WhenAll(left, right);

    Assert.Equal(1, results.Count(r => r.IsSuccess));
    Result<WorkflowDefinition> loser = Assert.Single(results, r => !r.IsSuccess);
    Assert.Equal("VersionConflict", loser.Error!.Code);
    WorkflowDefinition back = Must(await _store.GetAsync(created.Id,
        TestContext.Current.CancellationToken));
    Assert.Equal(3, back.Version);
  }

  [Fact]
  public async Task Isolation_SecondWorkspace_CannotSeeOrEditTheFirst()
  {
    WorkflowDefinition created = Must(await _store.CreateAsync(Draft(),
        TestContext.Current.CancellationToken));
    SqliteWorkflowStore other = new(_database, OtherWorkspace);

    Result<WorkflowDefinition> cross = await other.GetAsync(created.Id,
        TestContext.Current.CancellationToken);
    Result<WorkflowDefinition> crossEdit = await other.UpdateAsync(
        created.WithName("hijack", DateTimeOffset.UtcNow), created.Version,
        TestContext.Current.CancellationToken);

    Assert.Equal("WorkflowNotFound", cross.Error!.Code);
    Assert.Equal("WorkflowNotFound", crossEdit.Error!.Code);
  }

  [Fact]
  public async Task List_ReturnsThisWorkspacesDefinitions_InIdOrder()
  {
    _ = Must(await _store.CreateAsync(Draft("one"), TestContext.Current.CancellationToken));
    _ = Must(await _store.CreateAsync(Draft("two"), TestContext.Current.CancellationToken));
    _ = Must(await new SqliteWorkflowStore(_database, OtherWorkspace).CreateAsync(
        Draft("elsewhere"), TestContext.Current.CancellationToken));

    WorkflowCatalog catalog = Must(await _store.ListAsync(null,
        TestContext.Current.CancellationToken));

    Assert.Empty(catalog.Corrupt);
    Assert.Equal(["one", "two"], catalog.Workflows.Select(w => w.Name));
  }

  /// <summary>A row that cannot be materialized is REPORTED and skipped: one corrupt definition
  ///     must not blank the workspace's catalog.</summary>
  [Fact]
  public async Task List_ReportsACorruptRow_AndStillListsTheHealthyOnes()
  {
    WorkflowDefinition healthy = Must(await _store.CreateAsync(Draft("healthy"),
        TestContext.Current.CancellationToken));
    WorkflowDefinition broken = Must(await _store.CreateAsync(Draft("broken"),
        TestContext.Current.CancellationToken));
    Execute("UPDATE workflows SET max_concurrency = 0 WHERE id = "
        + broken.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) + ";");

    WorkflowCatalog catalog = Must(await _store.ListAsync(null,
        TestContext.Current.CancellationToken));

    Assert.Equal([healthy.Id], catalog.Workflows.Select(w => w.Id));
    CorruptWorkflowRow reported = Assert.Single(catalog.Corrupt);
    Assert.Equal(broken.Id, reported.WorkflowId);
    Assert.Contains("max_concurrency", reported.Reason, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Delete_RemovesTheDefinitionAndItsRuns()
  {
    WorkflowDefinition created = Must(await _store.CreateAsync(Draft(),
        TestContext.Current.CancellationToken));
    WorkflowRun run = Must(await _store.CreateRunAsync(
        WorkflowRun.New(created.Id, created.Version, "session-1"),
        TestContext.Current.CancellationToken));

    _ = Must(await _store.DeleteAsync(created.Id, TestContext.Current.CancellationToken));

    Assert.Equal("WorkflowNotFound", (await _store.GetAsync(created.Id,
        TestContext.Current.CancellationToken)).Error!.Code);
    Assert.Equal("RunNotFound", (await _store.GetRunAsync(run.Id,
        TestContext.Current.CancellationToken)).Error!.Code);
    Assert.Empty(Must(await _store.ListRunsAsync(created.Id,
        TestContext.Current.CancellationToken)));
  }

  [Fact]
  public async Task Delete_UnknownId_FailsWorkflowNotFound()
  {
    Result<bool> missing = await _store.DeleteAsync(404, TestContext.Current.CancellationToken);

    Assert.False(missing.IsSuccess);
    Assert.Equal("WorkflowNotFound", missing.Error.Code);
  }

  [Fact]
  public async Task CreateRun_RecordsTheFrozenDefinitionVersion()
  {
    WorkflowDefinition created = Must(await _store.CreateAsync(Draft(),
        TestContext.Current.CancellationToken));
    _ = Must(await _store.UpdateAsync(created.WithName("v2", DateTimeOffset.UtcNow),
        created.Version, TestContext.Current.CancellationToken));

    WorkflowRun run = Must(await _store.CreateRunAsync(
        WorkflowRun.New(created.Id, created.Version, "session-1"),
        TestContext.Current.CancellationToken));
    // The definition moves on; the run still reports the version it started from.
    _ = Must(await _store.UpdateAsync(created.WithName("v3", DateTimeOffset.UtcNow), 2,
        TestContext.Current.CancellationToken));

    WorkflowRun back = Must(await _store.GetRunAsync(run.Id,
        TestContext.Current.CancellationToken));
    Assert.Equal(created.Version, back.DefinitionVersion);
    Assert.Equal(WorkflowRunStatus.Pending, back.Status);
    Assert.Equal("session-1", back.SessionId);
  }

  /// <summary>A run whose definition does not exist in THIS workspace names nothing, so the
  ///     insert is refused rather than recorded.</summary>
  [Fact]
  public async Task CreateRun_WithAnUnknownWorkflow_IsRefused()
  {
    Result<WorkflowRun> orphan = await _store.CreateRunAsync(
        WorkflowRun.New(4242, WorkflowDefinition.FirstVersion, null),
        TestContext.Current.CancellationToken);

    Assert.False(orphan.IsSuccess);
    Assert.Equal("WorkflowNotFound", orphan.Error.Code);
  }

  [Fact]
  public async Task CreateRun_ForAnotherWorkspacesDefinition_IsRefused()
  {
    WorkflowDefinition elsewhere = Must(await new SqliteWorkflowStore(_database, OtherWorkspace)
        .CreateAsync(Draft(), TestContext.Current.CancellationToken));

    Result<WorkflowRun> cross = await _store.CreateRunAsync(
        WorkflowRun.New(elsewhere.Id, elsewhere.Version, null),
        TestContext.Current.CancellationToken);

    Assert.Equal("WorkflowNotFound", cross.Error!.Code);
  }

  [Fact]
  public async Task UpdateRun_RecordsStatusCheckpointAndSession()
  {
    WorkflowDefinition created = Must(await _store.CreateAsync(Draft(),
        TestContext.Current.CancellationToken));
    WorkflowRun run = Must(await _store.CreateRunAsync(
        WorkflowRun.New(created.Id, created.Version, null),
        TestContext.Current.CancellationToken));
    DateTimeOffset now = DateTimeOffset.UtcNow;

    WorkflowRun paused = Must(await _store.UpdateRunAsync(
        run.Start(now).WithCheckpoint("c1").WithSession("s9").SetStatus(WorkflowRunStatus.Paused, now),
        TestContext.Current.CancellationToken));

    WorkflowRun back = Must(await _store.GetRunAsync(paused.Id,
        TestContext.Current.CancellationToken));
    Assert.Equal(WorkflowRunStatus.Paused, back.Status);
    Assert.Equal("c1", back.CheckpointId);
    Assert.Equal("s9", back.SessionId);
    Assert.True(back.StartedAt is not null, "a started run records when it started");
    Assert.Null(back.EndedAt);
  }

  [Fact]
  public async Task UpdateRun_UnknownId_FailsRunNotFound()
  {
    Result<WorkflowRun> missing = await _store.UpdateRunAsync(
        new WorkflowRun(77, 1, 1, WorkflowRunStatus.Running, null, null, null, null, []),
        TestContext.Current.CancellationToken);

    Assert.False(missing.IsSuccess);
    Assert.Equal("RunNotFound", missing.Error.Code);
  }

  /// <summary>A node re-runs after an interruption, so its record REPLACES the previous attempt
  ///     rather than appending a second row for the same action id.</summary>
  [Fact]
  public async Task RecordNode_ReplacesThePreviousAttempt_ForTheSameActionId()
  {
    WorkflowDefinition created = Must(await _store.CreateAsync(Draft(),
        TestContext.Current.CancellationToken));
    WorkflowRun run = Must(await _store.CreateRunAsync(
        WorkflowRun.New(created.Id, created.Version, null),
        TestContext.Current.CancellationToken));
    DateTimeOffset now = DateTimeOffset.UtcNow;

    _ = Must(await _store.RecordNodeAsync(run.Id,
        WorkflowNodeState.Checked("build", WorkflowNodeStatus.Running, now, null, null),
        TestContext.Current.CancellationToken));
    _ = Must(await _store.RecordNodeAsync(run.Id,
        WorkflowNodeState.Checked("build", WorkflowNodeStatus.Failed, now, now, "compiler said no"),
        TestContext.Current.CancellationToken));
    _ = Must(await _store.RecordNodeAsync(run.Id,
        WorkflowNodeState.Checked("build", WorkflowNodeStatus.Succeeded, now, now, "green"),
        TestContext.Current.CancellationToken));

    IReadOnlyList<WorkflowNodeState> nodes = Must(await _store.ListNodeStatesAsync(run.Id,
        TestContext.Current.CancellationToken));
    WorkflowNodeState node = Assert.Single(nodes);
    Assert.Equal(WorkflowNodeStatus.Succeeded, node.Status);
    Assert.Equal("green", node.Detail);
  }

  [Fact]
  public async Task RecordNode_UnknownRun_FailsRunNotFound()
  {
    Result<WorkflowNodeState> missing = await _store.RecordNodeAsync(500,
        WorkflowNodeState.Unreached("build"), TestContext.Current.CancellationToken);

    Assert.False(missing.IsSuccess);
    Assert.Equal("RunNotFound", missing.Error.Code);
  }

  [Fact]
  public async Task ListNodeStates_OfAnUnknownRun_IsAnEmptyList()
  {
    IReadOnlyList<WorkflowNodeState> nodes = Must(await _store.ListNodeStatesAsync(500,
        TestContext.Current.CancellationToken));

    Assert.Empty(nodes);
  }

  [Fact]
  public async Task ListRuns_ReturnsNewestFirst_WithNodeStates()
  {
    WorkflowDefinition created = Must(await _store.CreateAsync(Draft(),
        TestContext.Current.CancellationToken));
    WorkflowRun first = Must(await _store.CreateRunAsync(
        WorkflowRun.New(created.Id, created.Version, null),
        TestContext.Current.CancellationToken));
    WorkflowRun second = Must(await _store.CreateRunAsync(
        WorkflowRun.New(created.Id, created.Version, null),
        TestContext.Current.CancellationToken));
    _ = Must(await _store.RecordNodeAsync(second.Id,
        WorkflowNodeState.Checked("build", WorkflowNodeStatus.Succeeded, DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow, "ok"),
        TestContext.Current.CancellationToken));

    IReadOnlyList<WorkflowRun> runs = Must(await _store.ListRunsAsync(created.Id,
        TestContext.Current.CancellationToken));

    Assert.Equal([second.Id, first.Id], runs.Select(r => r.Id));
    Assert.Equal("build", Assert.Single(runs[0].Nodes).ActionId);
    Assert.Empty(runs[1].Nodes);
  }

  [Fact]
  public async Task ListRuns_OfAnUnknownWorkflow_IsAnEmptyList()
  {
    IReadOnlyList<WorkflowRun> runs = Must(await _store.ListRunsAsync(999,
        TestContext.Current.CancellationToken));

    Assert.Empty(runs);
  }

  [Fact]
  public void Store_OfASecondSpelling_RefusesToConstruct()
  {
    ArgumentException refused = Assert.Throws<ArgumentException>(
        () => new SqliteWorkflowStore(_database, Workspace + "\\"));
    Assert.Contains(Workspace, refused.Message, StringComparison.Ordinal);
  }

  /// <summary>The index is OLDEST-COMMITTED FIRST, which the runtime's own manager depends on:
  ///     it takes the LAST element as the latest checkpoint, so a store that answers
  ///     newest-first resumes the wrong one.</summary>
  [Fact]
  public async Task CheckpointIndex_ReturnsOldestFirst()
  {
    WorkflowDefinition created = Must(await _store.CreateAsync(Draft(),
        TestContext.Current.CancellationToken));
    WorkflowRun run = Must(await _store.CreateRunAsync(
        WorkflowRun.New(created.Id, created.Version, null),
        TestContext.Current.CancellationToken));
    SqliteWorkflowCheckpointStore checkpoints = new(_database);
    string session = run.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    CheckpointInfo first = await checkpoints.CreateCheckpointAsync(session,
        JsonSerializer.SerializeToElement(new { step = 1 }));
    CheckpointInfo second = await checkpoints.CreateCheckpointAsync(session,
        JsonSerializer.SerializeToElement(new { step = 2 }), first);

    List<CheckpointInfo> index = [.. await checkpoints.RetrieveIndexAsync(session)];

    Assert.Equal([first.CheckpointId, second.CheckpointId], index.Select(c => c.CheckpointId));
    Assert.Equal(session, index[0].SessionId);
  }

  [Fact]
  public async Task Checkpoint_RoundTripsItsPayload()
  {
    WorkflowDefinition created = Must(await _store.CreateAsync(Draft(),
        TestContext.Current.CancellationToken));
    WorkflowRun run = Must(await _store.CreateRunAsync(
        WorkflowRun.New(created.Id, created.Version, null),
        TestContext.Current.CancellationToken));
    SqliteWorkflowCheckpointStore checkpoints = new(_database);
    string session = run.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    CheckpointInfo written = await checkpoints.CreateCheckpointAsync(session,
        JsonSerializer.SerializeToElement(new { step = 7, name = "build" }));
    JsonElement back = await checkpoints.RetrieveCheckpointAsync(session, written);

    Assert.Equal(7, back.GetProperty("step").GetInt32());
    Assert.Equal("build", back.GetProperty("name").GetString());
  }

  [Fact]
  public async Task CheckpointIndex_FiltersByParent()
  {
    WorkflowDefinition created = Must(await _store.CreateAsync(Draft(),
        TestContext.Current.CancellationToken));
    WorkflowRun run = Must(await _store.CreateRunAsync(
        WorkflowRun.New(created.Id, created.Version, null),
        TestContext.Current.CancellationToken));
    SqliteWorkflowCheckpointStore checkpoints = new(_database);
    string session = run.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    CheckpointInfo root = await checkpoints.CreateCheckpointAsync(session,
        JsonSerializer.SerializeToElement(new { step = 0 }));
    CheckpointInfo child = await checkpoints.CreateCheckpointAsync(session,
        JsonSerializer.SerializeToElement(new { step = 1 }), root);
    CheckpointInfo grandchild = await checkpoints.CreateCheckpointAsync(session,
        JsonSerializer.SerializeToElement(new { step = 2 }), child);

    List<CheckpointInfo> underRoot = [.. await checkpoints.RetrieveIndexAsync(session, root)];
    List<CheckpointInfo> underChild = [.. await checkpoints.RetrieveIndexAsync(session, child)];

    Assert.Equal([child.CheckpointId], underRoot.Select(c => c.CheckpointId));
    Assert.Equal(grandchild.CheckpointId, Assert.Single(underChild).CheckpointId);
  }

  [Fact]
  public async Task CheckpointIndex_OfARunWithNone_IsEmpty()
  {
    WorkflowDefinition created = Must(await _store.CreateAsync(Draft(),
        TestContext.Current.CancellationToken));
    WorkflowRun run = Must(await _store.CreateRunAsync(
        WorkflowRun.New(created.Id, created.Version, null),
        TestContext.Current.CancellationToken));
    SqliteWorkflowCheckpointStore checkpoints = new(_database);

    List<CheckpointInfo> index = [.. await checkpoints.RetrieveIndexAsync(
        run.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))];

    Assert.Empty(index);
  }

  [Fact]
  public async Task CheckpointSessionId_ThatIsNotARunId_IsRefusedByName()
  {
    SqliteWorkflowCheckpointStore checkpoints = new(_database);

    _ = await Assert.ThrowsAsync<ArgumentException>(
        () => checkpoints.RetrieveIndexAsync("not-a-run").AsTask());
  }

  private void Execute(string sql)
  {
    using Microsoft.Data.Sqlite.SqliteConnection connection = _database.Open();
    using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): every caller passes a literal declared in this file.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.ExecuteNonQuery();
  }
}
