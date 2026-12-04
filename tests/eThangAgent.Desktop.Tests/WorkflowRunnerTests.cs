using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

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
      AgentId? launched = null)
  {
    AgentId session = launched ?? AgentId.NewId();
    return new WorkflowRunner(graph, gate: null, carrier,
        (brief, label) =>
        {
          launches.Add((brief, label));
          return Task.FromResult(Result.Success(session));
        },
        settled,
        _ => Task.CompletedTask);
  }

  [Fact]
  public async Task Start_EndsTheAuthorsTurnBeforeItStartsTheRun()
  {
    // The author's turn is still running when the start fact arrives - the model issued the
    // start from inside it - so a start that did not wait would put the run's first session on a
    // tree a live turn is still writing. The ORDER is the assertion.
    FakeGraphRunner graph = new();
    List<string> order = [];
    AgentId author = AgentId.NewId();
    WorkflowRunner runner = new(graph, gate: null, new WorkflowOwnerCarrier(),
        (_, _) => Task.FromResult(Result.Success(AgentId.NewId())), new FakeSettlement(),
        sessionId =>
        {
          order.Add("retire " + sessionId);
          order.Add("start");
          return Task.CompletedTask;
        });

    _ = await runner.StartAsync(1, author, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Equal(["retire " + author, "start"], order);
    Assert.Contains("start 1", graph.Calls);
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

  [Fact]
  public async Task Advance_RunsOnce_WhenTwoFactsArriveTogether()
  {
    // Two facts for one run advance it ONCE: the second finds the first still in flight and
    // returns without resuming, which is what keeps a settle fact and a resume fact from
    // executing the document twice.
    FakeGraphRunner graph = new() { ResumeGate = new TaskCompletionSource() };
    WorkflowRunner runner = Runner(graph, new FakeSettlement(), new WorkflowOwnerCarrier(), []);

    Task<bool> first = runner.AdvanceAsync(7, TestContext.Current.CancellationToken);
    bool second = await runner.AdvanceAsync(7, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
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
    WorkflowRunner runner = new(graph, gate: null, new WorkflowOwnerCarrier(),
        (_, _) => Task.FromResult(Result.Failure<AgentId>(new DomainError("TurnBusy",
            "a turn is running in that tab."))),
        new FakeSettlement(), _ => Task.CompletedTask);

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
