using eThangAgent.WorkflowDomain;

namespace eThangAgent.Workflow.ACL.Tests;

/// <summary>The gate is the limit, and it is applied where the sessions are launched.
///     <para>THE OBSERVED-CONCURRENCY CASE IS THE POINT OF THIS FILE. It drives the replay engine
///     the way a script's fan-out does - several <c>Workflow.Agent</c> calls at once - and records
///     the most sessions the runner ever had in flight. A gate that exists but is never acquired
///     fails it, because the launches would then overlap as deep as the fan-out.</para>
///     <para>THE ENGINE IS DRIVEN DIRECTLY, NOT THROUGH A COMPILED SCRIPT. The limit is a
///     property of the engine's launch path, and a script would add a compile to every case
///     without exercising anything the direct call does not.</para></summary>
public sealed class ConcurrencyGateTests
{
  [Fact]
  public async Task FourConcurrentLaunches_WithALimitOfTwo_NeverHaveThreeInFlight()
  {
    FakeWorkflowSessionRunner runner = new() { Dwell = TimeSpan.FromMilliseconds(60) };
    using WorkflowConcurrencyGate gate = new(2);
    WorkflowReplayEngine engine = Engine(runner, gate);

    _ = await Task.WhenAll(Enumerable.Range(0, 4).Select(index =>
        engine.AgentAsync("ask" + index, "do it", null, null, TestContext.Current.CancellationToken)))
        .ConfigureAwait(true);

    Assert.Equal(4, runner.Requests.Count);
    Assert.True(runner.PeakInFlight <= 2,
        $"the workflow declared a limit of 2 and {runner.PeakInFlight} sessions were in flight at once");
  }

  [Fact]
  public async Task FourConcurrentLaunches_WithALimitOfOne_RunOneSessionAtATime()
  {
    FakeWorkflowSessionRunner runner = new() { Dwell = TimeSpan.FromMilliseconds(30) };
    using WorkflowConcurrencyGate gate = new(1);
    WorkflowReplayEngine engine = Engine(runner, gate);

    _ = await Task.WhenAll(Enumerable.Range(0, 4).Select(index =>
        engine.AgentAsync("ask" + index, "do it", null, null, TestContext.Current.CancellationToken)))
        .ConfigureAwait(true);

    Assert.Equal(4, runner.Requests.Count);
    Assert.Equal(1, runner.PeakInFlight);
  }

  [Fact]
  public async Task EveryRequest_CarriesTheWorkflowsDeclaredLimit()
  {
    FakeWorkflowSessionRunner runner = new();
    using WorkflowConcurrencyGate gate = new(3);
    WorkflowReplayEngine engine = Engine(runner, gate);

    _ = await engine.AgentAsync("ask", "do it", null, null, TestContext.Current.CancellationToken);

    Assert.Equal(3, Assert.Single(runner.Requests).MaxConcurrency);
  }

  [Fact]
  public async Task TheGate_ReportsItsPeak_SoTheLimitIsObservable()
  {
    using WorkflowConcurrencyGate gate = new(2);
    CancellationToken ct = TestContext.Current.CancellationToken;

    IDisposable first = await gate.AcquireAsync(ct).ConfigureAwait(true);
    IDisposable second = await gate.AcquireAsync(ct).ConfigureAwait(true);

    Assert.Equal(2, gate.InFlight);
    Assert.Equal(2, gate.Peak);
    Assert.Equal(2, gate.MaxConcurrency);
    first.Dispose();
    second.Dispose();
    Assert.Equal(0, gate.InFlight);
  }

  [Fact]
  public void ALimitBelowOne_IsRefused_NamingTheValue()
  {
    WorkflowInputException refused = Assert.Throws<WorkflowInputException>(() => new WorkflowConcurrencyGate(0));

    Assert.Contains("0", refused.Message, StringComparison.Ordinal);
  }

  /// <summary>A FAN-OUT'S OWN WIDTH IS WHAT BOUNDS IT WHEN THE RUN DECLARES NO CEILING. A
  ///     definition created from a file carries no limit, because the file's script is the author's
  ///     own statement of what it wants; a script that asks for three concurrent items must then
  ///     actually run three.
  ///     <para>THE OBSERVED PEAK IS THE ASSERTION. Everything else about a serialized fan-out looks
  ///     right: the items settle, the results are in input order, and the run completes. Only the
  ///     peak says the work actually overlapped.</para>
  ///     <para>THE COMPANION CASE IS THE CEILING CASE ABOVE. A run that DOES declare a limit holds
  ///     to it, so the two tests together say the number in force is the narrower of the two - and
  ///     that 'no limit' is not silently spelled 'one'.</para></summary>
  [Fact]
  public async Task ParallelSettled_RunsItsItemsConcurrently_WhenTheRunDeclaresNoCeiling()
  {
    FakeWorkflowSessionRunner runner = new() { Dwell = TimeSpan.FromMilliseconds(80) };
    WorkflowReplayEngine engine = Engine(runner, gate: null);

    _ = await engine.ParallelSettledAsync("fan", [0, 1, 2],
        (_, index) => engine.AgentAsync("ask" + index, "do it", null, null,
            TestContext.Current.CancellationToken), 3, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Equal(3, runner.Requests.Count);
    Assert.True(runner.PeakInFlight > 1,
        $"the fan-out asked for 3 at a time and {runner.PeakInFlight} session(s) were in flight");
  }

  /// <summary>The same for <c>Parallel</c>, which differs only in what a failure does.</summary>
  [Fact]
  public async Task Parallel_RunsItsItemsConcurrently_WhenTheRunDeclaresNoCeiling()
  {
    FakeWorkflowSessionRunner runner = new() { Dwell = TimeSpan.FromMilliseconds(80) };
    WorkflowReplayEngine engine = Engine(runner, gate: null);

    _ = await engine.ParallelAsync("fan", [0, 1, 2],
        (_, index) => engine.AgentAsync("ask" + index, "do it", null, null,
            TestContext.Current.CancellationToken), 3, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Equal(3, runner.Requests.Count);
    Assert.True(runner.PeakInFlight > 1,
        $"the fan-out asked for 3 at a time and {runner.PeakInFlight} session(s) were in flight");
  }

  /// <summary>An engine over an in-memory journal, bounded by <paramref name="gate"/>.</summary>
  /// <param name="runner">The session launcher.</param>
  /// <param name="gate">The limit.</param>
  private static WorkflowReplayEngine Engine(FakeWorkflowSessionRunner runner,
      WorkflowConcurrencyGate? gate) =>
      new(1, WorkflowJournal.Empty, new InMemoryJournalStore(), runner, null,
          () => DateTimeOffset.UnixEpoch)
      {
        Slots = gate,
      };
}
