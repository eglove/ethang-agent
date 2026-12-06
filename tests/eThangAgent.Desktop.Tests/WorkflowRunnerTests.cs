using System.Globalization;
using eThangAgent.Agent.Application;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop.Tests;

/// <summary>The tab's run owner: it installs itself as the container's workflow owner, launches
///     one session per session node, and advances a run once however many facts arrive.
///     <para>EVERY ASSERTION IS ABOUT WHAT THE RUNNER DID - the launches it asked for, the order
///     it asked in, and the run it advanced - never about a session's own behaviour, which is the
///     session's business.</para></summary>
public class WorkflowRunnerTests
{
  /// <summary>A graph runner that records what it was asked and answers from a script.</summary>
  private sealed class FakeGraphRunner : IWorkflowGraphRunner
  {
    private readonly List<string> _calls = [];

    /// <summary>Held open so a test can observe a second advance arriving while the first is in
    ///     flight.</summary>
    public TaskCompletionSource? ResumeGate { get; set; }

    public IReadOnlyList<string> Calls => _calls;

    public Task<Result<bool>> StartAsync(int runId, CancellationToken ct = default) =>
        Record("start", runId, ct);

    public async Task<Result<bool>> ResumeAsync(int runId, CancellationToken ct = default)
    {
      _calls.Add($"resume {runId}");
      if (ResumeGate is { } gate)
      {
        await gate.Task.WaitAsync(ct).ConfigureAwait(true);
      }

      return Answer();
    }

    public Task<Result<bool>> PauseAsync(int runId, CancellationToken ct = default) =>
        Record("pause", runId, ct);

    public Task<Result<bool>> CancelAsync(int runId, CancellationToken ct = default) =>
        Record("cancel", runId, ct);

    public async IAsyncEnumerable<WorkflowGraphEvent> EventsAsync(int runId,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
      _ = runId;
      await Task.CompletedTask.ConfigureAwait(false);
      _ = ct;
      yield break;
    }

    private Task<Result<bool>> Record(string command, int runId, CancellationToken ct)
    {
      _ = ct;
      _calls.Add($"{command} {runId}");
      return Task.FromResult(Answer());
    }

    private static Result<bool> Answer() => Result.Success(true);
  }

  /// <summary>A store that reports two open runs, so a recovery is observed as the advances it
  ///     asked for rather than as a count.</summary>
  private sealed class OpenRunStore(WorkflowRunStatus status) : IWorkflowStore
  {
    public Task<Result<WorkflowDefinition>> CreateAsync(WorkflowDefinition draft,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowDefinition>> GetAsync(int id, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<WorkflowCatalog>> ListAsync(WorkflowRunStatus? status,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowDefinition>> UpdateAsync(WorkflowDefinition workflow,
        int expectedVersion, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<bool>> DeleteAsync(int id, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<WorkflowRun>> CreateRunAsync(WorkflowRun run,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowRun>> GetRunAsync(int id, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(Run(id, status)));

    public Task<Result<IReadOnlyList<WorkflowRun>>> ListRunsAsync(int workflowId,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<IReadOnlyList<WorkflowRun>>> ListOpenRunsAsync(
        CancellationToken ct = default) => Task.FromResult(
            Result.Success<IReadOnlyList<WorkflowRun>>([Run(4, status), Run(9, status)]));

    public Task<Result<WorkflowRun>> UpdateRunAsync(WorkflowRun run,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowNodeState>> RecordNodeAsync(int runId, WorkflowNodeState node,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<IReadOnlyList<WorkflowNodeState>>> ListNodeStatesAsync(int runId,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowStepState>> RecordStepAsync(int runId,
        WorkflowStepState recorded, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowJournal>> ReadJournalAsync(int runId,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowRunLogEntry>> AppendRunLogAsync(int runId, WorkflowRunLogEntry entry,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<IReadOnlyList<WorkflowRunLogEntry>>> ReadRunLogAsync(int runId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<WorkflowRunLogEntry>>([]));

    private static WorkflowRun Run(int id, WorkflowRunStatus status) =>
        WorkflowRun.New(1, 1, null) with
        {
          Id = id,
          Status = status,
          StartedAt = status == WorkflowRunStatus.Pending ? null : DateTimeOffset.UnixEpoch,
        };
  }

  /// <summary>A store whose every run carries one status, which is what decides whether an
  ///     advance starts it or resumes it.</summary>
  private sealed class FixedRunStore(WorkflowRunStatus status) : IWorkflowStore
  {
    public Task<Result<WorkflowDefinition>> CreateAsync(WorkflowDefinition draft,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowDefinition>> GetAsync(int id, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<WorkflowCatalog>> ListAsync(WorkflowRunStatus? status,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowDefinition>> UpdateAsync(WorkflowDefinition workflow,
        int expectedVersion, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<bool>> DeleteAsync(int id, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<WorkflowRun>> CreateRunAsync(WorkflowRun run,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowRun>> GetRunAsync(int id, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(WorkflowRun.New(1, 1, null) with
        {
          Id = id,
          Status = status,
          StartedAt = status == WorkflowRunStatus.Pending ? null : DateTimeOffset.UnixEpoch,
        }));

    public Task<Result<IReadOnlyList<WorkflowRun>>> ListRunsAsync(int workflowId,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<IReadOnlyList<WorkflowRun>>> ListOpenRunsAsync(
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<WorkflowRun>>([]));

    public Task<Result<WorkflowRun>> UpdateRunAsync(WorkflowRun run,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowNodeState>> RecordNodeAsync(int runId, WorkflowNodeState node,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<IReadOnlyList<WorkflowNodeState>>> ListNodeStatesAsync(int runId,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowStepState>> RecordStepAsync(int runId,
        WorkflowStepState recorded, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowJournal>> ReadJournalAsync(int runId,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowRunLogEntry>> AppendRunLogAsync(int runId, WorkflowRunLogEntry entry,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<IReadOnlyList<WorkflowRunLogEntry>>> ReadRunLogAsync(int runId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<WorkflowRunLogEntry>>([]));
  }

  /// <summary>A settlement observer that answers from a script rather than from a stream.
  ///     </summary>
  private sealed class FakeSettlement : ISessionSettlementObserver
  {
    /// <summary>How every wait settles.</summary>
    public WorkflowNodeStatus Status { get; set; } = WorkflowNodeStatus.Succeeded;

    /// <summary>Every session this observer was asked to wait for.</summary>
    public List<AgentId> Waited { get; } = [];

    public Task<Result<WorkflowSessionOutcome>> AwaitAsync(AgentId sessionId,
        CancellationToken ct = default)
    {
      _ = ct;
      Waited.Add(sessionId);
      return Task.FromResult(Result.Success(
          WorkflowSessionOutcome.Of(sessionId.ToString(), Status, "the node's report")));
    }
  }

  private static WorkflowRunner Runner(FakeGraphRunner graph, FakeSettlement settled,
      WorkflowOwnerCarrier carrier, List<(string Brief, string Label)> launches,
      AgentId? launched = null, IWorkflowStore? store = null)
  {
    AgentId session = launched ?? AgentId.NewId();
    return new WorkflowRunner(graph, store ?? new FixedRunStore(WorkflowRunStatus.Pending),
        carrier,
        (brief, label) =>
        {
          launches.Add((brief, label));
          return Task.FromResult(Result.Success(session));
        },
        settled);
  }

  /// <summary>The tab installs the runner that PERFORMS workflow work as its container's owner,
  ///     never the delegating runner it resolves.
  ///     <para>THE ASSERTION IS IDENTITY, because the failure it prevents is a crash. A
  ///     container's IWorkflowGraphRunner answers with the installed owner's runner, so
  ///     installing that instance as the owner makes every command resolve back to itself and
  ///     recurse until the stack is gone - a process death no assertion can observe afterwards.
  ///     </para></summary>
  [Fact]
  [Trait("Category", "Process")]
  public async Task AttachingTheTab_InstallsThePerformingRunnerAsTheOwner()
  {
    using TestAppDatabase db = TestAppDatabase.Create();
    AgentSettings settings = new(
        new OpenRouterSettings("sk-or-test", new Uri("https://openrouter.test")),
        new AgentRunOptions(null, 2));
    using ServiceProvider services = new ServiceCollection()
        .AddEThangAgentCore(settings, Providers.OpenRouter,
            ModelConfig.Create("test/model", 512, 0.5f, 8192).Value!,
            new AgentHostOptions(FixedWorkspaceContext.ForPath("app"), new UnrootedPathResolver()),
            db.Database)
        .BuildServiceProvider();
    AgentSession session = new(services, AgentId.NewId(),
        services.GetRequiredService<Conversation>(),
        services.GetRequiredService<SendMessageCommandHandler>(),
        services.GetRequiredService<RootSessionLifecycle>(),
        services.GetRequiredService<ModelConfig>(), "C:\\app", Providers.OpenRouter,
        services.GetRequiredService<IAgentInbox>(), services.GetRequiredService<IAgentRuntime>());

    MainViewModel shell = await MainViewModel.ForPrebuiltSessionAsync(session)
        .ConfigureAwait(true);

    WorkflowOwnerCarrier carrier = services.GetRequiredService<WorkflowOwnerCarrier>();
    Assert.NotNull(carrier.Owner);
    Assert.Same(services.GetRequiredService<WorkflowChangePublisher>(), carrier.Owner.Runner);
    Assert.NotSame(services.GetRequiredService<IWorkflowGraphRunner>(), carrier.Owner.Runner);
    Assert.NotNull(shell);
  }

  /// <summary>A run the model starts is PERFORMED by the tab that owns the cell, through the
  ///     real stack and the real handover.
  ///     <para>THE MODEL'S TURN RUNS IN A CONVERSATION HOST, which owns no cell, so its start is
  ///     handed over: the fact is published and the run is left Pending. The tab that owns the
  ///     cell is the only thing that can perform it. This is the path the smoke test found
  ///     broken - the advance only ever resumed, so a handed-over run was never started and the
  ///     model was told it had started.</para>
  ///     <para>NOTHING NARROWER CATCHES IT: the provider's own test refuses to start a run, and
  ///     the wiring test installs an owner by hand and starts the run itself, so both stay green
  ///     while the production sequence does nothing.</para></summary>
  [Fact]
  [Trait("Category", "Process")]
  public async Task AHandedOverStart_IsPerformedByTheTab_AndReachesItsEnd()
  {
    using TestAppDatabase db = TestAppDatabase.Create();
    AgentSettings settings = new(
        new OpenRouterSettings("sk-or-test", new Uri("https://openrouter.test")),
        new AgentRunOptions(null, 2));
    using ServiceProvider services = new ServiceCollection()
        .AddEThangAgentCore(settings, Providers.OpenRouter,
            ModelConfig.Create("test/model", 512, 0.5f, 8192).Value!,
            new AgentHostOptions(FixedWorkspaceContext.ForPath("app"), new UnrootedPathResolver()),
            db.Database)
        .BuildServiceProvider();
    WorkflowCapabilityProvider provider = services.GetRequiredService<WorkflowCapabilityProvider>();
    IWorkflowStore store = services.GetRequiredService<IWorkflowStore>();
    CancellationToken ct = TestContext.Current.CancellationToken;

    // The script is two deterministic steps, so the run reaches its end without launching a
    // session: the act under test is the advance, not a step's work.
    const string Script = """
        var greeting = Workflow.Step("set_one", () => "hello");
        Workflow.Step("say_it", () => Workflow.Log(greeting));
        return greeting;
        """;
    CapabilityDomain.CapabilityInvocationResult created = await provider.InvokeAsync("create",
        System.Text.Json.JsonSerializer.Serialize(new { name = "probe", script = Script }), ct)
        .ConfigureAwait(true);
    Assert.False(created.IsError, created.Content);
    int workflowId = int.Parse(created.Content.Split('#')[1], CultureInfo.InvariantCulture);

    // THE HOST'S SHAPE: no owner is installed, so the start is handed over rather than performed.
    CapabilityDomain.CapabilityInvocationResult started = await provider.InvokeAsync("start",
        System.Text.Json.JsonSerializer.Serialize(new { id = workflowId }), ct).ConfigureAwait(true);
    Assert.False(started.IsError, started.Content);
    int runId = int.Parse(started.Content.Split('#')[1].Split(' ')[0], CultureInfo.InvariantCulture);
    Result<WorkflowRun> handedOver = await store.GetRunAsync(runId, ct).ConfigureAwait(true);
    Assert.True(handedOver.IsSuccess, handedOver.Error?.Message);
    Assert.Equal(WorkflowRunStatus.Pending, handedOver.Value.Status);

    // THE TAB THAT OWNS THE CELL: the runner the shell builds, over the container's own seams.
    WorkflowChangePublisher publisher = services.GetRequiredService<WorkflowChangePublisher>();
    WorkflowRunner runner = new(publisher, store,
        services.GetRequiredService<WorkflowOwnerCarrier>(),
        (_, _) => Task.FromResult(Result.Success(AgentId.NewId())), new FakeSettlement());
    List<WorkflowGraphEvent> facts = [];
    Task collect = Task.Run(async () =>
    {
      await foreach (WorkflowGraphEvent fact in publisher.EventsAsync(runId, ct)
          .ConfigureAwait(false))
      {
        facts.Add(fact);
      }
    }, ct);

    // THE ADVANCE THE HANDOVER FACT TRIGGERS: this is the act under test.
    bool advanced = await runner.AdvanceAsync(runId, "started", ct).ConfigureAwait(true);
    Assert.True(advanced, "the tab must perform a handed-over start");
    await collect.WaitAsync(TestCeiling.Value, ct).ConfigureAwait(true);
    await publisher.WhenRecordedAsync(runId, ct).ConfigureAwait(true);

    Assert.Contains(facts, fact => fact.Kind == WorkflowGraphEventKind.RunCompleted);
    Result<WorkflowRun> settled = await store.GetRunAsync(runId, ct).ConfigureAwait(true);
    Assert.True(settled.IsSuccess, settled.Error?.Message);
    Assert.Equal(WorkflowRunStatus.Completed, settled.Value.Status);
    Assert.False(string.IsNullOrWhiteSpace(settled.Value.ScriptFingerprint),
        "a completed run carries the fingerprint a resume compares against");
  }

  /// <summary>STARTING A RUN RETIRES NOTHING. The author's chat stays open and usable: the run's
  ///     sessions are agents it launched, not successors that replace it, and a start that ended
  ///     the authoring session made the agent that started a workflow uninteractable.</summary>
  [Fact]
  public async Task Start_LeavesTheAuthorsSessionAlone()
  {
    FakeGraphRunner graph = new();
    WorkflowRunner runner = Runner(graph, new FakeSettlement(), new WorkflowOwnerCarrier(), []);

    Result<bool> started = await runner.StartAsync(1, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.True(started.IsSuccess, started.Error?.Message);
    Assert.Equal(["start 1"], graph.Calls);
  }

  /// <summary>A WORKFLOW NODE'S SESSION IS A SIBLING, so a node launched while the author's turn is
  ///     still running is not refused for busyness.
  ///     <para>THE BUSY REFUSAL EXISTS FOR A LAUNCH THAT REPLACES A CELL: replacing one tears its
  ///     running turn down mid-stream. A node replaces nothing, so the turn it arrives beside is
  ///     not a reason to refuse it - and refusing it would stall a run whose author is, by
  ///     definition, still inside the turn that started it.</para>
  ///     <para>THE AUTHOR IS THE ASSERTION: its cell keeps its container and its live outline
  ///     while the node's session arrives beside it.</para></summary>
  [Fact]
  [Trait("Category", "Process")]
  public async Task NodeLaunch_IsNotRefusedWhileTheAuthorsTurnRuns()
  {
    using TestAppDatabase db = TestAppDatabase.Create();
    AgentSettings settings = new(
        new OpenRouterSettings("sk-or-test", new Uri("https://openrouter.test")),
        new AgentRunOptions(null, 2));
    using ServiceProvider services = new ServiceCollection()
        .AddEThangAgentCore(settings, Providers.OpenRouter,
            ModelConfig.Create("test/model", 512, 0.5f, 8192).Value!,
            new AgentHostOptions(FixedWorkspaceContext.ForPath("app"), new UnrootedPathResolver()),
            db.Database)
        .BuildServiceProvider();
    AgentSession session = new(services, AgentId.NewId(),
        services.GetRequiredService<Conversation>(),
        services.GetRequiredService<SendMessageCommandHandler>(),
        services.GetRequiredService<RootSessionLifecycle>(),
        services.GetRequiredService<ModelConfig>(), "C:\\app", Providers.OpenRouter,
        services.GetRequiredService<IAgentInbox>(), services.GetRequiredService<IAgentRuntime>());
    MainViewModel shell = await MainViewModel.ForPrebuiltSessionAsync(session).ConfigureAwait(true);
    AgentTabViewModel tab = Assert.Single(shell.Tabs);
    AgentCellViewModel author = Assert.Single(tab.Cells);
    author.ViewModel.IsBusy = true;

    // The node's session never settles here - the subject is the LAUNCH, not the node's work -
    // so the wait is cancelled once the cell has arrived.
    using CancellationTokenSource stop = new();
    Task<Result<WorkflowSessionOutcome>> node = tab.WorkflowRunner!.RunAsync(
        WorkflowSessionRequest.New("do the node", "node", null, 1), stop.Token);
    await WaitUntilAsync(() => tab.Snapshot().Length == 2, stop.Token).ConfigureAwait(true);
    await stop.CancelAsync().ConfigureAwait(true);
    _ = await node.ConfigureAwait(true);

    Assert.Same(author, tab.Cells[0]);
    Assert.True(author.Container is not null, "the author keeps its container");
    Assert.False(author.IsFinished, "the author's card is not finished by a node's launch");
    Assert.Equal("node", tab.Cells[1].Label);
  }

  /// <summary>Waits for a condition the test states, bounded by the ceiling so a condition that
  ///     never holds fails instead of hanging.</summary>
  /// <param name="condition">What the test is waiting for.</param>
  /// <param name="ct">Cancellation.</param>
  private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
  {
    DateTime deadline = DateTime.UtcNow + TestCeiling.Value;
    while (!condition())
    {
      if (DateTime.UtcNow > deadline)
      {
        throw new InvalidOperationException("the condition did not hold within the ceiling.");
      }

      await Task.Delay(TimeSpan.FromMilliseconds(20), ct).ConfigureAwait(true);
    }
  }

  [Fact]
  public void ConstructingTheRunner_InstallsTheTabAsTheContainersOwner()
  {
    FakeGraphRunner graph = new();
    WorkflowOwnerCarrier carrier = new();

    WorkflowRunner runner = Runner(graph, new FakeSettlement(), carrier, []);

    Assert.NotNull(carrier.Owner);
    Assert.Same(graph, carrier.Owner.Runner);
    runner.Detach();
    Assert.Null(carrier.Owner);
  }

  /// <summary>A HANDED-OVER START IS PERFORMED, not merely recorded.
  ///     <para>A container that owns no cell - every conversation host - publishes the start and
  ///     answers; the tab that owns the cell is what must perform it. The fact the handover
  ///     publishes carries the tag 'started', and the run is still Pending when it arrives, so an
  ///     advance that only resumed would leave the run untouched for ever: a start that reports
  ///     success and executes nothing.</para></summary>
  [Fact]
  public async Task Advance_StartsTheRun_WhenTheHandoverFactSaysStarted()
  {
    FakeGraphRunner graph = new();
    WorkflowRunner runner = Runner(graph, new FakeSettlement(), new WorkflowOwnerCarrier(), []);

    bool advanced = await runner.AdvanceAsync(7, "started",
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(advanced);
    Assert.Equal(["start 7"], graph.Calls);
  }

  /// <summary>A run left open by a process that missed its handover is performed when a tab
  ///     opens, which is what makes a start survive the app closing.
  ///     <para>THE FACT IS EPHEMERAL, THE RUN IS DURABLE. A start published while no cell-owning
  ///     process was listening leaves the run Pending with nothing to wake it, so the tab asks
  ///     the record what this workspace left open rather than trusting that every fact arrived.
  ///     </para></summary>
  [Fact]
  public async Task RecoverOpenRuns_StartsEveryRunTheWorkspaceLeftPending()
  {
    FakeGraphRunner graph = new();
    OpenRunStore store = new(WorkflowRunStatus.Pending);
    WorkflowRunner runner = Runner(graph, new FakeSettlement(), new WorkflowOwnerCarrier(), [],
        store: store);

    await runner.RecoverOpenRunsAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Equal(["start 4", "start 9"], graph.Calls);
  }

  /// <summary>A run the workspace left FAILED is continued when a tab opens, not left behind.
  ///     <para>A FAILED RUN IS UNFINISHED WORK. Its journal records what settled before it stopped,
  ///     so resuming it continues from there - and a workspace that ignored it would leave a run
  ///     nothing can pick up again.</para></summary>
  [Fact]
  public async Task RecoverOpenRuns_ResumesEveryRunTheWorkspaceLeftFailed()
  {
    FakeGraphRunner graph = new();
    OpenRunStore store = new(WorkflowRunStatus.Failed);
    WorkflowRunner runner = Runner(graph, new FakeSettlement(), new WorkflowOwnerCarrier(), [],
        store: store);

    await runner.RecoverOpenRunsAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Equal(["resume 4", "resume 9"], graph.Calls);
  }

  /// <summary>A handed-over CANCEL cancels the run, and never starts it.
  ///     <para>THE RUN IS STILL PENDING when a cancel is handed over - the process that owned no
  ///     cell never started it - so a runner that decided from the run's status alone would read
  ///     Pending and START the very run the user asked to stop. The tag is the command, and this
  ///     is the assertion that keeps it one.</para></summary>
  [Fact]
  public async Task Advance_CancelsTheRun_WhenTheHandoverFactSaysCancel()
  {
    FakeGraphRunner graph = new();
    WorkflowRunner runner = Runner(graph, new FakeSettlement(), new WorkflowOwnerCarrier(), []);

    bool advanced = await runner.AdvanceAsync(7, WorkflowRunner.CancelTag,
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(advanced);
    Assert.Equal(["cancel 7"], graph.Calls);
  }

  /// <summary>A handed-over PAUSE pauses the run, and never starts it.</summary>
  [Fact]
  public async Task Advance_PausesTheRun_WhenTheHandoverFactSaysPause()
  {
    FakeGraphRunner graph = new();
    WorkflowRunner runner = Runner(graph, new FakeSettlement(), new WorkflowOwnerCarrier(), []);

    bool advanced = await runner.AdvanceAsync(7, WorkflowRunner.PauseTag,
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(advanced);
    Assert.Equal(["pause 7"], graph.Calls);
  }

  [Fact]
  public async Task Advance_RunsOnce_WhenTwoFactsArriveTogether()
  {
    // Two facts for one run advance it ONCE: the second finds the first still in flight and
    // returns without resuming, which is what keeps a settle fact and a resume fact from
    // executing the document twice.
    // A RUNNING run, so the first advance is a resume: a Pending run would be started instead,
    // and a start that has already returned is not what the second fact must be refused by.
    FakeGraphRunner graph = new() { ResumeGate = new TaskCompletionSource() };
    WorkflowRunner runner = Runner(graph, new FakeSettlement(), new WorkflowOwnerCarrier(), [],
        store: new FixedRunStore(WorkflowRunStatus.Running));

    Task<bool> first = runner.AdvanceAsync(7, "node",
        TestContext.Current.CancellationToken);
    bool second = await runner.AdvanceAsync(7, "node",
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    graph.ResumeGate.SetResult();
    bool firstResult = await first.ConfigureAwait(true);

    Assert.False(second, "the second advance must not resume a run already advancing");
    Assert.True(firstResult);
    _ = Assert.Single(graph.Calls);
  }

  [Fact]
  public async Task Run_LaunchesOneSessionCarryingTheNodesBrief_AndAnswersItsOutcome()
  {
    FakeGraphRunner graph = new();
    FakeSettlement settled = new();
    List<(string Brief, string Label)> launches = [];
    WorkflowRunner runner = Runner(graph, settled, new WorkflowOwnerCarrier(), launches);

    Result<WorkflowSessionOutcome> outcome = await runner.RunAsync(
        WorkflowSessionRequest.New("score the pull request", "ask", null, 1),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    (string brief, string label) = Assert.Single(launches);
    Assert.Equal("score the pull request", brief);
    Assert.Equal("ask", label);
    Assert.True(outcome.IsSuccess, outcome.Error?.Message);
    Assert.Equal(WorkflowNodeStatus.Succeeded, outcome.Value.Status);
    Assert.Equal("the node's report", outcome.Value.Report);
    _ = Assert.Single(settled.Waited);
  }

  [Fact]
  public async Task Run_AnswersTheRefusal_WhenTheLaunchIsRefused()
  {
    FakeGraphRunner graph = new();
    WorkflowRunner runner = new(graph, new FixedRunStore(WorkflowRunStatus.Pending),
        new WorkflowOwnerCarrier(),
        (_, _) => Task.FromResult(Result.Failure<AgentId>(new DomainError("TurnBusy",
            "a turn is running in that tab."))),
        new FakeSettlement());

    Result<WorkflowSessionOutcome> outcome = await runner.RunAsync(
        WorkflowSessionRequest.New("do it", "ask", null, 1),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.False(outcome.IsSuccess);
    Assert.Equal("TurnBusy", outcome.Error.Code);
  }

  [Fact]
  public async Task Run_AnswersAFailedOutcome_WhenTheSessionFails()
  {
    FakeGraphRunner graph = new();
    FakeSettlement settled = new() { Status = WorkflowNodeStatus.Failed };
    WorkflowRunner runner = Runner(graph, settled, new WorkflowOwnerCarrier(), []);

    Result<WorkflowSessionOutcome> outcome = await runner.RunAsync(
        WorkflowSessionRequest.New("do it", "ask", null, 1),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(outcome.IsSuccess, "a session that ran and failed is a successful call");
    Assert.False(outcome.Value.IsSuccess);
    Assert.Equal(WorkflowNodeStatus.Failed, outcome.Value.Status);
  }
}
