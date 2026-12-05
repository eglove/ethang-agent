using System.Collections.Concurrent;
using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Composition;

/// <summary>Turns a run's graph facts into durable node states and
///     <see cref="WorkflowChangedEvent"/> facts on the session's own agent stream.
///     <para>IT DECORATES THE GRAPH RUNNER, so every command and every fact passes through one
///     place. A publisher a caller had to remember to notify would be a publisher that silently
///     stops recording the first time a new call site forgets it.</para>
///     <para>THE STREAM IS THE PROGRESS, SO NOTHING POLLS. A graph view, a run owner and a resume
///     all read the same facts; the store behind them is what makes a fact survive the process
///     that produced it.</para>
///     <para>ONE WATCH PER RUN, and a second watch for the same run is refused rather than
///     started: two consumers of one stream would record every node twice.</para></summary>
/// <param name="inner">The graph runner this decorates.</param>
/// <param name="store">The definitions, runs and node states.</param>
/// <param name="events">The session's agent event stream.</param>
/// <param name="author">The agent a fact is attributed to, read at publish time.</param>
/// <param name="clock">The clock, or null for the system clock.</param>
public sealed class WorkflowChangePublisher(IWorkflowGraphRunner inner, IWorkflowStore store,
    IAgentEvents events, Func<AgentId> author, Func<DateTimeOffset>? clock = null)
    : IWorkflowGraphRunner, IDisposable
{
  private readonly IWorkflowGraphRunner _inner =
      inner ?? throw new ArgumentNullException(nameof(inner));
  private readonly IWorkflowStore _store = store ?? throw new ArgumentNullException(nameof(store));
  private readonly IAgentEvents _events = events ?? throw new ArgumentNullException(nameof(events));
  private readonly Func<AgentId> _author = author ?? throw new ArgumentNullException(nameof(author));
  private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
  private readonly ConcurrentDictionary<int, CancellationTokenSource> _watching = new();
  private readonly ConcurrentDictionary<int, Task> _forwarding = new();
  private bool _disposed;

  public async Task<Result<bool>> StartAsync(int runId, CancellationToken ct = default)
  {
    Result<bool> started = await _inner.StartAsync(runId, ct).ConfigureAwait(false);
    if (started.IsSuccess)
    {
      _ = Watch(runId);
    }

    return started;
  }

  public async Task<Result<bool>> ResumeAsync(int runId, CancellationToken ct = default)
  {
    Result<bool> resumed = await _inner.ResumeAsync(runId, ct).ConfigureAwait(false);
    if (resumed.IsSuccess)
    {
      _ = Watch(runId);
    }

    return resumed;
  }

  public Task<Result<bool>> PauseAsync(int runId, CancellationToken ct = default) =>
      _inner.PauseAsync(runId, ct);

  public Task<Result<bool>> CancelAsync(int runId, CancellationToken ct = default) =>
      _inner.CancelAsync(runId, ct);

  public IAsyncEnumerable<WorkflowGraphEvent> EventsAsync(int runId, CancellationToken ct = default) =>
      _inner.EventsAsync(runId, ct);

  /// <summary>Starts forwarding one run's facts, or returns false when that run is already
  ///     watched.</summary>
  /// <param name="runId">The run to watch.</param>
  public bool Watch(int runId)
  {
    CancellationTokenSource lifetime = new();
    if (!_watching.TryAdd(runId, lifetime))
    {
      lifetime.Dispose();
      return false;
    }

    Task forwarding = Task.Run(() => ForwardAsync(runId, lifetime.Token), CancellationToken.None);
    _ = _forwarding[runId] = forwarding;
    return true;
  }

  /// <summary>Waits until every fact one run has produced so far is recorded and published.
  ///     <para>THE RECORD IS ASYNCHRONOUS, SO ITS DURABILITY IS AN OBSERVABLE, NOT A GUESS. A
  ///     caller that reads the run's record right after its stream ends would otherwise race the
  ///     writer that puts the checkpoint and the node states there.</para>
  ///     <para>IT DOES NOT WAIT FOR A RUN THAT HAS NOT SETTLED: a run whose stream is still open
  ///     is still producing facts, and waiting for it would be waiting for the run.</para>
  ///     </summary>
  /// <param name="runId">The run whose record to wait for.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task WhenRecordedAsync(int runId, CancellationToken ct = default)
  {
    if (_forwarding.TryGetValue(runId, out Task? forwarding))
    {
      await forwarding.WaitAsync(ct).ConfigureAwait(false);
    }
  }

  /// <summary>Stops forwarding one run's facts.</summary>
  /// <param name="runId">The run to stop watching.</param>
  public void Unwatch(int runId)
  {
    if (_watching.TryRemove(runId, out CancellationTokenSource? lifetime))
    {
      lifetime.Cancel();
      lifetime.Dispose();
    }
  }

  /// <summary>Records and forwards every fact one run produces until its stream ends.
  ///     <para>A FAULT IN RECORDING IS NOT A FAULT IN THE RUN. The runtime is already advancing;
  ///     a store that cannot record a node must not stop the graph, so the fact is still
  ///     published and the run continues.</para></summary>
  /// <param name="runId">The run being watched.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task ForwardAsync(int runId, CancellationToken ct)
  {
    try
    {
      // THE DEFINITION IS READ ONCE, before the stream: every fact a run produces belongs to the
      // same definition, and reading it per fact would put a store round trip on the graph's own
      // progress path.
      Result<WorkflowRun> run = await _store.GetRunAsync(runId, ct).ConfigureAwait(false);
      int workflowId = run.IsSuccess ? run.Value.WorkflowId : 0;
      await foreach (WorkflowGraphEvent fact in _inner.EventsAsync(runId, ct).ConfigureAwait(false))
      {
        // A FAULT IN ONE FACT IS NOT A FAULT IN THE STREAM. The run keeps producing facts, and
        // the one that says why it failed is the one a reader needs most, so a fact that cannot
        // be recorded is skipped and the subscription carries on.
        try
        {
          await RecordAsync(runId, fact, ct).ConfigureAwait(false);
        }
        // Named decision (CA1031): a store fault is reported by the run's own record, and the
        // watch is a subscriber that must never reach the run it observes.
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception)
        {
          // Swallowed deliberately: see the named decision above.
        }
#pragma warning restore CA1031

        Publish(workflowId, fact);
      }
    }
    // Named decision (CA1031): the watch is a subscriber, and a subscriber fault must never
    // reach the run it observes.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception)
    {
      // Swallowed deliberately: see the named decision above.
    }
#pragma warning restore CA1031
    finally
    {
      _ = _forwarding.TryRemove(runId, out _);
      Unwatch(runId);
    }
  }

  /// <summary>Writes one fact into the run's record: a node's status, and the log line a person
  ///     reads. A fact that is neither is a message, which has no node status and still belongs in
  ///     the log.</summary>
  /// <param name="runId">The run the fact belongs to.</param>
  /// <param name="fact">The fact to record.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task RecordAsync(int runId, WorkflowGraphEvent fact, CancellationToken ct)
  {
    if (fact.ActionId is { } actionId && StatusOf(fact.Kind) is { } status)
    {
      DateTimeOffset now = _clock();
      bool started = fact.Kind == WorkflowGraphEventKind.NodeStarted;
      _ = await _store.RecordNodeAsync(runId, WorkflowNodeState.Checked(actionId, status,
          started ? now : null, started ? null : now, fact.Detail), ct).ConfigureAwait(false);
    }

    if (LogKindOf(fact.Kind) is not { } kind)
    {
      return;
    }

    // THE LINE IS WRITTEN EVEN WHEN THE NODE STATE IS NOT. A message has no node status, and
    // the whole reason this write exists is that the script's own progress lines reached
    // nobody: a fact that carried only text used to be dropped here.
    _ = await _store.AppendRunLogAsync(runId,
        WorkflowRunLogEntry.Checked(fact.At, kind, TextOf(fact), fact.ActionId), ct)
        .ConfigureAwait(false);
  }

  /// <summary>The log kind a graph fact becomes, or null when the fact is not a log line.
  ///     </summary>
  /// <param name="kind">The fact's kind.</param>
  private static WorkflowRunLogKind? LogKindOf(WorkflowGraphEventKind kind) =>
      LogKinds.TryGetValue(kind, out WorkflowRunLogKind mapped) ? mapped : null;

  /// <summary>What one fact says in the log. A fact with no detail still says what happened, so
  ///     a settled step is never a blank line.</summary>
  /// <param name="fact">The fact to render.</param>
  private static string TextOf(WorkflowGraphEvent fact) =>
      fact.Detail is { Length: > 0 } detail ? detail : Describe(fact.Kind);

  /// <summary>The words a fact with no detail uses for itself.</summary>
  /// <param name="kind">The fact's kind.</param>
  private static string Describe(WorkflowGraphEventKind kind) =>
      Said.TryGetValue(kind, out string? said) ? said : "a run fact was recorded.";

  /// <summary>What each fact says when it carries no detail of its own.</summary>
  private static readonly Dictionary<WorkflowGraphEventKind, string> Said =
      new()
      {
        [WorkflowGraphEventKind.RunStarted] = "run started.",
        [WorkflowGraphEventKind.NodeStarted] = "started.",
        [WorkflowGraphEventKind.NodeSucceeded] = "succeeded.",
        [WorkflowGraphEventKind.NodeFailed] = "failed.",
        [WorkflowGraphEventKind.NodeSkipped] = "skipped.",
        [WorkflowGraphEventKind.NodeSpoke] = "the step spoke.",
        [WorkflowGraphEventKind.RunCompleted] = "run completed.",
        [WorkflowGraphEventKind.RunFailed] = "run failed.",
        [WorkflowGraphEventKind.RunPaused] = "run paused.",
        [WorkflowGraphEventKind.RunCancelled] = "run cancelled.",
      };

  /// <summary>The log kind each graph fact becomes.</summary>
  private static readonly Dictionary<WorkflowGraphEventKind, WorkflowRunLogKind> LogKinds =
      new()
      {
        [WorkflowGraphEventKind.RunStarted] = WorkflowRunLogKind.RunStarted,
        [WorkflowGraphEventKind.NodeStarted] = WorkflowRunLogKind.StepStarted,
        [WorkflowGraphEventKind.NodeSucceeded] = WorkflowRunLogKind.StepSucceeded,
        [WorkflowGraphEventKind.NodeFailed] = WorkflowRunLogKind.StepFailed,
        [WorkflowGraphEventKind.NodeSkipped] = WorkflowRunLogKind.StepSkipped,
        [WorkflowGraphEventKind.NodeSpoke] = WorkflowRunLogKind.Message,
        [WorkflowGraphEventKind.RunCompleted] = WorkflowRunLogKind.RunCompleted,
        [WorkflowGraphEventKind.RunFailed] = WorkflowRunLogKind.RunFailed,
        [WorkflowGraphEventKind.RunPaused] = WorkflowRunLogKind.RunPaused,
        [WorkflowGraphEventKind.RunCancelled] = WorkflowRunLogKind.RunCancelled,
      };

  /// <summary>The node status a graph fact reports, or null when the fact is not about a node's
  ///     status.</summary>
  private static readonly Dictionary<WorkflowGraphEventKind, WorkflowNodeStatus> NodeStatuses =
      new()
      {
        [WorkflowGraphEventKind.NodeStarted] = WorkflowNodeStatus.Running,
        [WorkflowGraphEventKind.NodeSucceeded] = WorkflowNodeStatus.Succeeded,
        [WorkflowGraphEventKind.NodeFailed] = WorkflowNodeStatus.Failed,
        [WorkflowGraphEventKind.NodeSkipped] = WorkflowNodeStatus.Skipped,
      };

  /// <summary>The change tag each run-level fact carries.</summary>
  private static readonly Dictionary<WorkflowGraphEventKind, string> RunTags =
      new()
      {
        [WorkflowGraphEventKind.RunStarted] = "started",
        [WorkflowGraphEventKind.RunCompleted] = "status",
        [WorkflowGraphEventKind.RunFailed] = "status",
        [WorkflowGraphEventKind.RunPaused] = "status",
        [WorkflowGraphEventKind.RunCancelled] = "status",
      };

  /// <summary>The node status a graph fact reports, or null when the fact is not about a node's
  ///     status.</summary>
  /// <param name="kind">The fact's kind.</param>
  private static WorkflowNodeStatus? StatusOf(WorkflowGraphEventKind kind) =>
      NodeStatuses.TryGetValue(kind, out WorkflowNodeStatus status) ? status : null;

  /// <summary>Publishes one fact on the session's stream, attributed to the agent that raised
  ///     it.</summary>
  /// <param name="workflowId">The definition the run executes.</param>
  /// <param name="fact">The fact to publish.</param>
  private void Publish(int workflowId, WorkflowGraphEvent fact) =>
      _events.Publish(new WorkflowChangedEvent(_author(), fact.At, workflowId, fact.RunId,
          TagOf(fact.Kind), fact.Detail, fact.ActionId));

  /// <summary>The short change tag a graph fact carries.</summary>
  /// <param name="kind">The fact's kind.</param>
  private static string TagOf(WorkflowGraphEventKind kind) =>
      RunTags.TryGetValue(kind, out string? tag) ? tag : "node";

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    foreach (int runId in _watching.Keys)
    {
      Unwatch(runId);
    }
  }
}
