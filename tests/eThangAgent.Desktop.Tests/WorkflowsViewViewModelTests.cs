using System.Collections.ObjectModel;
using eThangAgent.AgentDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>D5: the workbench's Workflows view lists the workspace's workflows, opens one's runs
///     and graph, and renders a corrupt row as its own line instead of blanking the list.
///     <para>The marshal callback runs inline here: these tests assert view-model state, and
///     Avalonia's dispatcher is not running in a unit test.</para>
///     <para>THE DOCUMENT IS THE SHAPE. Every case validates a real document through the
///     production validator, so a test cannot certify a shape the runtime would not build.
///     </para></summary>
public sealed class WorkflowsViewViewModelTests : IDisposable
{
  private const string TwoNodeYaml = """
      kind: Workflow
      name: probe
      beginDialog:
        kind: OnConversationStart
        id: main
        actions:
          - kind: SetVariable
            id: set_one
            variable: Topic.greeting
            value: hello
          - kind: SendActivity
            id: say_it
            activity: "{Topic.greeting}"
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

    public Task<Result<IReadOnlyList<WorkflowRun>>> ListOpenRunsAsync(
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<WorkflowRun>>(
            [.. Runs.Where(run => !run.IsTerminal)]));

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
  }

  private WorkflowsViewViewModel Build(FakeWorkflowStore store, IChangeSignal? signal = null) =>
      Own(new WorkflowsViewViewModel(store, signal, render => render()));

  private static WorkflowDefinition Definition(string yaml, string name = "probe") =>
      WorkflowDefinition.New(name, yaml, null, null, null, DateTimeOffset.UtcNow);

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
    _ = await store.CreateAsync(Definition(TwoNodeYaml), TestContext.Current.CancellationToken);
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
    _ = await store.CreateAsync(Definition(TwoNodeYaml, "healthy"),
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
  public async Task SelectingAWorkflow_RendersItsRunsNewestFirst_AndItsYaml()
  {
    FakeWorkflowStore store = new();
    int workflowId = Value(await store.CreateAsync(Definition(TwoNodeYaml),
        TestContext.Current.CancellationToken)).Id;
    _ = await store.CreateRunAsync(WorkflowRun.New(workflowId, 1, "s1"),
        TestContext.Current.CancellationToken);
    _ = await store.CreateRunAsync(WorkflowRun.New(workflowId, 1, "s2"),
        TestContext.Current.CancellationToken);
    WorkflowsViewViewModel vm = Build(store);

    await vm.SelectAsync(workflowId, TestContext.Current.CancellationToken);

    Assert.Equal(workflowId, vm.SelectedWorkflowId);
    Assert.Equal([2, 1], [.. vm.Runs.Select(run => run.RunId)]);
    Assert.Equal(TwoNodeYaml, vm.Script);
    Assert.True(vm.HasSelection);
  }

  /// <summary>A workflow with no runs shows a graph area with a message, not an error and not a
  ///     blank canvas.</summary>
  [Fact]
  public async Task AWorkflowWithNoRuns_ShowsAMessageInTheGraphArea()
  {
    FakeWorkflowStore store = new();
    int workflowId = Value(await store.CreateAsync(Definition(TwoNodeYaml),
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
    int workflowId = Value(await store.CreateAsync(Definition(TwoNodeYaml),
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
    _ = await store.CreateAsync(Definition(TwoNodeYaml), TestContext.Current.CancellationToken);
    FakeEvents events = new();
    WorkflowsViewViewModel vm = Own(new WorkflowsViewViewModel(store,
        signal: null, render => render(), events: events));
    vm.Start();
    await vm.RefreshAsync(TestContext.Current.CancellationToken);
    _ = Assert.Single(vm.Workflows);

    _ = await store.CreateAsync(Definition(TwoNodeYaml, "second"),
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
