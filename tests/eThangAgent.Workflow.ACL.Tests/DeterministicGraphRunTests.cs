using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.TestSupport;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Workflow.ACL.Tests;

/// <summary>A graph of deterministic nodes runs on the real runtime, checkpoints at every superstep,
///     and resumes from a checkpoint without re-running the nodes before it.
///     <para>EVERY CASE USES THE REAL STORE, THE REAL CHECKPOINT STORE AND THE REAL RUNTIME. The
///     only fake is the agent provider, which refuses invocation because no case here has an agent
///     node - so a case that reached one would fail loudly rather than quietly pass.</para></summary>
public sealed class DeterministicGraphRunTests : IDisposable
{
  private const string Workspace = "C:\\ws\\alpha";

  private const string TwoActions = """
      kind: Workflow
      name: probe
      beginDialog:
        kind: OnConversationStart
        id: main
        actions:
          - kind: SetVariable
            id: set_one
            variable: Topic.greeting
            value: hello from the workflow
          - kind: SendActivity
            id: say_it
            activity: "{Topic.greeting}"
      """;

  private readonly string _dbPath = TemplateDatabase.Copy();
  private readonly AppDatabase _database;
  private readonly SqliteWorkflowStore _store;

  public DeterministicGraphRunTests()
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

  private static T Must<T>(Result<T> result)
  {
    Assert.True(result.IsSuccess, result.Error?.Message ?? "expected success");
    return result.Value;
  }

  private async Task<int> SeedRunAsync(string yaml)
  {
    WorkflowDefinition definition = Must(await _store.CreateAsync(
        WorkflowDefinition.New("probe", yaml, null, null, null, DateTimeOffset.UtcNow),
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    WorkflowRun run = Must(await _store.CreateRunAsync(
        WorkflowRun.New(definition.Id, definition.Version, null),
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    return run.Id;
  }

  private DeclarativeWorkflowGraphRunner Runner() =>
      new(_store, new DeclarativeWorkflowYamlValidator(), new SqliteWorkflowCheckpointStore(_database));

  /// <summary>A runner whose validator certifies every document, so a case can reach the runtime
  ///     with a document the real validator would refuse.
  ///     <para>THE VALIDATOR IS THE ONE STUB, and only where the case is about what the RUNTIME
  ///     does with a document that got past validation: a node that throws is reported as an
  ///     event and the graph then ends normally, so the run's own status is the only thing that
  ///     distinguishes a failure from a success.</para></summary>
  private DeclarativeWorkflowGraphRunner PermissiveRunner() =>
      new(_store, new PermissiveValidator(), new SqliteWorkflowCheckpointStore(_database));

  /// <summary>Certifies any document, which is what lets a case hand the runtime a document the
  ///     real validator refuses.</summary>
  private sealed class PermissiveValidator : IWorkflowYamlValidator
  {
    public Result<WorkflowValidationReport> Validate(string yaml) =>
        Result.Success(WorkflowValidationReport.Valid(new WorkflowShape("probe",
            [new WorkflowNode("set_one", "SetVariable", 1, string.Empty, true)])));
  }

  [Fact]
  public async Task Start_RunsToCompletion_AndReportsTheRunStartedAndCompleted()
  {
    int runId = await SeedRunAsync(TwoActions);
    using DeclarativeWorkflowGraphRunner runner = Runner();
    List<WorkflowGraphEvent> facts = [];

    CancellationToken ct = TestContext.Current.CancellationToken;
    Task collect = Task.Run(async () =>
    {
      await foreach (WorkflowGraphEvent fact in runner.EventsAsync(runId, ct).ConfigureAwait(false))
      {
        facts.Add(fact);
      }
    }, ct);

    Result<bool> started = await runner.StartAsync(runId, ct);
    Assert.True(started.IsSuccess, started.Error?.Message ?? "expected the run to start");
    await collect.WaitAsync(TestCeiling.Value, ct).ConfigureAwait(true);

    Assert.Contains(facts, fact => fact.Kind == WorkflowGraphEventKind.RunStarted);
    Assert.Contains(facts, fact => fact.Kind == WorkflowGraphEventKind.RunCompleted);
    Assert.Contains(facts, fact => fact.Kind == WorkflowGraphEventKind.Checkpointed);
    // EVERY NODE SUCCEEDED, which is what makes RunCompleted mean the document ran rather than
    // that the graph stopped. Measured: a node that throws is reported as a failed executor and
    // the graph then ends normally, so a run can report completion having done nothing.
    Assert.DoesNotContain(facts, fact => fact.Kind == WorkflowGraphEventKind.NodeFailed);
    WorkflowRun settled = Must(await _store.GetRunAsync(runId, ct).ConfigureAwait(true));
    Assert.Equal(WorkflowRunStatus.Completed, settled.Status);
    Assert.All(settled.Nodes, node => Assert.NotEqual(WorkflowNodeStatus.Failed, node.Status));
  }

  /// <summary>A run whose node failed is FAILED, never Completed.
  ///     <para>THE RUNTIME DOES NOT SAY SO. A throwing executor is reported as an event and the
  ///     graph then ends normally, so the end of the stream is the same signal a successful run
  ///     gives. The record is what distinguishes them, and a caller told 'Completed' over a failed
  ///     node has no way to find out.
  ///     </para></summary>
  [Fact]
  public async Task Start_SettlesTheRunFailed_WhenANodeFailed()
  {
    // A bare variable name is a property, not a variable, so the assignment throws when it runs -
    // the exact document the validator now refuses, stored directly so the runner is what is
    // under test here.
    const string BadAssignment = """
        kind: Workflow
        name: probe
        beginDialog:
          kind: OnConversationStart
          id: main
          actions:
            - kind: SetVariable
              id: set_one
              variable: greeting
              value: hello
        """;
    int runId = await SeedRunAsync(BadAssignment);
    using DeclarativeWorkflowGraphRunner runner = PermissiveRunner();
    CancellationToken ct = TestContext.Current.CancellationToken;
    List<WorkflowGraphEvent> facts = [];
    Task collect = Task.Run(async () =>
    {
      await foreach (WorkflowGraphEvent fact in runner.EventsAsync(runId, ct).ConfigureAwait(false))
      {
        facts.Add(fact);
      }
    }, ct);

    _ = Must(await runner.StartAsync(runId, ct));
    await collect.WaitAsync(TestCeiling.Value, ct).ConfigureAwait(true);

    Assert.Contains(facts, fact => fact.Kind == WorkflowGraphEventKind.NodeFailed);
    Assert.DoesNotContain(facts, fact => fact.Kind == WorkflowGraphEventKind.RunCompleted);
    WorkflowRun settled = Must(await _store.GetRunAsync(runId, ct).ConfigureAwait(true));
    Assert.Equal(WorkflowRunStatus.Failed, settled.Status);
  }

  [Fact]
  public async Task Start_CheckpointsTheRun_SoItsIndexIsNotEmpty()
  {
    int runId = await SeedRunAsync(TwoActions);
    using DeclarativeWorkflowGraphRunner runner = Runner();
    CancellationToken ct = TestContext.Current.CancellationToken;
    List<WorkflowGraphEvent> facts = [];
    Task collect = Task.Run(async () =>
    {
      await foreach (WorkflowGraphEvent fact in runner.EventsAsync(runId, ct).ConfigureAwait(false))
      {
        facts.Add(fact);
      }
    }, ct);

    _ = Must(await runner.StartAsync(runId, ct));
    await collect.WaitAsync(TestCeiling.Value, ct).ConfigureAwait(true);

    string? checkpoint = facts
        .Where(fact => fact.Kind == WorkflowGraphEventKind.Checkpointed)
        .Select(fact => fact.Detail)
        .LastOrDefault(detail => !string.IsNullOrWhiteSpace(detail));
    Assert.False(string.IsNullOrWhiteSpace(checkpoint), "a completed run commits at least one checkpoint");

    SqliteWorkflowCheckpointStore checkpoints = new(_database);
    List<Microsoft.Agents.AI.Workflows.CheckpointInfo> index =
        [.. await checkpoints.RetrieveIndexAsync(runId.ToString(System.Globalization.CultureInfo.InvariantCulture))];
    Assert.NotEmpty(index);
  }

  /// <summary>A document whose actions sit at its root declares work the runtime never executes.
  ///     Measured: it builds one executor and runs nothing, reporting no error - so a run started
  ///     from it would advance to completion having done nothing at all.</summary>
  [Fact]
  public async Task Start_RefusesADocumentWhoseActionsNeverRun()
  {
    const string Orphaned = """
        kind: Workflow
        name: probe
        actions:
          - kind: SetVariable
            id: orphan
            variable: Topic.greeting
            value: hello
        """;
    int runId = await SeedRunAsync(Orphaned);
    using DeclarativeWorkflowGraphRunner runner = Runner();

    Result<bool> started = await runner.StartAsync(runId, TestContext.Current.CancellationToken);

    Assert.False(started.IsSuccess);
    Assert.Equal("InvalidWorkflowYaml", started.Error.Code);
    Assert.Contains("beginDialog", started.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Start_RefusesADocumentThatIsNotAWorkflow()
  {
    int runId = await SeedRunAsync("kind: Dialog\nname: nope\n");
    using DeclarativeWorkflowGraphRunner runner = Runner();

    Result<bool> started = await runner.StartAsync(runId, TestContext.Current.CancellationToken);

    Assert.False(started.IsSuccess);
    Assert.Equal("InvalidWorkflowYaml", started.Error.Code);
  }

  [Fact]
  public async Task Start_RefusesARunThatAlreadyStarted()
  {
    int runId = await SeedRunAsync(TwoActions);
    using DeclarativeWorkflowGraphRunner runner = Runner();
    CancellationToken ct = TestContext.Current.CancellationToken;

    _ = Must(await runner.StartAsync(runId, ct));
    Result<bool> again = await runner.StartAsync(runId, ct);

    Assert.False(again.IsSuccess);
    Assert.Equal("InvalidTransition", again.Error.Code);
  }

  [Fact]
  public async Task Start_OfAnUnknownRun_FailsRunNotFound()
  {
    using DeclarativeWorkflowGraphRunner runner = Runner();

    Result<bool> started = await runner.StartAsync(9999, TestContext.Current.CancellationToken);

    Assert.False(started.IsSuccess);
    Assert.Equal("RunNotFound", started.Error.Code);
  }

  [Fact]
  public async Task Resume_FromACheckpoint_ContinuesTheRun()
  {
    int runId = await SeedRunAsync(TwoActions);
    using DeclarativeWorkflowGraphRunner runner = Runner();
    CancellationToken ct = TestContext.Current.CancellationToken;
    List<WorkflowGraphEvent> facts = [];
    Task collect = Task.Run(async () =>
    {
      await foreach (WorkflowGraphEvent fact in runner.EventsAsync(runId, ct).ConfigureAwait(false))
      {
        facts.Add(fact);
      }
    }, ct);

    _ = Must(await runner.StartAsync(runId, ct));
    await collect.WaitAsync(TestCeiling.Value, ct).ConfigureAwait(true);

    string checkpoint = facts
        .Where(fact => fact.Kind == WorkflowGraphEventKind.Checkpointed)
        .Select(fact => fact.Detail!)
        .Last(detail => !string.IsNullOrWhiteSpace(detail));

    // A COMPLETED RUN IS TERMINAL, so the state a resume starts from is the one an interruption
    // leaves: Paused, holding the checkpoint the last superstep committed.
    WorkflowRun run = Must(await _store.GetRunAsync(runId, ct));
    Assert.Equal(WorkflowRunStatus.Completed, run.Status);
    _ = Must(await _store.UpdateRunAsync(
        new WorkflowRun(run.Id, run.WorkflowId, run.DefinitionVersion, WorkflowRunStatus.Paused,
            run.StartedAt, null, checkpoint, run.SessionId, run.Nodes), ct));

    Result<bool> resumed = await runner.ResumeAsync(runId, ct);

    Assert.True(resumed.IsSuccess, resumed.Error?.Message ?? "expected the resume to be accepted");
  }

  [Fact]
  public async Task Resume_WithoutACheckpoint_IsRefused()
  {
    int runId = await SeedRunAsync(TwoActions);
    using DeclarativeWorkflowGraphRunner runner = Runner();
    CancellationToken ct = TestContext.Current.CancellationToken;
    WorkflowRun run = Must(await _store.GetRunAsync(runId, ct));
    _ = Must(await _store.UpdateRunAsync(
        run.SetStatus(WorkflowRunStatus.Paused, DateTimeOffset.UtcNow), ct));

    Result<bool> resumed = await runner.ResumeAsync(runId, ct);

    Assert.False(resumed.IsSuccess);
    Assert.Equal("InvalidTransition", resumed.Error.Code);
  }

  /// <summary>A run reports completed ONCE, and only after its last node settled.
  ///     <para>MEASURED BEFORE THE FIX: a document with one activity node published three
  ///     completion facts, two of them before the node that produced them had finished. Every
  ///     activity node yields a graph output, and the mapper read each output as the run
  ///     completing - so a reader told 'completed' was looking at a run still in flight.
  ///     </para></summary>
  [Fact]
  public async Task Start_ReportsTheRunCompletedOnce_AfterTheLastNodeSettled()
  {
    int runId = await SeedRunAsync(TwoActions);
    using DeclarativeWorkflowGraphRunner runner = Runner();
    CancellationToken ct = TestContext.Current.CancellationToken;
    List<WorkflowGraphEvent> facts = [];
    Task collect = Task.Run(async () =>
    {
      await foreach (WorkflowGraphEvent fact in runner.EventsAsync(runId, ct).ConfigureAwait(false))
      {
        facts.Add(fact);
      }
    }, ct);

    _ = Must(await runner.StartAsync(runId, ct));
    await collect.WaitAsync(TestCeiling.Value, ct).ConfigureAwait(true);

    _ = Assert.Single(facts, fact => fact.Kind == WorkflowGraphEventKind.RunCompleted);
    int completedAt = facts.FindIndex(fact => fact.Kind == WorkflowGraphEventKind.RunCompleted);
    int lastNode = facts.FindLastIndex(fact => fact.Kind == WorkflowGraphEventKind.NodeSucceeded);
    Assert.True(lastNode < completedAt,
        "the run must not report completion before its last node settled");
  }

  /// <summary>An activity's text is a TEMPLATE, and its expression form is a brace.
  ///     <para>MEASURED: '<c>=Topic.greeting</c>' is sent verbatim as the literal text, and
  ///     '<c>{Topic.greeting}</c>' is evaluated to the variable's value. The two forms look like
  ///     the same idea and only one of them works, so the value a document actually sends is
  ///     pinned here rather than left to a reader's guess.</para></summary>
  [Fact]
  public async Task Start_EvaluatesAnActivityTemplate_AndRecordsWhatItSaid()
  {
    const string Speaks = """
        kind: Workflow
        name: probe
        beginDialog:
          kind: OnConversationStart
          id: main
          actions:
            - kind: SetVariable
              id: set_one
              variable: Topic.greeting
              value: hello from the workflow
            - kind: SendActivity
              id: say_it
              activity: "{Topic.greeting}"
        """;
    int runId = await SeedRunAsync(Speaks);
    using DeclarativeWorkflowGraphRunner runner = Runner();
    CancellationToken ct = TestContext.Current.CancellationToken;
    List<WorkflowGraphEvent> facts = [];
    Task collect = Task.Run(async () =>
    {
      await foreach (WorkflowGraphEvent fact in runner.EventsAsync(runId, ct).ConfigureAwait(false))
      {
        facts.Add(fact);
      }
    }, ct);

    _ = Must(await runner.StartAsync(runId, ct));
    await collect.WaitAsync(TestCeiling.Value, ct).ConfigureAwait(true);

    WorkflowGraphEvent spoke = Assert.Single(facts,
        fact => fact.Kind == WorkflowGraphEventKind.NodeSpoke);
    Assert.Equal("say_it", spoke.ActionId);
    Assert.Equal("hello from the workflow", spoke.Detail);
    // THE SETTLE FACT CARRIES WHAT THE NODE SAID, which is what the publisher writes into the
    // node's record: a detail written while the node was still running would be replaced by the
    // settle that followed it.
    WorkflowGraphEvent settled = Assert.Single(facts,
        fact => fact.Kind == WorkflowGraphEventKind.NodeSucceeded && fact.ActionId == "say_it");
    Assert.Equal("hello from the workflow", settled.Detail);
  }
}
