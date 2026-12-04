using eThangAgent.Roslyn.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Workflow.ACL.Tests;

/// <summary>Proves the replay contract: a call recorded as succeeded answers from the journal
///     without running its body, a call recorded as failed runs again, and a fan-out records each
///     item so a resume re-runs only what has no outcome.
///     <para>EVERY CASE COUNTS ITS BODY INVOCATIONS. The contract is about what does NOT run, so a
///     test that only checked the returned value would pass over a replay that re-ran everything.
///     </para></summary>
public class WorkflowReplayEngineTests
{
  private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;

  [Fact]
  public async Task Step_ReturnsItsBodysValue()
  {
    Harness harness = new();
    object? value = await harness.StepAsync("one", () => 42);

    Assert.Equal(42, value);
    Assert.Equal(1, harness.BodyRuns);
    Assert.True(harness.Engine.Journal.IsReplayable("one"));
  }

  [Fact]
  public async Task Step_OnReplay_ReturnsTheRecordedValueAndDoesNotRunTheBody()
  {
    Harness harness = new();
    _ = await harness.StepAsync("one", () => 42);

    // A SECOND ENGINE OVER THE JOURNAL THE FIRST ONE WROTE is what a resume is.
    Harness resumed = harness.Resume();
    object? value = await resumed.StepAsync("one",
        () => throw new InvalidOperationException("the body must not run on a replay"));

    Assert.Equal(0, resumed.BodyRuns);
    RecordedValue recorded = Assert.IsType<RecordedValue>(value);
    Assert.Equal("42", recorded.Json);
  }

  [Fact]
  public async Task Step_RecordedAsFailed_RunsAgainOnResume()
  {
    Harness harness = new();
    _ = await Assert.ThrowsAsync<InvalidOperationException>(
        () => harness.StepAsync("one", () => throw new InvalidOperationException("the first attempt failed")));
    Assert.True(harness.Engine.Journal.Find("one")!.IsFailed);

    Harness resumed = harness.Resume();
    object? value = await resumed.StepAsync("one", () => "repaired");

    Assert.Equal(1, resumed.BodyRuns);
    Assert.Equal("repaired", value);
    Assert.True(resumed.Engine.Journal.IsReplayable("one"));
  }

  [Fact]
  public async Task Agent_LaunchesExactlyOneSessionPerId()
  {
    Harness harness = new();
    string report = await harness.Engine.AgentAsync("ask", "do the work", null, null,
        TestContext.Current.CancellationToken);

    Assert.Equal("the session report", report);
    Assert.Equal("do the work", Assert.Single(harness.Sessions.Requests).Prompt);
  }

  [Fact]
  public async Task Agent_OnReplay_DoesNotLaunchASecondSession()
  {
    Harness harness = new();
    _ = await harness.Engine.AgentAsync("ask", "do the work", null, null,
        TestContext.Current.CancellationToken);
    int launched = harness.Sessions.Requests.Count;

    Harness resumed = harness.Resume();
    string report = await resumed.Engine.AgentAsync("ask", "do the work", null, null,
        TestContext.Current.CancellationToken);

    Assert.Equal("the session report", report);
    Assert.Equal(launched, resumed.Sessions.Requests.Count);
  }

  [Fact]
  public async Task Parallel_PreservesInputOrder_RegardlessOfCompletionOrder()
  {
    Harness harness = new();

    // The FIRST item waits longest, so a fan-out that reported completion order would answer
    // reversed.
    TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    IReadOnlyList<int> results = await harness.Engine.ParallelAsync<int, int>("fan", [0, 1, 2],
        async (item, index) =>
        {
          if (index == 0)
          {
            await release.Task.ConfigureAwait(false);
          }
          else
          {
            _ = release.TrySetResult();
          }

          return item * 10;
        }, 3, TestContext.Current.CancellationToken);

    Assert.Equal([0, 10, 20], results);
  }

  [Fact]
  public async Task Parallel_FailsTheRun_WhenAnItemFails()
  {
    Harness harness = new();
    InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
        harness.Engine.ParallelAsync<int, int>("fan", [0, 1, 2],
            (item, _) => item == 1
                ? throw new InvalidOperationException("item one broke")
                : Task.FromResult(item), 3, TestContext.Current.CancellationToken));

    Assert.Contains("item 1", failure.Message, StringComparison.Ordinal);
    Assert.Contains("item one broke", failure.Message, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ParallelSettled_Completes_WhenAnItemFails_CarryingEachOutcome()
  {
    Harness harness = new();
    IReadOnlyList<WorkflowItemOutcome<int>> outcomes =
        await harness.Engine.ParallelSettledAsync<int, int>("fan", [0, 1, 2],
            (item, _) => item == 1
                ? throw new InvalidOperationException("item one broke")
                : Task.FromResult(item * 10), 3, TestContext.Current.CancellationToken);

    Assert.Equal(3, outcomes.Count);
    Assert.Equal(0, outcomes[0].Value);
    Assert.Equal("item one broke", outcomes[1].Error);
    Assert.Equal(20, outcomes[2].Value);
    Assert.True(harness.Engine.Journal.IsReplayable("fan"));
  }

  [Fact]
  public async Task ParallelSettled_EveryItemFailing_StillCompletes()
  {
    Harness harness = new();
    IReadOnlyList<WorkflowItemOutcome<int>> outcomes =
        await harness.Engine.ParallelSettledAsync<int, int>("fan", [0, 1],
            (item, _) => throw new InvalidOperationException("item " + item + " broke"),
            2, TestContext.Current.CancellationToken);

    Assert.Equal(2, outcomes.Count);
    Assert.All(outcomes, outcome => Assert.False(outcome.IsSuccess));
  }

  [Fact]
  public async Task Parallel_HonoursMaxConcurrency()
  {
    Harness harness = new();
    int peak = 0;
    int inFlight = 0;
    _ = await harness.Engine.ParallelAsync<int, int>("fan", [0, 1, 2, 3, 4, 5],
        async (item, _) =>
        {
          // Named decision (S1854): the returned previous value is not read; the call is made
          // for its effect on the counter, and IDE0058 requires the discard.
#pragma warning disable S1854 // Remove this useless assignment to local variable
          int now = Interlocked.Increment(ref inFlight);
          int seen;
          while (now > (seen = Volatile.Read(ref peak)))
          {
            _ = Interlocked.CompareExchange(ref peak, now, seen);
          }

          await Task.Yield();
          _ = Interlocked.Decrement(ref inFlight);
#pragma warning restore S1854 // Remove this useless assignment to local variable
          return item;
        }, 2, TestContext.Current.CancellationToken);

    Assert.InRange(peak, 1, 2);
  }

  [Fact]
  public async Task ParallelSettled_OnResume_RunsOnlyTheItemsWithNoRecordedOutcome()
  {
    Harness harness = new();
    List<int> firstRun = [];
    _ = await harness.Engine.ParallelSettledAsync<int, int>("fan", [0, 1, 2],
        (item, _) =>
        {
          firstRun.Add(item);
          return Task.FromResult(item * 10);
        }, 3, TestContext.Current.CancellationToken);

    // A RESUME WITH A NARROWER INPUT is the shape a repaired fan-out takes: the items whose
    // outcome is recorded are answered from the journal, and only the new one runs.
    Harness resumed = harness.Resume();
    List<int> secondRun = [];
    IReadOnlyList<WorkflowItemOutcome<int>> outcomes =
        await resumed.Engine.ParallelSettledAsync<int, int>("fan", [0, 1, 2],
            (item, _) =>
            {
              secondRun.Add(item);
              return Task.FromResult(item * 10);
            }, 3, TestContext.Current.CancellationToken);

    // EXECUTION ORDER IS NOT A CONTRACT - the items run concurrently - so the first run is
    // compared as a set. What IS a contract is that nothing ran a second time and the results came
    // back in input order.
    Assert.Equal([0, 1, 2], [.. firstRun.Order()]);
    Assert.Empty(secondRun);
    Assert.Equal([0, 10, 20], [.. outcomes.Select(outcome => outcome.Value)]);
  }

  [Fact]
  public async Task ParallelSettled_OnResume_RunsAnItemThatNeverSettled()
  {
    Harness harness = new();
    _ = await harness.Engine.ParallelSettledAsync<int, int>("fan", [0, 1],
        (item, _) => Task.FromResult(item * 10), 2, TestContext.Current.CancellationToken);

    Harness resumed = harness.Resume();
    List<int> ran = [];
    IReadOnlyList<WorkflowItemOutcome<int>> outcomes =
        await resumed.Engine.ParallelSettledAsync<int, int>("fan", [0, 1, 2],
            (item, _) =>
            {
              ran.Add(item);
              return Task.FromResult(item * 10);
            }, 3, TestContext.Current.CancellationToken);

    // ONLY THE ITEM WITH NO RECORDED OUTCOME RAN, and the recorded items kept their values.
    Assert.Equal([2], ran);
    Assert.Equal(0, outcomes[0].Value);
    Assert.Equal(10, outcomes[1].Value);
    Assert.Equal(20, outcomes[2].Value);
  }

  /// <summary>One run's replay engine over an in-memory journal, plus the counter that makes
  ///     'did the body run' observable.</summary>
  private sealed class Harness
  {
    private readonly InMemoryJournalStore _store;
    private int _bodyRuns;

    public Harness() => _store = new InMemoryJournalStore();

    private Harness(Harness previous)
    {
      _store = previous._store;
      Sessions = previous.Sessions;
    }

    public FakeWorkflowSessionRunner Sessions { get; } = new() { Report = "the session report" };

    public int BodyRuns => Volatile.Read(ref _bodyRuns);

    public WorkflowReplayEngine Engine => new(1, _store.Journal, _store, Sessions, null, null, () => At);

    /// <summary>Runs one step whose body counts its own invocation, so a replay that skipped the
    ///     body is visible as a counter that did not move.</summary>
    /// <param name="id">The step id.</param>
    /// <param name="body">What the step produces.</param>
    public Task<object?> StepAsync(string id, Func<object?> body) =>
        Engine.StepAsync(id, () =>
        {
          _ = Interlocked.Increment(ref _bodyRuns);
          return Task.FromResult(body());
        }, TestContext.Current.CancellationToken);

    /// <summary>A second harness over the journal the first one wrote, which is what a resume is.
    ///     </summary>
    public Harness Resume() => new(this);
  }

  /// <summary>A store that keeps the journal in memory and nothing else, so a test observes the
  ///     replay engine rather than the database.</summary>
  private sealed class InMemoryJournalStore : IWorkflowStore
  {
    public WorkflowJournal Journal { get; private set; } = WorkflowJournal.Empty;

    public Task<Result<WorkflowStepState>> RecordStepAsync(int runId, WorkflowStepState recorded,
        CancellationToken ct = default)
    {
      Journal = Journal.Record(recorded);
      return Task.FromResult(Result.Success(recorded));
    }

    public Task<Result<WorkflowJournal>> ReadJournalAsync(int runId, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(Journal));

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

    public Task<Result<WorkflowRun>> CreateRunAsync(WorkflowRun run, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<WorkflowRun>> GetRunAsync(int id, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<IReadOnlyList<WorkflowRun>>> ListRunsAsync(int workflowId,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<IReadOnlyList<WorkflowRun>>> ListOpenRunsAsync(
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowRun>> UpdateRunAsync(WorkflowRun run, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<WorkflowNodeState>> RecordNodeAsync(int runId, WorkflowNodeState node,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<IReadOnlyList<WorkflowNodeState>>> ListNodeStatesAsync(int runId,
        CancellationToken ct = default) => throw new NotSupportedException();
  }
}
