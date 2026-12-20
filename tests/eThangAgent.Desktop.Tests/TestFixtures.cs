using Avalonia.Controls;
using Avalonia.VisualTree;
using eThangAgent.Agent.Application;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.Streaming;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.WorkflowDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop.Tests;

/// <summary>Shared fixtures for desktop UI tests: a stub turn runner, a stub store,
///     and the real RootSessionLifecycle so VM behavior is exercised against real
///     persistence semantics.</summary>
internal static class TestFixtures
{
  /// <summary>Runtime stub for view-model tests: records interrupt calls, never starts runs.
  ///     SubtreeInterrupts holds the roots passed to InterruptSubtree; InterruptAllCount
  ///     counts only BLANKET (null-id) Interrupt calls — the shape the stop button must
  ///     never issue.</summary>
  internal sealed class StubAgentRuntime : IAgentRuntime
  {
    public int InterruptAllCount { get; private set; }

    public List<AgentId> SubtreeInterrupts { get; } = [];

    public Task<Result<AgentId>> Start(AgentRecord record, CancellationToken ct = default)
    {
      ArgumentNullException.ThrowIfNull(record);
      return Task.FromResult(Result.Success(record.Id));
    }

    public Task<Result<AgentRunOutcome>> WhenSettledAsync(AgentId id, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<AgentRunOutcome>(new DomainError("NotFound", "not found")));

    public Task<Result<AgentId>> Resume(AgentId id, string message, CancellationToken ct = default)
    => Task.FromResult(Result.Failure<AgentId>(new DomainError("ResumeUnsupported", "not exercised by this fake.")));

    public void InterruptSubtree(AgentId rootOfSubtree) => SubtreeInterrupts.Add(rootOfSubtree);

    public void Interrupt(AgentId? agentId = null)
    {
      if (agentId is null)
      {
        InterruptAllCount++;
      }
    }
  }

  internal sealed class StubStore : IAgentStore
  {
    public Task<Result<string>> SaveAsync(AgentRecord record, CancellationToken ct = default)
        => Task.FromResult(Result.Success("saved"));
    public Task<Result<string>> UpdateAsync(AgentRecord record, CancellationToken ct = default)
        => Task.FromResult(Result.Success("updated"));
    public Task<Result<AgentRecord>> GetAsync(AgentId id, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<AgentRecord>(new DomainError("NotFound", "not found")));
    public Task<Result<string>> AppendMessageAsync(AgentId id, Message message, CancellationToken ct = default)
        => Task.FromResult(Result.Success("appended"));
    public Task<Result<string>> ReplaceTranscriptAsync(AgentId id, IReadOnlyList<Message> messages, CancellationToken ct = default)
          => Task.FromResult(Result.Success(id.ToString()));

    public Task<Result<IReadOnlyList<Message>>> GetTranscriptAsync(AgentId id, CancellationToken ct = default)
      => Task.FromResult(Result.Success<IReadOnlyList<Message>>([]));
    public Task<Result<IReadOnlyList<AgentRecord>>> ListAllAsync(CancellationToken ct = default)
        => Task.FromResult(Result.Success<IReadOnlyList<AgentRecord>>([]));
  }

  /// <summary>Serves a fixed record list from ListAllAsync — a session's own store
  ///     read model for tests that need persisted agent rows.</summary>
  internal sealed class ListAgentStore(IReadOnlyList<AgentRecord> records) : IAgentStore
  {
    public Task<Result<string>> SaveAsync(AgentRecord record, CancellationToken ct = default)
        => Task.FromResult(Result.Success("saved"));
    public Task<Result<string>> UpdateAsync(AgentRecord record, CancellationToken ct = default)
        => Task.FromResult(Result.Success("updated"));
    public Task<Result<AgentRecord>> GetAsync(AgentId id, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<AgentRecord>(new DomainError("NotFound", "not found")));
    public Task<Result<string>> AppendMessageAsync(AgentId id, Message message, CancellationToken ct = default)
        => Task.FromResult(Result.Success("appended"));
    public Task<Result<string>> ReplaceTranscriptAsync(AgentId id, IReadOnlyList<Message> messages, CancellationToken ct = default)
        => Task.FromResult(Result.Success(id.ToString()));
    public Task<Result<IReadOnlyList<Message>>> GetTranscriptAsync(AgentId id, CancellationToken ct = default)
        => Task.FromResult(Result.Success<IReadOnlyList<Message>>([]));
    public Task<Result<IReadOnlyList<AgentRecord>>> ListAllAsync(CancellationToken ct = default)
        => Task.FromResult(Result.Success(records));
  }

  /// <summary>Tool-card expanders only: the transcript's bootstrap context entry also
  ///     renders an (initially hidden) Expander, so unscoped visual-tree Expander
  ///     searches would grab it instead of a tool card. Locators for card layout,
  ///     header slots, and tick survival must scope to the tool-card class.</summary>
  internal static IEnumerable<Expander> ToolCards(Avalonia.Visual root)
      => root.GetVisualDescendants().OfType<Expander>().Where(e => e.Classes.Contains("tool-card"));

  /// <summary>Builds an AgentSessionViewModel whose turn runner streams "ack" and succeeds.
  ///     When <paramref name="marshalToUIThread"/> is true the stream sink marshals onto
  ///     the UI thread (production shape — for headless window tests); otherwise events
  ///     apply on the pump thread (deterministic for plain unit tests).</summary>
  internal static AgentSessionViewModel CreateViewModel(bool marshalToUIThread = false)
      => CreateViewModel(
          static (command, ct, callbacks, onNotice) =>
          {
            callbacks?.OnContentDelta?.Invoke("ack");
            return Task.FromResult(Result.Success("ack"));
          },
          marshalToUIThread);

  /// <summary>Builds an AgentSessionViewModel around a custom turn runner. The VM wraps
  ///     every runner in DesktopHost.OffUiThread, so the runner body executes on a worker
  ///     thread — the production shape for callbacks that raise notices mid-turn.</summary>
  internal static AgentSessionViewModel CreateViewModel(TurnRunner runner, bool marshalToUIThread = false)
      => CreateViewModel(runner, marshalToUIThread, uiMarshal: null);

  /// <summary>Builds a view-model whose UI marshal is the caller's, so a test that runs no
  ///     message loop can drive the transcript-path appends synchronously instead of waiting for
  ///     a dispatcher that nothing is pumping.</summary>
  /// <param name="runner">The turn runner the session drives.</param>
  /// <param name="marshalToUIThread">Whether the stream sink marshals onto the UI thread.</param>
  /// <param name="uiMarshal">The UI marshal, or null for the headless harness default.</param>
  internal static AgentSessionViewModel CreateViewModel(TurnRunner runner, bool marshalToUIThread,
      Action<Action>? uiMarshal)
  {
    AgentSessionViewModel? vmRef = null;
    Func<UiStreamEvent, Task> sink = marshalToUIThread
        ? (e => vmRef!.ApplyUiStreamEventOnUIThreadAsync(e))
        : e => vmRef!.ApplyUiStreamEventAsync(e);
    AgentSessionViewModel vm = new(
runner,
        new RootSessionLifecycle(new StubStore()),
        AgentId.NewId(),
        new Conversation(),
                "test/model",
        new AgentSessionViewModelOptions
        {
          WorkspaceRoot = @"C:\work\demo",
          UiStreamSink = sink,
          UiMarshal = uiMarshal,
        });
    vmRef = vm;
    return vm;
  }

  /// <summary>The ordinary view-model with a UI marshal that runs inline, so a test that pumps
  ///     no message loop still completes a transcript-path append instead of waiting on a
  ///     dispatcher post nothing will drain.</summary>
  internal static AgentSessionViewModel CreateSynchronouslyMarshalledViewModel()
      => CreateViewModel(
          static (command, ct, callbacks, onNotice) =>
          {
            callbacks?.OnContentDelta?.Invoke("ack");
            return Task.FromResult(Result.Success("ack"));
          },
          marshalToUIThread: false,
          action => action());

  /// <summary>Builds a workspace TAB around one agent cell (issue #307 D1), for tests that
  ///     exercise the tab-level surfaces: the grid, the workbench rail, and the cell's
  ///     lifecycle. The cell is the ordinary <c>CreateViewModel</c> session, so a test
  ///     can drive the chat through <c>tab.ViewModel</c> exactly as before.
  ///     <para>The tab builds its own rail from the view-model's seams, which is the pre-#307
  ///     shape and the one a headless host gets - the shell shares one rail per tab in
  ///     production, and that sharing is covered where the shell is exercised.</para></summary>
  internal static AgentTabViewModel CreateTab(bool marshalToUIThread = false)
  {
    AgentSessionViewModel vm = CreateViewModel(marshalToUIThread);
    return new AgentTabViewModel(FakeSessionFor(vm), vm);
  }

  /// <summary>A session record matching <paramref name="vm"/>'s identity, so a cell built from
  ///     it addresses the same workspace and provider the view-model renders.</summary>
  internal static AgentSession FakeSessionFor(AgentSessionViewModel vm)
  {
    ArgumentNullException.ThrowIfNull(vm);
    return new AgentSession(
        new ServiceCollection().BuildServiceProvider(),
        new AgentId(vm.SessionId),
        new Conversation(),
        Handler: null!,
        Lifecycle: new RootSessionLifecycle(new StubStore()),
        Model: ModelDomain.ModelConfig.Create("test/model", 128, 0.1f, 8192).Value!,
        WorkspaceRoot: vm.WorkspaceRoot,
        ProviderName: "openrouter",
        Inbox: new BoundedAgentMailbox(),
        ChildRuntime: new StubAgentRuntime());
  }

  /// <summary>Runner that parks on its cancellation token until released or cancelled,
  /// then returns a TurnCancelled failure (the domain contract for interruption).
  /// Shared by tests that need a genuinely busy turn.</summary>
  internal sealed class ParkingRunner
  {
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public CancellationToken ObservedToken { get; private set; }

    public Task Started => _started.Task.WaitAsync(TestCeiling.Value, CancellationToken.None);

    public void Release() => _release.TrySetResult();

    // IDE0060: parameters required to match the TurnRunner delegate shape; values ignored.
#pragma warning disable IDE0060, S1172 // Delegate-shape parameters are unused by design.
    public async Task<Result<string>> RunAsync(SendMessageCommand _command, CancellationToken ct,
        TurnCallbacks? __ = null, Action<string>? ___ = null)
    {
      ObservedToken = ct;
      _ = _started.TrySetResult();
      Task finished = await Task.WhenAny(_release.Task, Task.Delay(Timeout.InfiniteTimeSpan, ct)).ConfigureAwait(true);
      if (finished == _release.Task)
      {
        return Result.Success("done");
      }

      try
      {
        await finished.ConfigureAwait(true);
      }
#pragma warning disable S108 // Deliberate: stop cancelled the turn; the Result below reports it.
      catch (OperationCanceledException) { }
#pragma warning restore S108
      return Result.Failure<string>(new DomainError("TurnCancelled", "interrupted."));
    }
#pragma warning restore IDE0060, S1172 // Delegate-shape parameters are unused by design.
  }

  /// <summary>Builds a workspace tab whose rail renders LEDGERS (issue #318), so a layout test can
  ///     assert the pane really draws and a refuted verdict really carries its own style class.
  ///     <para>The rail is built HERE rather than by the tab: the tab's rail comes from the
  ///     session's container, and a headless fixture has none.</para></summary>
  /// <param name="ledgers">The ledger values, keyed by state key.</param>
  internal static AgentTabViewModel CreateTabWithLedgers(IReadOnlyDictionary<string, string> ledgers)
  {
    ArgumentNullException.ThrowIfNull(ledgers);
    AgentSessionViewModel vm = CreateViewModel();
    FakeLedgerAccess access = new();
    foreach ((string key, string value) in ledgers)
    {
      access.Ledgers[key] = value;
    }

    // OWNERSHIP TRANSFERS TO THE TAB, which is what CA2000 cannot see: the rail owns its views,
    // the tab owns the rail, and the tab disposes it - the MainViewModel.BuildWorkbench shape.
#pragma warning disable CA2000 // Ownership is transferred to the tab, which disposes the rail.
    WorkbenchViewModel workbench = BuildLedgerWorkbench(vm.WorkspaceRoot, access);
#pragma warning restore CA2000
    workbench.Ledgers.Start();
    return new AgentTabViewModel(FakeSessionFor(vm), vm, workbench);
  }

  /// <summary>Builds a workspace tab whose rail renders WORKFLOWS (D5), so a layout test can
  ///     assert the graph really draws - a node in flight carrying its own class and an
  ///     unreached node carrying its own - rather than trusting a view-model flag.
  ///     <para>The rail is built HERE rather than by the tab: the tab's rail comes from the
  ///     session's container, and a headless fixture has none.</para></summary>
  /// <param name="workflows">The workflows to list, each with its document and its runs.</param>
  internal static AgentTabViewModel CreateTabWithWorkflows(
      IReadOnlyList<(WorkflowDefinition Definition, IReadOnlyList<WorkflowRun> Runs)> workflows)
  {
    ArgumentNullException.ThrowIfNull(workflows);
    AgentSessionViewModel vm = CreateViewModel();
    FakeWorkflowStore store = new();
    foreach ((WorkflowDefinition definition, IReadOnlyList<WorkflowRun> runs) in workflows)
    {
      store.Seed(definition, runs);
    }

    // OWNERSHIP TRANSFERS TO THE TAB, which is what CA2000 cannot see: the rail owns its views,
    // the tab owns the rail, and the tab disposes it - the MainViewModel.BuildWorkbench shape.
#pragma warning disable CA2000 // Ownership is transferred to the tab, which disposes the rail.
    WorkbenchViewModel workbench = new(
        new WorkflowsViewViewModel(store, signal: null, render => render()),
        new GitViewViewModel(vm.WorkspaceRoot, git: null, render => render()),
        FilesView(vm.WorkspaceRoot));
#pragma warning restore CA2000
    return new AgentTabViewModel(FakeSessionFor(vm), vm, workbench);
  }

  /// <summary>Builds a workspace tab whose Workflows view reads a store the caller supplies,
  ///     so a test can drive the view's own reads - the live log among them - rather than
  ///     seeding a fixture the view never re-reads.</summary>
  /// <param name="workflows">The workflow view the tab shows.</param>
  internal static AgentTabViewModel CreateTabWithWorkflows(WorkflowsViewViewModel workflows)
  {
    ArgumentNullException.ThrowIfNull(workflows);
    AgentSessionViewModel vm = CreateViewModel();

    // OWNERSHIP TRANSFERS TO THE TAB, which is what CA2000 cannot see: the strip owns its
    // views, the tab owns the strip, and the tab disposes it.
#pragma warning disable CA2000 // Ownership is transferred to the tab, which disposes the strip.
    WorkbenchViewModel workbench = new(
        workflows,
        new GitViewViewModel(vm.WorkspaceRoot, git: null, render => render()),
        FilesView(vm.WorkspaceRoot));
#pragma warning restore CA2000
    return new AgentTabViewModel(FakeSessionFor(vm), vm, workbench);
  }
  /// <summary>An in-memory workflow store the fixture seeds directly, so a render reads exactly
  ///     what the test declared.
  ///     <para>THE SEEDED IDS ARE THE DEFINITION'S OWN, so a run names the workflow it belongs to
  ///     without the fixture inventing a mapping.</para></summary>
  internal sealed class FakeWorkflowStore : IWorkflowStore
  {
    private readonly List<WorkflowDefinition> _workflows = [];
    private readonly List<WorkflowRun> _runs = [];

    /// <summary>Seeds one workflow and its runs.</summary>
    public void Seed(WorkflowDefinition definition, IReadOnlyList<WorkflowRun> runs)
    {
      ArgumentNullException.ThrowIfNull(definition);
      _workflows.Add(definition);
      _runs.AddRange(runs ?? []);
    }

    public Task<Result<WorkflowDefinition>> CreateAsync(WorkflowDefinition draft,
        CancellationToken ct = default)
    {
      _workflows.Add(draft);
      return Task.FromResult(Result.Success(draft));
    }

    public Task<Result<WorkflowDefinition>> GetAsync(int id, CancellationToken ct = default) =>
        Task.FromResult(_workflows.FirstOrDefault(workflow => workflow.Id == id) is { } found
            ? Result.Success(found)
            : Result.Failure<WorkflowDefinition>(
                new DomainError("WorkflowNotFound", $"no workflow #{id}")));

    public Task<Result<WorkflowCatalog>> ListAsync(
        WorkflowRunStatus? status, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(new WorkflowCatalog([.. _workflows], [])));

    public Task<Result<WorkflowDefinition>> UpdateAsync(WorkflowDefinition workflow,
        int expectedVersion, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(workflow));

    public Task<Result<bool>> DeleteAsync(int id, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(true));

    public Task<Result<WorkflowRun>> CreateRunAsync(WorkflowRun run, CancellationToken ct = default)
    {
      _runs.Add(run);
      return Task.FromResult(Result.Success(run));
    }

    public Task<Result<WorkflowRun>> GetRunAsync(int id, CancellationToken ct = default) =>
        Task.FromResult(_runs.FirstOrDefault(run => run.Id == id) is { } found
            ? Result.Success(found)
            : Result.Failure<WorkflowRun>(new DomainError("RunNotFound", $"no run #{id}")));

    public Task<Result<IReadOnlyList<WorkflowRun>>> ListRunsAsync(int workflowId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<WorkflowRun>>(
            [.. _runs.Where(run => run.WorkflowId == workflowId)]));

    public Task<Result<WorkflowRun>> UpdateRunAsync(WorkflowRun run, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(run));

    public Task<Result<WorkflowNodeState>> RecordNodeAsync(int runId,
        WorkflowNodeState node, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(node));

    public Task<Result<IReadOnlyList<WorkflowNodeState>>> ListNodeStatesAsync(
        int runId, CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<WorkflowNodeState>>([]));

    public Task<Result<WorkflowStepState>> RecordStepAsync(int runId,
        WorkflowStepState recorded, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(recorded));

    public Task<Result<WorkflowJournal>> ReadJournalAsync(int runId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success(WorkflowJournal.Empty));

    public Task<Result<WorkflowRunLogEntry>> AppendRunLogAsync(int runId, WorkflowRunLogEntry entry,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<IReadOnlyList<WorkflowRunLogEntry>>> ReadRunLogAsync(int runId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<WorkflowRunLogEntry>>([]));
  }

  /// <summary>An in-memory ledger access for the UI fixtures: enough to render, never to mutate.
  ///     <para>Its summary list is built through the SAME <c>ExperimentLedgerReader</c> the
  ///     production adapter uses, so a fixture cannot disagree with the real read about a
  ///     ledger's counts.</para></summary>
  internal sealed class FakeLedgerAccess : ToolDomain.IExperimentLedgerAccess
  {
    public Dictionary<string, string> Ledgers { get; } = [with(StringComparer.Ordinal)];

    public Task<Result<IReadOnlyList<ToolDomain.LedgerSummary>>> ListAsync(CancellationToken ct = default)
    {
      IReadOnlyList<ToolDomain.LedgerSummary> summaries =
      [
          .. Ledgers.Select(entry =>
          {
            ToolDomain.ExperimentLedgerSnapshot snapshot = ToolDomain.ExperimentLedgerReader.Read(entry.Value);
            return new ToolDomain.LedgerSummary(entry.Key,
                ToolDomain.ExperimentLedgerKey.SlugOf(entry.Key),
                snapshot.RecordCount, snapshot.OpenPredictions, DateTimeOffset.UnixEpoch);
          }),
      ];
      return Task.FromResult(Result.Success(summaries));
    }

    public Task<Result<ToolDomain.ExperimentLedgerSnapshot>> ReadAsync(string key, CancellationToken ct = default)
      => Task.FromResult(Result.Success(Ledgers.TryGetValue(key, out string? value)
          ? ToolDomain.ExperimentLedgerReader.Read(value)
          : ToolDomain.ExperimentLedgerSnapshot.Empty));
  }

  /// <summary>Builds a workspace tab whose Database view reads a seam the caller supplies, so a
  ///     render test asserts what the pane draws rather than trusting a view-model flag.
  ///     <para>The rail is built HERE rather than by the tab: the tab's rail comes from the
  ///     session's container, and a headless fixture has none.</para></summary>
  /// <param name="access">The read-only database seam the view reads.</param>
  internal static AgentTabViewModel CreateTabWithDatabase(ToolDomain.ISelfDatabaseAccess access)
  {
    ArgumentNullException.ThrowIfNull(access);
    AgentSessionViewModel vm = CreateViewModel();
    // OWNERSHIP TRANSFERS TO THE TAB, which is what CA2000 cannot see: the rail owns its views,
    // the tab owns the rail, and the tab disposes it - the MainViewModel.BuildWorkbench shape.
#pragma warning disable CA2000 // Ownership is transferred to the tab, which disposes the rail.
    WorkbenchViewModel workbench = new(
        WorkflowsViewViewModel.CreateUnavailable(),
        new GitViewViewModel(vm.WorkspaceRoot, git: null, render => render()),
        FilesView(vm.WorkspaceRoot),
        database: new DatabaseViewViewModel(access, render => render()));
#pragma warning restore CA2000
    return new AgentTabViewModel(FakeSessionFor(vm), vm, workbench);
  }

  /// <summary>The rail for a ledger fixture. The rail OWNS its views and the tab owns the rail, so
  ///     ownership transfers here and nothing is leaked un-disposed.</summary>
  /// <param name="workspaceRoot">The workspace the views read.</param>
  /// <param name="access">The ledger access the Ledger view renders.</param>
  // CA2000: the caller owns the rail and disposes it; the views are the rail's to dispose.
#pragma warning disable CA2000 // Ownership is transferred to the caller.
  private static WorkbenchViewModel BuildLedgerWorkbench(string workspaceRoot,
      ToolDomain.IExperimentLedgerAccess access) => new(
      WorkflowsViewViewModel.CreateUnavailable(),
      new GitViewViewModel(workspaceRoot, git: null, render => render()),
      FilesView(workspaceRoot),
      new LedgerViewViewModel(access, signal: null, render => render()));
#pragma warning restore CA2000

  /// <summary>The Files view a headless fixture gets: the tree reads the directory directly and
  ///     every viewer renders its unavailable state, because the fixture wires no file seams.
  ///     </summary>
  /// <param name="workspaceRoot">The workspace the view is bound to.</param>
  // CA2000: the Files view owns its viewer and disposes it; the rail owns the Files view.
#pragma warning disable CA2000 // Ownership is transferred to the Files view, which disposes the viewer.
  internal static FilesViewViewModel FilesView(string workspaceRoot) =>
      new(workspaceRoot, new FileViewerViewModel(workspaceRoot, files: null), marshal: render => render());
#pragma warning restore CA2000

}
