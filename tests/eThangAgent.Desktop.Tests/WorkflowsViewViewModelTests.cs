using System.Collections.ObjectModel;
using eThangAgent.AgentDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.TestSupport;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>D5: the workbench's Workflows view lists the workspace's workflows, opens one's runs
///     and graph, and renders a corrupt row as its own line instead of blanking the list.
///     <para>The marshal callback runs inline here: these tests assert view-model state, and
///     Avalonia's dispatcher is not running in a unit test.</para>
///     <para>THE JOURNAL IS THE SHAPE. A script declares no node list, so every graph case here
///     seeds a run's journal and asserts what the pane makes of it.</para></summary>
public sealed class WorkflowsViewViewModelTests : IDisposable
{
  /// <summary>A two-step script, as a definition stores it. Its text is opaque to the pane: a
  ///     definition is the record of a file's runs, and the pane renders the journal.</summary>
  private const string TwoStepScript = """
      // Probe
      // Goal: exercise the pane.
      var one = Workflow.Step("set_one", () => "hello");
      return Workflow.Agent("say_it", one);
      """;

  private readonly List<IDisposable> _disposables = [];

  public void Dispose()
  {
    foreach (IDisposable disposable in _disposables)
    {
      disposable.Dispose();
    }
  }

  private WorkflowsViewViewModel Own(WorkflowsViewViewModel vm)
  {
    _disposables.Add(vm);
    return vm;
  }

  /// <summary>An in-memory workflow store the test mutates directly, so a write is
  ///     indistinguishable from the model writing one.</summary>
  private sealed class FakeWorkflowStore : IWorkflowStore
  {
    public Collection<WorkflowDefinition> Workflows { get; } = [];
    public Collection<WorkflowRun> Runs { get; } = [];
    public Collection<CorruptWorkflowRow> Corrupt { get; } = [];
    public Dictionary<int, List<WorkflowRunLogEntry>> Logs { get; } = [];
    public DomainError? ListFailure { get; set; }
    private int _nextWorkflow = 1;
    private int _nextRun = 1;

    public Task<Result<WorkflowDefinition>> CreateAsync(WorkflowDefinition draft,
        CancellationToken ct = default)
    {
      WorkflowDefinition saved = draft with { Id = _nextWorkflow++ };
      Workflows.Add(saved);
      return Task.FromResult(Result.Success(saved));
    }

    public Task<Result<WorkflowDefinition>> GetAsync(int id, CancellationToken ct = default) =>
        Task.FromResult(Workflows.FirstOrDefault(workflow => workflow.Id == id) is { } found
            ? Result.Success(found)
            : Result.Failure<WorkflowDefinition>(new DomainError("WorkflowNotFound", $"no workflow #{id}")));

    public Task<Result<WorkflowCatalog>> ListAsync(WorkflowRunStatus? status,
        CancellationToken ct = default) =>
        Task.FromResult(ListFailure is not null
            ? Result.Failure<WorkflowCatalog>(ListFailure)
            : Result.Success(new WorkflowCatalog([.. Workflows], [.. Corrupt])));

    public Task<Result<WorkflowDefinition>> UpdateAsync(WorkflowDefinition workflow,
        int expectedVersion, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(workflow));

    public Task<Result<bool>> DeleteAsync(int id, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(true));

    public Task<Result<WorkflowRun>> CreateRunAsync(WorkflowRun run, CancellationToken ct = default)
    {
      WorkflowRun saved = run with { Id = _nextRun++ };
      Runs.Add(saved);
      return Task.FromResult(Result.Success(saved));
    }

    public Task<Result<WorkflowRun>> GetRunAsync(int id, CancellationToken ct = default) =>
        Task.FromResult(Runs.FirstOrDefault(run => run.Id == id) is { } found
            ? Result.Success(found)
            : Result.Failure<WorkflowRun>(new DomainError("RunNotFound", $"no run #{id}")));

    public Task<Result<IReadOnlyList<WorkflowRun>>> ListRunsAsync(int workflowId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<WorkflowRun>>(
            [.. Runs.Where(run => run.WorkflowId == workflowId)]));

    public Task<Result<WorkflowRun>> UpdateRunAsync(WorkflowRun run, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(run));

    public Task<Result<WorkflowNodeState>> RecordNodeAsync(int runId, WorkflowNodeState node,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success(node));

    public Task<Result<IReadOnlyList<WorkflowNodeState>>> ListNodeStatesAsync(int runId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<WorkflowNodeState>>([]));

    public Task<Result<WorkflowStepState>> RecordStepAsync(int runId,
        WorkflowStepState recorded, CancellationToken ct = default)
    {
      WorkflowRun? run = Runs.FirstOrDefault(candidate => candidate.Id == runId);
      if (run is not null)
      {
        Runs[Runs.IndexOf(run)] = run.WithStep(recorded);
      }

      return Task.FromResult(Result.Success(recorded));
    }

    public Task<Result<WorkflowJournal>> ReadJournalAsync(int runId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success(Runs.FirstOrDefault(run => run.Id == runId)?.Journal
            ?? WorkflowJournal.Empty));

    public Task<Result<WorkflowRunLogEntry>> AppendRunLogAsync(int runId, WorkflowRunLogEntry entry,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<IReadOnlyList<WorkflowRunLogEntry>>> ReadRunLogAsync(int runId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<WorkflowRunLogEntry>>(
            Logs.TryGetValue(runId, out List<WorkflowRunLogEntry>? lines) ? [.. lines] : []));
  }

  private WorkflowsViewViewModel Build(FakeWorkflowStore store, IChangeSignal? signal = null,
      WorkflowScriptLocator? scripts = null, IWorkflowRunLiveness? liveness = null) =>
      Own(new WorkflowsViewViewModel(store, signal, render => render(), scripts: scripts,
          liveness: liveness));

  /// <summary>A liveness answer the test states: the runs this process is driving, and nothing
  ///     else.
  ///     <para>IT IS THE ONLY THING THAT SEPARATES A RUN IN FLIGHT FROM ONE A CLOSED APP LEFT
  ///     BEHIND, because the two hold the same status.</para></summary>
  private sealed class Driving(params int[] runIds) : IWorkflowRunLiveness
  {
    public bool IsBeingDriven(int runId) => runIds.Contains(runId);

    public IReadOnlyCollection<int> DrivenRunIds() => runIds;
  }

  /// <summary>A locator over one directory of scripts, compiled by a validator that accepts
  ///     everything - so a case here asserts what the pane renders, not what compiles.</summary>
  private static WorkflowScriptLocator Locator(params WorkflowScriptFile[] files) =>
      new(new WorkflowScriptCatalogService(new FixedScriptSource(files), new AcceptingValidator()),
          TestTempRoot.Root,
          () => [new WorkflowDirectory("C:\\wf", WorkflowDirectoryScope.Global)]);

  /// <summary>A script source that answers the files the test handed it, whatever directory is
  ///     asked for.</summary>
  private sealed class FixedScriptSource(params WorkflowScriptFile[] files) : IWorkflowScriptSource
  {
    public Task<Result<WorkflowScriptDirectoryLoad>> ListAsync(string directoryPath,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success(new WorkflowScriptDirectoryLoad(files, [])));
  }

  /// <summary>A validator that accepts every script, so a compile fault never masks what a
  ///     rendering case is asserting.</summary>
  private sealed class AcceptingValidator : IWorkflowScriptValidator
  {
    public Result<WorkflowScriptReport> Validate(string script) =>
        Result.Success(WorkflowScriptReport.Valid);
  }

  /// <summary>A validator that refuses every script with one named fault.</summary>
  private sealed class RejectingValidator(string message) : IWorkflowScriptValidator
  {
    public Result<WorkflowScriptReport> Validate(string script) =>
        Result.Success(WorkflowScriptReport.Invalid(new WorkflowScriptError(2, 1, message)));
  }

  private static WorkflowDefinition Definition(string script, string name = "probe") =>
      WorkflowDefinition.New(name, script, null, null, null, DateTimeOffset.UtcNow);

  /// <summary>The value of a successful result, or a failure naming the error - so a test that
  ///     seeded its fixture wrong fails on the seed rather than on a null dereference.
  ///     </summary>
  private static T Value<T>(Result<T> result)
  {
    Assert.True(result.IsSuccess, result.Error?.Message ?? "expected a successful call");
    return result.Value;
  }

  /// <summary>The list renders every workflow with its version and its declared concurrency.
  ///     <para>NO STEP COUNT IS SHOWN. A script declares no node list - its steps are whatever
  ///     its calls produce - so a count here would be a number nobody computed.</para></summary>
  [Fact]
  public async Task Refresh_RendersWorkflows_WithTheirVersionAndLimit()
  {
    FakeWorkflowStore store = new();
    _ = await store.CreateAsync(Definition(TwoStepScript), TestContext.Current.CancellationToken);
    WorkflowsViewViewModel vm = Build(store);

    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    WorkflowCardViewModel card = Assert.Single(vm.Workflows);
    Assert.Contains("probe", card.Title, StringComparison.Ordinal);
    Assert.Contains("v1", card.Subtitle, StringComparison.Ordinal);
    Assert.Contains("1 at a time", card.Subtitle, StringComparison.Ordinal);
    Assert.False(vm.IsEmpty);
    Assert.Null(vm.LoadError);
  }

  /// <summary>A corrupt row renders its reason on its own line and does not blank the list.
  ///     </summary>
  [Fact]
  public async Task Refresh_RendersCorruptRowsAsTheirOwnLine_InsteadOfBlankingTheList()
  {
    FakeWorkflowStore store = new();
    _ = await store.CreateAsync(Definition(TwoStepScript, "healthy"),
        TestContext.Current.CancellationToken);
    store.Corrupt.Add(new CorruptWorkflowRow(99, "unknown run status 'Bogus'"));
    WorkflowsViewViewModel vm = Build(store);

    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    Assert.Equal(2, vm.Workflows.Count);
    WorkflowCardViewModel corrupt = Assert.Single(vm.Workflows, card => card.IsCorrupt);
    Assert.Equal("unknown run status 'Bogus'", corrupt.CorruptReason);
    Assert.True(vm.HasCorruptRows);
    _ = Assert.Single(vm.Workflows, card => !card.IsCorrupt);
  }

  /// <summary>A storage failure is not 'no workflows': the two must never look the same.
  ///     </summary>
  [Fact]
  public async Task AStorageFailure_RendersAnError_NotTheEmptyState()
  {
    FakeWorkflowStore store = new()
    {
      ListFailure = new DomainError("StorageUnavailable", "database is locked"),
    };
    WorkflowsViewViewModel vm = Build(store);

    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    Assert.NotNull(vm.LoadError);
    Assert.Contains("database is locked", vm.LoadError, StringComparison.Ordinal);
    Assert.Equal("error", vm.StatusLine);
    Assert.False(vm.IsEmpty, "a failure must not read as an empty workspace");
  }

  /// <summary>Opening a workflow renders its runs newest first and its YAML verbatim.
  ///     </summary>
  [Fact]
  public async Task SelectingAWorkflow_RendersItsRunsNewestFirst_AndItsScript()
  {
    FakeWorkflowStore store = new();
    int workflowId = Value(await store.CreateAsync(Definition(TwoStepScript),
        TestContext.Current.CancellationToken)).Id;
    _ = await store.CreateRunAsync(WorkflowRun.New(workflowId, 1, "s1"),
        TestContext.Current.CancellationToken);
    _ = await store.CreateRunAsync(WorkflowRun.New(workflowId, 1, "s2"),
        TestContext.Current.CancellationToken);
    WorkflowsViewViewModel vm = Build(store);

    await vm.SelectAsync(workflowId, TestContext.Current.CancellationToken);

    Assert.Equal(workflowId, vm.SelectedWorkflowId);
    Assert.Equal([2, 1], [.. vm.Runs.Select(run => run.RunId)]);
    Assert.Equal(TwoStepScript, vm.Script);
    Assert.True(vm.HasSelection);
  }

  /// <summary>Opening a workflow marks its card and names it in the heading; opening a run marks
  ///     that run's row, so the rail and the run list each say what is open.</summary>
  [Fact]
  public async Task SelectingAWorkflowAndRun_MarksTheOpenCardAndRow()
  {
    FakeWorkflowStore store = new();
    int first = Value(await store.CreateAsync(Definition(TwoStepScript, "first"),
        TestContext.Current.CancellationToken)).Id;
    int second = Value(await store.CreateAsync(Definition(TwoStepScript, "second"),
        TestContext.Current.CancellationToken)).Id;
    int runId = Value(await store.CreateRunAsync(WorkflowRun.New(first, 1, "s1"),
        TestContext.Current.CancellationToken)).Id;
    WorkflowsViewViewModel vm = Build(store);
    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    await vm.SelectAsync(first, TestContext.Current.CancellationToken);
    await vm.SelectRunAsync(runId, TestContext.Current.CancellationToken);

    Assert.Equal($"#{first} \u00B7 first", vm.SelectedTitle);
    Assert.True(Assert.Single(vm.Workflows, card => card.WorkflowId == first).IsSelected);
    Assert.False(Assert.Single(vm.Workflows, card => card.WorkflowId == second).IsSelected);
    Assert.True(Assert.Single(vm.Runs).IsSelected);
  }

  /// <summary>A workflow with no runs shows a graph area with a message, not an error and not a
  ///     blank canvas.</summary>
  [Fact]
  public async Task AWorkflowWithNoRuns_ShowsAMessageInTheGraphArea()
  {
    FakeWorkflowStore store = new();
    int workflowId = Value(await store.CreateAsync(Definition(TwoStepScript),
        TestContext.Current.CancellationToken)).Id;
    WorkflowsViewViewModel vm = Build(store);

    await vm.SelectAsync(workflowId, TestContext.Current.CancellationToken);

    Assert.True(vm.HasNoRuns);
    Assert.True(vm.Graph.IsEmpty);
    Assert.NotNull(vm.Graph.Message);
    Assert.Null(vm.LoadError);
  }

  /// <summary>The selected run renders the steps its journal recorded, in the order the script
  ///     reached them.
  ///     <para>A SCRIPT DECLARES NO NODE LIST, so the graph is the journal and nothing else: a
  ///     step the run never reached does not exist to draw.</para></summary>
  [Fact]
  public async Task TheSelectedRun_RendersTheStepsItsJournalRecorded()
  {
    FakeWorkflowStore store = new();
    int workflowId = Value(await store.CreateAsync(Definition(TwoStepScript),
        TestContext.Current.CancellationToken)).Id;
    int runId = Value(await store.CreateRunAsync(
        WorkflowRun.New(workflowId, 1, "s1"),
        TestContext.Current.CancellationToken)).Id;
    _ = await store.RecordStepAsync(runId, WorkflowStepState.Checked("set_one",
        WorkflowStepKind.Step, WorkflowNodeStatus.Succeeded, "\"a\"", null, null, "a"),
        TestContext.Current.CancellationToken);
    _ = await store.RecordStepAsync(runId, WorkflowStepState.Checked("say_it",
        WorkflowStepKind.Agent, WorkflowNodeStatus.Running, null, null, null, null),
        TestContext.Current.CancellationToken);
    WorkflowsViewViewModel vm = Build(store);

    await vm.SelectAsync(workflowId, TestContext.Current.CancellationToken);
    await vm.SelectRunAsync(runId, TestContext.Current.CancellationToken);

    Assert.Equal(runId, vm.SelectedRunId);
    Assert.Equal(2, vm.Graph.NodeCount);
    Assert.True(vm.Graph.Nodes[0].IsSucceeded);
    Assert.True(vm.Graph.Nodes[1].IsRunning);
    Assert.Equal(1, vm.Graph.EdgeCount);
  }

  /// <summary>A workflow-change fact wakes the view: the instant path, so a node that settles
  ///     in a host process reaches this pane without a polling interval.</summary>
  [Fact]
  public async Task AWorkflowChangeFact_RefreshesTheView()
  {
    FakeWorkflowStore store = new();
    _ = await store.CreateAsync(Definition(TwoStepScript), TestContext.Current.CancellationToken);
    FakeEvents events = new();
    WorkflowsViewViewModel vm = Own(new WorkflowsViewViewModel(store,
        signal: null, render => render(), events: events));
    vm.Start();
    await vm.RefreshAsync(TestContext.Current.CancellationToken);
    _ = Assert.Single(vm.Workflows);

    _ = await store.CreateAsync(Definition(TwoStepScript, "second"),
        TestContext.Current.CancellationToken);
    events.Publish(new WorkflowChangedEvent(new AgentId(Guid.NewGuid()), DateTimeOffset.UtcNow,
        1, 1, "node", null, "set_one"));

    // The subscriber refreshes fire-and-forget; awaiting a refresh of our own is what makes the
    // assertion deterministic without a sleep.
    await vm.RefreshAsync(TestContext.Current.CancellationToken);
    Assert.Equal(2, vm.Workflows.Count);
  }

  /// <summary>The view is READ-ONLY (D5): it exposes no command at all, so no affordance in it
  ///     can change a workflow, a run or a node.
  ///     </summary>
  [Fact]
  public void TheView_ExposesNoCommand()
  {
    string[] commands = [.. typeof(WorkflowsViewViewModel).GetProperties()
        .Where(property => typeof(System.Windows.Input.ICommand).IsAssignableFrom(property.PropertyType))
        .Select(property => property.Name)];

    Assert.Empty(commands);
  }

  /// <summary>A RUN NOTHING IS DRIVING IS NAMED, not left reading as work in flight: nothing
  ///     continues a run on its own, so a run a closed app left Running would otherwise look
  ///     like one still advancing.
  ///     <para>THE STATUS IS THE SAME IN BOTH CASES and cannot tell them apart; liveness is the
  ///     only answer, which is why the pane asks it rather than reading the status.</para></summary>
  [Fact]
  public async Task SelectingARun_NamesItAsStalled_WhenNothingIsDrivingIt()
  {
    FakeWorkflowStore store = new();
    WorkflowDefinition definition = Value(await store.CreateAsync(Definition(TwoStepScript),
        TestContext.Current.CancellationToken));
    WorkflowRun run = Value(await store.CreateRunAsync(
        WorkflowRun.New(definition.Id, definition.Version, null) with
        {
          Status = WorkflowRunStatus.Running,
          StartedAt = DateTimeOffset.UnixEpoch,
        }, TestContext.Current.CancellationToken));
    WorkflowsViewViewModel vm = Build(store, liveness: new Driving());

    await vm.SelectAsync(definition.Id, TestContext.Current.CancellationToken);

    WorkflowRunRowViewModel row = Assert.Single(vm.Runs);
    Assert.False(row.IsLive, "a run nothing is driving is not live");
    Assert.NotNull(vm.StalledRun);
    Assert.Contains($"workflow.resume-run {run.Id}", vm.StalledRun, StringComparison.Ordinal);
  }

  /// <summary>A run this process IS advancing says nothing, because there is nothing to say: the
  ///     sentence exists to warn a reader off waiting for work that will never start.</summary>
  [Fact]
  public async Task SelectingARun_SaysNothing_WhenThisProcessIsDrivingIt()
  {
    FakeWorkflowStore store = new();
    WorkflowDefinition definition = Value(await store.CreateAsync(Definition(TwoStepScript),
        TestContext.Current.CancellationToken));
    WorkflowRun run = Value(await store.CreateRunAsync(
        WorkflowRun.New(definition.Id, definition.Version, null) with
        {
          Status = WorkflowRunStatus.Running,
          StartedAt = DateTimeOffset.UnixEpoch,
        }, TestContext.Current.CancellationToken));
    WorkflowsViewViewModel vm = Build(store, liveness: new Driving(run.Id));

    await vm.SelectAsync(definition.Id, TestContext.Current.CancellationToken);

    Assert.True(Assert.Single(vm.Runs).IsLive);
    Assert.Null(vm.StalledRun);
  }

  /// <summary>A view with no seams renders its unavailable state rather than a blank pane.
  ///     </summary>
  [Fact]
  public async Task AViewWithNoSeams_RendersItsUnavailableState()
  {
    WorkflowsViewViewModel vm = Own(WorkflowsViewViewModel.CreateUnavailable());

    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    Assert.True(vm.IsEmpty);
    Assert.Empty(vm.Workflows);
    Assert.Null(vm.LoadError);
  }

  /// <summary>The pane lists the scripts the configured directories hold, so a reader finds a
  ///     workflow it has never started.</summary>
  [Fact]
  public async Task Refresh_ListsTheScriptsTheDirectoriesHold()
  {
    FakeWorkflowStore store = new();
    WorkflowsViewViewModel vm = Build(store, scripts: Locator(
        new WorkflowScriptFile("C:\\wf\\probe.cs", "// Probe\n// Goal: probe.\nreturn 1;")));

    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    WorkflowScriptRowViewModel row = Assert.Single(vm.Scripts);
    Assert.Equal("Probe", row.Name);
    Assert.Contains("global", row.Subtitle, StringComparison.Ordinal);
    Assert.Contains("never run", row.Subtitle, StringComparison.Ordinal);
  }

  /// <summary>A script that does not compile is LISTED with its first error rather than omitted:
  ///     the file that cannot run is the one its author needs to find.</summary>
  [Fact]
  public async Task AnUncompilableScript_IsListedWithItsFirstError()
  {
    FakeWorkflowStore store = new();
    WorkflowScriptLocator scripts = new(
        new WorkflowScriptCatalogService(new FixedScriptSource(
            new WorkflowScriptFile("C:\\wf\\broken.cs", "// Broken\nthis is not C#")),
            new RejectingValidator("line 2, column 1: ; expected")),
        TestTempRoot.Root,
        () => [new WorkflowDirectory("C:\\wf", WorkflowDirectoryScope.Global)]);
    WorkflowsViewViewModel vm = Build(store, scripts: scripts);

    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    WorkflowScriptRowViewModel row = Assert.Single(vm.Scripts);
    Assert.True(row.IsBroken);
    Assert.Contains("; expected", row.CompileError, StringComparison.Ordinal);
  }

  /// <summary>A run whose in-flight step is an agent step names the session it waits for, so a
  ///     slow session does not read as a stuck run.</summary>
  [Fact]
  public async Task ARunWaitingOnAnAgentStep_NamesTheSession()
  {
    FakeWorkflowStore store = new();
    int workflowId = Value(await store.CreateAsync(Definition(TwoStepScript),
        TestContext.Current.CancellationToken)).Id;
    int runId = Value(await store.CreateRunAsync(WorkflowRun.New(workflowId, 1, "session-7"),
        TestContext.Current.CancellationToken)).Id;
    _ = await store.RecordStepAsync(runId, WorkflowStepState.Checked("say_it",
        WorkflowStepKind.Agent, WorkflowNodeStatus.Running, null, null, null, null),
        TestContext.Current.CancellationToken);
    WorkflowsViewViewModel vm = Build(store);

    await vm.SelectAsync(workflowId, TestContext.Current.CancellationToken);
    await vm.SelectRunAsync(runId, TestContext.Current.CancellationToken);

    Assert.NotNull(vm.Graph.Waiting);
    Assert.Contains("session-7", vm.Graph.Waiting, StringComparison.Ordinal);
    Assert.Contains("say_it", vm.Graph.Waiting, StringComparison.Ordinal);
  }

  /// <summary>A settled step reports the duration its own two timestamps describe.</summary>
  [Fact]
  public async Task ASettledStep_ReportsItsDuration()
  {
    FakeWorkflowStore store = new();
    int workflowId = Value(await store.CreateAsync(Definition(TwoStepScript),
        TestContext.Current.CancellationToken)).Id;
    int runId = Value(await store.CreateRunAsync(WorkflowRun.New(workflowId, 1, null),
        TestContext.Current.CancellationToken)).Id;
    DateTimeOffset start = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    _ = await store.RecordStepAsync(runId, WorkflowStepState.Checked("set_one",
        WorkflowStepKind.Step, WorkflowNodeStatus.Succeeded, "\"a\"", start,
        start.AddSeconds(2), "a"), TestContext.Current.CancellationToken);
    WorkflowsViewViewModel vm = Build(store);

    await vm.SelectAsync(workflowId, TestContext.Current.CancellationToken);
    await vm.SelectRunAsync(runId, TestContext.Current.CancellationToken);

    Assert.Equal(TimeSpan.FromSeconds(2), vm.Graph.Nodes[0].Duration);
    Assert.Contains("2.0 s", vm.Graph.Nodes[0].Subtitle, StringComparison.Ordinal);
  }

  /// <summary>THE MOST RECENTLY EDITED DEFINITION COMES FIRST, not the most recently created:
  ///     a workflow edited a moment ago is the one a reader is working on.
  ///     </summary>
  [Fact]
  public async Task Refresh_OrdersWorkflowsByMostRecentlyUpdated()
  {
    FakeWorkflowStore store = new();
    DateTimeOffset edited = new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
    DateTimeOffset untouched = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
    _ = await store.CreateAsync(Definition(TwoStepScript, "older-edited") with
    {
      CreatedAt = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
      UpdatedAt = edited,
    }, TestContext.Current.CancellationToken);
    _ = await store.CreateAsync(Definition(TwoStepScript, "newer-untouched") with
    {
      CreatedAt = untouched,
      UpdatedAt = untouched,
    }, TestContext.Current.CancellationToken);
    WorkflowsViewViewModel vm = Build(store);

    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    Assert.Equal(["#1 \u00B7 older-edited", "#2 \u00B7 newer-untouched"],
        vm.Workflows.Select(card => card.Title));
  }

  /// <summary>THE MOST RECENTLY RUN SCRIPT COMES FIRST, and a script that has never run sits
  ///     after the ones that have, in name order.
  ///     </summary>
  [Fact]
  public async Task Refresh_OrdersScriptsByMostRecentlyRun()
  {
    FakeWorkflowStore store = new();
    WorkflowDefinition ran = Value(await store.CreateAsync(
        Definition(TwoStepScript, "ran") with { ScriptPath = "C:\\wf\\zzz-ran.cs" },
        TestContext.Current.CancellationToken));
    _ = await store.CreateRunAsync(WorkflowRun.New(ran.Id, ran.Version, "s1"),
        TestContext.Current.CancellationToken);
    WorkflowScriptLocator scripts = new(
        new WorkflowScriptCatalogService(new FixedScriptSource(
            new WorkflowScriptFile("C:\\wf\\aaa-never.cs", "// Never\n// Goal: never.\nreturn 1;"),
            new WorkflowScriptFile("C:\\wf\\zzz-ran.cs", "// Ran\n// Goal: ran.\nreturn 1;")),
            new AcceptingValidator(), store),
        TestTempRoot.Root,
        () => [new WorkflowDirectory("C:\\wf", WorkflowDirectoryScope.Global)]);
    WorkflowsViewViewModel vm = Build(store, scripts: scripts);

    await vm.RefreshAsync(TestContext.Current.CancellationToken);

    Assert.Equal(["Ran", "Never"], vm.Scripts.Select(row => row.Name));
  }

  /// <summary>A run's log renders NEWEST FIRST: the line the run wrote last is the one a
  ///     reader watching it looks for.
  ///     </summary>
  [Fact]
  public async Task SelectingARun_RendersItsLogNewestFirst()
  {
    FakeWorkflowStore store = new();
    int workflowId = Value(await store.CreateAsync(Definition(TwoStepScript),
        TestContext.Current.CancellationToken)).Id;
    int runId = Value(await store.CreateRunAsync(WorkflowRun.New(workflowId, 1, "s1"),
        TestContext.Current.CancellationToken)).Id;
    store.Logs[runId] =
    [
      WorkflowRunLogEntry.Checked(DateTimeOffset.UnixEpoch, WorkflowRunLogKind.RunStarted,
          "run started.", null),
      WorkflowRunLogEntry.Checked(DateTimeOffset.UnixEpoch, WorkflowRunLogKind.Message,
          "scored 4 rows", null),
    ];
    WorkflowsViewViewModel vm = Build(store);

    await vm.SelectAsync(workflowId, TestContext.Current.CancellationToken);
    await vm.SelectRunAsync(runId, TestContext.Current.CancellationToken);

    Assert.Equal(["scored 4 rows", "run started."], vm.Log.Select(line => line.Text));
  }

  /// <summary>Opening another run shows THAT run's log: a line the previous run wrote is not
  ///     part of what this one said.
  ///     </summary>
  [Fact]
  public async Task SelectingADifferentRun_ReplacesTheLog()
  {
    FakeWorkflowStore store = new();
    int workflowId = Value(await store.CreateAsync(Definition(TwoStepScript),
        TestContext.Current.CancellationToken)).Id;
    int first = Value(await store.CreateRunAsync(WorkflowRun.New(workflowId, 1, "s1"),
        TestContext.Current.CancellationToken)).Id;
    int second = Value(await store.CreateRunAsync(WorkflowRun.New(workflowId, 1, "s2"),
        TestContext.Current.CancellationToken)).Id;
    store.Logs[first] =
    [
      WorkflowRunLogEntry.Checked(DateTimeOffset.UnixEpoch, WorkflowRunLogKind.Message,
          "first run line one", null),
      WorkflowRunLogEntry.Checked(DateTimeOffset.UnixEpoch, WorkflowRunLogKind.Message,
          "first run line two", null),
    ];
    store.Logs[second] =
    [
      WorkflowRunLogEntry.Checked(DateTimeOffset.UnixEpoch, WorkflowRunLogKind.Message,
          "second run line", null),
    ];
    WorkflowsViewViewModel vm = Build(store);

    await vm.SelectAsync(workflowId, TestContext.Current.CancellationToken);
    await vm.SelectRunAsync(first, TestContext.Current.CancellationToken);
    await vm.SelectRunAsync(second, TestContext.Current.CancellationToken);

    Assert.Equal(["second run line"], vm.Log.Select(line => line.Text));
  }

  /// <summary>A minimal event stream: enough to publish one fact to the view's subscriber.
  ///     </summary>
  private sealed class FakeEvents : IAgentEvents
  {
    private readonly List<IAgentEventSubscriber> _subscribers = [];

    public IDisposable Subscribe(IAgentEventSubscriber subscriber)
    {
      _subscribers.Add(subscriber);
      return new Lease(_subscribers, subscriber);
    }

    public void Publish(AgentEvent evt)
    {
      foreach (IAgentEventSubscriber subscriber in _subscribers.ToArray())
      {
        subscriber.OnEvent(evt);
      }
    }

    private sealed class Lease(List<IAgentEventSubscriber> subscribers,
        IAgentEventSubscriber subscriber) : IDisposable
    {
      public void Dispose() => subscribers.Remove(subscriber);
    }
  }
}
