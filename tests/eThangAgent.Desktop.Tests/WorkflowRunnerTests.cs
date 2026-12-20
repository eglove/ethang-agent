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
using eThangAgent.Workflow.ACL;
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
  /// <summary>The value of a successful result, or a failure naming the error - so a test that
  ///     seeded its fixture wrong fails on the seed rather than on a null dereference.</summary>
  private static T Must<T>(Result<T> result)
  {
    Assert.True(result.IsSuccess, result.Error?.Message ?? "expected a successful call");
    return result.Value;
  }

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
        (brief, label, _) =>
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
        (_, _, _) => Task.FromResult(Result.Success(AgentId.NewId())), new FakeSettlement());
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

  /// <summary>OPENING A WORKSPACE PERFORMS NOTHING. A run the workspace left behind - Pending from
  ///     a handover nobody heard, Failed from a fault, or Running from a process that closed - is
  ///     left exactly where it is, and the user decides when it continues.
  ///     <para>THE RUN IS THE ASSERTION, not a count of calls. A start or a resume moves the run
  ///     and drives it, so a run still Pending after the tab is attached is a run nothing
  ///     performed - and the second read is what gives a fire-and-forget recovery its chance to
  ///     be caught rather than merely missed.</para></summary>
  [Fact]
  [Trait("Category", "Process")]
  public async Task OpeningAWorkspace_PerformsNoRunTheWorkspaceLeftBehind()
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
    IWorkflowStore store = services.GetRequiredService<IWorkflowStore>();
    CancellationToken ct = TestContext.Current.CancellationToken;

    // A RUN THE WORKSPACE LEFT BEHIND, recorded directly: the subject is the open, not a start.
    WorkflowDefinition definition = Must(await store.CreateAsync(WorkflowDefinition.New("probe",
        "return 1;", null, null, null, DateTimeOffset.UnixEpoch), ct).ConfigureAwait(true));
    int runId = Must(await store.CreateRunAsync(
        WorkflowRun.New(definition.Id, definition.Version, null), ct).ConfigureAwait(true)).Id;

    MainViewModel shell = await MainViewModel.ForPrebuiltSessionAsync(session).ConfigureAwait(true);
    WorkflowScriptRunner driver = services.GetRequiredService<WorkflowScriptRunner>();

    // A SECOND READ, awaited: anything the attach started has had its own round trip.
    Result<WorkflowRun> after = await store.GetRunAsync(runId, ct).ConfigureAwait(true);
    Result<IReadOnlyList<WorkflowRunLogEntry>> log =
        await store.ReadRunLogAsync(runId, ct).ConfigureAwait(true);

    Assert.True(after.IsSuccess, after.Error?.Message);
    Assert.Equal(WorkflowRunStatus.Pending, after.Value.Status);
    Assert.Null(after.Value.StartedAt);
    Assert.False(driver.IsBeingDriven(runId), "nothing may drive a run the workspace left behind");
    // A START WRITES ITS OWN LOG LINE, so an empty log is the second durable proof that no
    // start happened - the status alone would read the same if a start had been attempted and
    // refused.
    Assert.True(log.IsSuccess, log.Error?.Message);
    Assert.Empty(log.Value);
    Assert.NotNull(shell);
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

  /// <summary>A WORKFLOW NODE'S SESSION RUNS IN THE BACKGROUND: it is started, it is observable,
  ///     and it opens NO CELL.
  ///     <para>THE GRID IS NOT A RUN LOG. A run may launch dozens of nodes, and a card per node
  ///     buries the agents the user is actually working with under work nobody asked to watch. The
  ///     run's own record says what each node did.</para>
  ///     <para>THE SESSION IS STILL REAL, and that is the other half: its turn must be resolvable
  ///     or the run hangs waiting for a settlement that no root session ever publishes. So the
  ///     assertion is both halves at once - no card, and the session reachable through the tab.
  ///     </para>
  ///     <para>NOTHING IS REFUSED FOR BUSYNESS EITHER. A node replaces no cell, so the author's
  ///     running turn is not a reason to refuse it.</para></summary>
  [Fact]
  [Trait("Category", "Process")]
  public async Task NodeLaunch_RunsInTheBackground_WithoutOpeningACell()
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
    // so the wait is cancelled once the session has been registered.
    using CancellationTokenSource stop = new();
    Task<Result<WorkflowSessionOutcome>> node = tab.LiveWorkflowRunner!.RunAsync(
        WorkflowSessionRequest.New("do the node", "node", null, 1), stop.Token);
    await WaitUntilAsync(() => tab.DetachedSessions().Length == 1, stop.Token).ConfigureAwait(true);
    await stop.CancelAsync().ConfigureAwait(true);
    _ = await node.ConfigureAwait(true);

    // NO CELL: the author is still the grid's only card.
    Assert.Same(author, Assert.Single(tab.Snapshot()));
    Assert.True(author.Container is not null, "the author keeps its container");
    Assert.False(author.IsFinished, "the author's card is not finished by a node's launch");

    // AND THE SESSION IS REGISTERED, which is what makes the run able to observe its turn.
    AgentSessionViewModel detached = Assert.Single(tab.DetachedSessions());
    Assert.Same(detached, tab.FindDetachedViewModel(new AgentId(detached.SessionId)));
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

  /// <summary>A node's model choice reaches the launcher: the runner hands the request's
  ///     choice to the shell's launch path, so the node's session runs under the choice the
  ///     script stated instead of inheriting the workspace's choice alone.</summary>
  [Fact]
  public async Task Run_PassesTheNodesModelChoice_ToTheLauncher()
  {
    FakeGraphRunner graph = new();
    List<ModelChoice?> launched = [];
    WorkflowRunner runner = new(graph, new FixedRunStore(WorkflowRunStatus.Pending),
        new WorkflowOwnerCarrier(),
        (_, _, choice) =>
        {
          launched.Add(choice);
          return Task.FromResult(Result.Success(AgentId.NewId()));
        },
        new FakeSettlement());
    ModelChoice choice = ModelChoice.Create(entries: [new ModelSelectionEntry("openai/gpt")],
        variant: ModelVariant.Nitro).Value!;

    Result<WorkflowSessionOutcome> outcome = await runner.RunAsync(
        WorkflowSessionRequest.New("do it", "ask", null, 1, choice),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(outcome.IsSuccess, outcome.IsSuccess ? string.Empty : outcome.Error.Message);
    Assert.Same(choice, Assert.Single(launched));
  }

  [Fact]
  public async Task Run_AnswersTheRefusal_WhenTheLaunchIsRefused()
  {
    FakeGraphRunner graph = new();
    WorkflowRunner runner = new(graph, new FixedRunStore(WorkflowRunStatus.Pending),
        new WorkflowOwnerCarrier(),
        (_, _, _) => Task.FromResult(Result.Failure<AgentId>(new DomainError("TurnBusy",
            "a turn is running in that tab."))),
        new FakeSettlement());

    Result<WorkflowSessionOutcome> outcome = await runner.RunAsync(
        WorkflowSessionRequest.New("do it", "ask", null, 1),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.False(outcome.IsSuccess);
    Assert.Equal("TurnBusy", outcome.Error.Code);
  }

  /// <summary>A START IN A TAB WHOSE FIRST SESSION WAS RETIRED IS PERFORMED BY A LIVE RUNNER.
  ///     <para>EVERY ROUTE THAT STARTS A SESSION RETIRES THE ONE IT SUPERSEDES and disposes its
  ///     container. A runner built from that container and kept afterwards executes every later
  ///     script on services that are gone: the engine resolves its capability registry and its
  ///     workspace per execution, so the run fails before its first step with 'Cannot access a
  ///     disposed object. Object name: IServiceProvider'.</para>
  ///     <para>THE RUN IS THE ASSERTION. A runner that was replaced performs the start and the run
  ///     reaches its end; one that was kept records a failure instead.</para></summary>
  [Fact]
  [Trait("Category", "Process")]
  public async Task AStart_AfterTheTabsFirstSessionWasRetired_IsPerformedByALiveRunner()
  {
    using TestAppDatabase db = TestAppDatabase.Create();
    AgentSettings settings = new(
        new OpenRouterSettings("sk-or-test", new Uri("https://openrouter.test")),
        new AgentRunOptions(null, 2));
    CancellationToken ct = TestContext.Current.CancellationToken;

    // THE TAB'S FIRST SESSION, and the runner the shell built over its container.
    using ServiceProvider first = ContainerOver(settings, db);
    AgentSession retired = SessionOver(first);
    MainViewModel shell = await MainViewModel.ForPrebuiltSessionAsync(retired).ConfigureAwait(true);
    AgentTabViewModel tab = Assert.Single(shell.Tabs);
    WorkflowRunner stale = Assert.IsType<WorkflowRunner>(tab.LiveWorkflowRunner);
    Assert.Same(first.GetRequiredService<WorkflowChangePublisher>(),
        first.GetRequiredService<WorkflowOwnerCarrier>().Owner?.Runner);

    // THE SUPERSEDE: the card is retired and the container disposed, exactly as a launch that
    // replaces this session does.
    Assert.Single(tab.Cells).RetireContainer();
    _ = await retired.TryDisposeContainerAsync().ConfigureAwait(true);
    _ = Assert.Throws<ObjectDisposedException>(first.GetRequiredService<IWorkflowStore>);
    Assert.Null(tab.LiveWorkflowRunner);

    // THE LIVE SESSION THE TAB NOW HOLDS, with its card, in the order the shell attaches them.
    using ServiceProvider second = ContainerOver(settings, db);
    AgentSession live = SessionOver(second);
    _ = tab.AddCell(live, new AgentSessionViewModel(
        static (_, _, _, _) => Task.FromResult(Result.Success("ack")),
        new RootSessionLifecycle(new TestFixtures.StubStore()),
        live.RootId,
        new Conversation(),
        modelId: "test/model",
        new AgentSessionViewModelOptions { WorkspaceRoot = live.WorkspaceRoot }));
    shell.AttachWorkflowRunner(live, tab);

    Assert.True(tab.LiveWorkflowRunner is not null,
        "the tab must replace the runner it built over the retired session's container: a kept "
        + "runner performs every later start on services that are gone.");
    WorkflowRunner runner = tab.LiveWorkflowRunner;
    Assert.NotSame(stale, runner);

    Assert.Same(second.GetRequiredService<WorkflowChangePublisher>(),
        second.GetRequiredService<WorkflowOwnerCarrier>().Owner?.Runner);

    // A RUN THE LIVE SESSION STARTS, performed by the tab that owns its cell.
    WorkflowCapabilityProvider provider = second.GetRequiredService<WorkflowCapabilityProvider>();
    IWorkflowStore store = second.GetRequiredService<IWorkflowStore>();
    CapabilityDomain.CapabilityInvocationResult created = await provider.InvokeAsync("create",
        System.Text.Json.JsonSerializer.Serialize(new { name = "probe", script = "return 1;" }), ct)
        .ConfigureAwait(true);
    Assert.False(created.IsError, created.Content);
    int workflowId = int.Parse(created.Content.Split('#')[1], CultureInfo.InvariantCulture);
    CapabilityDomain.CapabilityInvocationResult started = await provider.InvokeAsync("start",
        System.Text.Json.JsonSerializer.Serialize(new { id = workflowId }), ct).ConfigureAwait(true);
    Assert.False(started.IsError, started.Content);
    int runId = int.Parse(started.Content.Split('#')[1].Split(' ')[0], CultureInfo.InvariantCulture);

    _ = await runner.AdvanceAsync(runId, "started", ct).ConfigureAwait(true);
    await second.GetRequiredService<WorkflowChangePublisher>().WhenRecordedAsync(runId, ct)
        .ConfigureAwait(true);

    Result<WorkflowRun> settled = await store.GetRunAsync(runId, ct).ConfigureAwait(true);
    Assert.True(settled.IsSuccess, settled.Error?.Message);
    Assert.Equal(WorkflowRunStatus.Completed, settled.Value.Status);
  }

  /// <summary>A container over the test database, wired exactly as a workspace open wires one.
  ///     </summary>
  /// <param name="settings">The agent settings the container is built from.</param>
  /// <param name="db">The database the session's rows land in.</param>
  private static ServiceProvider ContainerOver(AgentSettings settings, TestAppDatabase db) =>
      new ServiceCollection()
          .AddEThangAgentCore(settings, Providers.OpenRouter,
              ModelConfig.Create("test/model", 512, 0.5f, 8192).Value!,
              new AgentHostOptions(FixedWorkspaceContext.ForPath("app"), new UnrootedPathResolver()),
              db.Database)
          .BuildServiceProvider();

  /// <summary>A session over <paramref name="services"/>, the shape the shell opens.
  ///     </summary>
  /// <param name="services">The container the session resolves its seams from.</param>
  private static AgentSession SessionOver(ServiceProvider services) =>
      new(services, AgentId.NewId(),
          services.GetRequiredService<Conversation>(),
          services.GetRequiredService<SendMessageCommandHandler>(),
          services.GetRequiredService<RootSessionLifecycle>(),
          services.GetRequiredService<ModelConfig>(), "C:\\app", Providers.OpenRouter,
          services.GetRequiredService<IAgentInbox>(), services.GetRequiredService<IAgentRuntime>());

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
