using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Composition.Tests;

/// <summary>The publisher writes a run's log, which is the half that used to be missing.
///     <para>THE DEFECT THIS PINS: <c>Workflow.Log</c> publishes a <c>NodeSpoke</c> fact, and the
///     publisher recorded only facts that carried a node status - so every progress line a
///     script wrote was dropped on the floor. A run could be watched while it executed and then
///     leave no readable trace of what it said.</para>
///     <para>THE PUBLISHER IS DRIVEN DIRECTLY rather than through a container: the behaviour
///     under test is the translation from a graph fact to a stored line, and a container would
///     add a host, a runtime and a provider without touching that translation.</para></summary>
public class WorkflowChangePublisherLogTests
{
  /// <summary>A message the script wrote reaches the run's log, keeping its text and its
  ///     kind. This is the case that was silently dropped.</summary>
  [Fact]
  public async Task AMessageTheScriptWrote_ReachesTheRunsLog()
  {
    RecordingStore store = new();
    RecordingEvents events = new();
    using WorkflowChangePublisher publisher = new(new StubGraph(), store, events,
        () => new AgentId(Guid.NewGuid()), () => DateTimeOffset.UnixEpoch);

    // A START WATCHES THE RUN ITSELF, which is the whole point of decorating the runner:
    // a caller cannot forget to subscribe.
    _ = await publisher.StartAsync(1, TestContext.Current.CancellationToken);
    await publisher.WhenRecordedAsync(1, TestContext.Current.CancellationToken);

    WorkflowRunLogEntry line = Assert.Single(store.Log, entry => entry.Kind == WorkflowRunLogKind.Message);
    Assert.Equal("feed captured: 20 results", line.Text);
    Assert.Null(line.StepId);
  }

  /// <summary>A step boundary is logged too, and carries the step it is about, so a reader can
  ///     tell which step a line belongs to without parsing the text.</summary>
  [Fact]
  public async Task AStepBoundary_IsLoggedWithItsStepId()
  {
    RecordingStore store = new();
    RecordingEvents events = new();
    using WorkflowChangePublisher publisher = new(new StubGraph(), store, events,
        () => new AgentId(Guid.NewGuid()), () => DateTimeOffset.UnixEpoch);

    // A START WATCHES THE RUN ITSELF, which is the whole point of decorating the runner:
    // a caller cannot forget to subscribe.
    _ = await publisher.StartAsync(1, TestContext.Current.CancellationToken);
    await publisher.WhenRecordedAsync(1, TestContext.Current.CancellationToken);

    Assert.Contains(store.Log, line => line.Kind == WorkflowRunLogKind.StepSucceeded
        && line.StepId == "score-0");
  }

  /// <summary>A fact whose write faults does not stop the facts after it.
  ///     <para>THE DEFECT THIS PINS: the watch wrapped its whole loop in one catch, so a
  ///     single unwritable fact ended the subscription and every later fact of that run -
  ///     including the one that says why it failed - was never recorded.</para></summary>
  [Fact]
  public async Task AFactWhoseWriteFaults_DoesNotStopTheFactsAfterIt()
  {
    RecordingStore store = new();
    _ = store.Poison.Add("poison");
    RecordingEvents events = new();
    using WorkflowChangePublisher publisher = new(new PoisonGraph(), store, events,
        () => new AgentId(Guid.NewGuid()), () => DateTimeOffset.UnixEpoch);

    _ = await publisher.StartAsync(1, TestContext.Current.CancellationToken);
    await publisher.WhenRecordedAsync(1, TestContext.Current.CancellationToken);

    Assert.DoesNotContain(store.Log, line => line.Text == "poison");
    Assert.Contains(store.Log, line => line.Text == "after");
  }

  /// <summary>The store the publisher writes to: it records what it is given and answers
  ///     nothing else, so a test reads exactly what the publisher produced.</summary>
  private sealed class RecordingStore : IWorkflowStore
  {
    /// <summary>Every line the publisher appended.</summary>
    public List<WorkflowRunLogEntry> Log { get; } = [];

    /// <summary>Texts whose append throws, so a faulting write is observable.</summary>
    public HashSet<string> Poison { get; } = [];

    public Task<Result<WorkflowRunLogEntry>> AppendRunLogAsync(int runId, WorkflowRunLogEntry entry,
        CancellationToken ct = default)
    {
      if (Poison.Contains(entry.Text))
      {
        throw new InvalidOperationException("the store refused this line: " + entry.Text);
      }

      Log.Add(entry);
      return Task.FromResult(Result.Success(entry));
    }

    public Task<Result<WorkflowRun>> GetRunAsync(int id, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(WorkflowRun.New(1, 1, null) with { Id = id }));

    public Task<Result<WorkflowNodeState>> RecordNodeAsync(int runId, WorkflowNodeState node,
        CancellationToken ct = default) => Task.FromResult(Result.Success(node));

    public Task<Result<IReadOnlyList<WorkflowRunLogEntry>>> ReadRunLogAsync(int runId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<WorkflowRunLogEntry>>([.. Log]));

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

    public Task<Result<IReadOnlyList<WorkflowRun>>> ListRunsAsync(int workflowId,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<IReadOnlyList<WorkflowRun>>> ListOpenRunsAsync(
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowRun>> UpdateRunAsync(WorkflowRun run,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<IReadOnlyList<WorkflowNodeState>>> ListNodeStatesAsync(int runId,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowStepState>> RecordStepAsync(int runId, WorkflowStepState recorded,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowJournal>> ReadJournalAsync(int runId,
        CancellationToken ct = default) => throw new NotSupportedException();
  }

  /// <summary>A graph runner that publishes one message and one settled step, then ends.
  ///     </summary>
  private sealed class StubGraph : IWorkflowGraphRunner
  {
    public Task<Result<bool>> StartAsync(int runId, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(true));

    public Task<Result<bool>> ResumeAsync(int runId, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(true));

    public Task<Result<bool>> PauseAsync(int runId, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(true));

    public Task<Result<bool>> CancelAsync(int runId, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(true));

    public async IAsyncEnumerable<WorkflowGraphEvent> EventsAsync(int runId,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
      yield return WorkflowGraphEvent.Run(runId, WorkflowGraphEventKind.NodeSpoke,
          "feed captured: 20 results", DateTimeOffset.UnixEpoch);
      yield return WorkflowGraphEvent.Node(runId, WorkflowGraphEventKind.NodeSucceeded,
          "score-0", "scored 4 rows", DateTimeOffset.UnixEpoch);
      await Task.CompletedTask.ConfigureAwait(false);
    }
  }

  /// <summary>A graph runner whose first message cannot be written and whose second
  ///     can, so one faulting fact sits in front of a healthy one.</summary>
  private sealed class PoisonGraph : IWorkflowGraphRunner
  {
    public Task<Result<bool>> StartAsync(int runId, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(true));

    public Task<Result<bool>> ResumeAsync(int runId, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(true));

    public Task<Result<bool>> PauseAsync(int runId, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(true));

    public Task<Result<bool>> CancelAsync(int runId, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(true));

    public async IAsyncEnumerable<WorkflowGraphEvent> EventsAsync(int runId,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
      yield return WorkflowGraphEvent.Run(runId, WorkflowGraphEventKind.NodeSpoke,
          "poison", DateTimeOffset.UnixEpoch);
      yield return WorkflowGraphEvent.Run(runId, WorkflowGraphEventKind.NodeSpoke,
          "after", DateTimeOffset.UnixEpoch);
      await Task.CompletedTask.ConfigureAwait(false);
    }
  }

  /// <summary>An event stream that records what is published to it.</summary>
  private sealed class RecordingEvents : IAgentEvents
  {
    public IDisposable Subscribe(IAgentEventSubscriber subscriber) => new Lease();

    public void Publish(AgentEvent evt)
    {
    }

    private sealed class Lease : IDisposable
    {
      public void Dispose()
      {
      }
    }
  }
}
