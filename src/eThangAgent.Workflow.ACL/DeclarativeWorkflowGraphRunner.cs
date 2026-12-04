using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.Agents.AI.Workflows.Declarative;

namespace eThangAgent.Workflow.ACL;

/// <summary>Runs a workflow document on the runtime's graph engine, checkpointing every superstep
///     into the store it was given.
///     <para>THE RUN ID IS THE RUNTIME'S SESSION ID. The runtime keys its checkpoints by a session
///     id and generates a random GUID when it is not given one, so the runner always passes the
///     run id: that is what makes a run's checkpoints findable after a restart, and it is the
///     contract the SQLite checkpoint store depends on.</para>
///     <para>EVENTS ARE PUBLISHED AS THEY ARRIVE, never collected and replayed. A subscriber sees
///     a node start while it is starting, which is what makes the graph view live rather than a
///     report of what already happened.</para>
///     <para>THE RUN OWNS ITS OWN CANCELLATION. Cancelling a run cancels the runtime's run and
///     completes every subscriber's stream, so an abandoned run leaves nothing waiting.</para>
///     <para>A PAUSE AND AN EDIT ARE THE SAME MECHANISM. Both stop the runtime at a superstep
///     boundary and leave the checkpoint that boundary committed; a pause stays there, and an
///     edit rebuilds the graph from the document as it now stands and resumes from that same
///     checkpoint. The boundary is the runtime's, so neither can stop the graph mid-node.</para>
///     </summary>
public delegate ResponseAgentProvider ResponseAgentProviderFactory(int runId,
    WorkflowDefinition definition);

public sealed class DeclarativeWorkflowGraphRunner : IWorkflowGraphRunner, IDisposable
{
  private readonly IWorkflowStore _store;
  private readonly IWorkflowYamlValidator _validator;
  private readonly ICheckpointStore<JsonElement> _checkpoints;
  private readonly ResponseAgentProviderFactory _agents;
  private readonly WorkflowMcpToolHandler _tools;
  private readonly ConcurrentDictionary<int, RunChannel> _runs = new();
  private readonly ConcurrentDictionary<int, byte> _driving = new();
  private readonly CancellationTokenSource _lifetime = new();
  private bool _disposed;

  /// <summary>Builds a runner over the store it reads definitions from and the checkpoint store
  ///     it writes to.</summary>
  /// <param name="store">The workflow store.</param>
  /// <param name="validator">The validator, used to refuse a document before a run starts.
  ///     </param>
  /// <param name="checkpoints">The checkpoint store.</param>
  /// <param name="agents">The agent provider each run is built against, or null to build every
  ///     run against a provider that refuses agent invocation. A provider holds a run's
  ///     concurrency gate and the actions its document declares, so it is created per run from
  ///     the run and the definition it executes.</param>
  /// <param name="tools">The tool surface a document's tool node calls through, or null on a
  ///     host that has none - a tool node then answers with a named refusal rather than failing
  ///     the run.</param>
  public DeclarativeWorkflowGraphRunner(IWorkflowStore store, IWorkflowYamlValidator validator,
      ICheckpointStore<JsonElement> checkpoints, ResponseAgentProviderFactory? agents = null,
      IWorkflowToolInvoker? tools = null)
  {
    _store = store ?? throw new ArgumentNullException(nameof(store));
    _validator = validator ?? throw new ArgumentNullException(nameof(validator));
    ArgumentNullException.ThrowIfNull(checkpoints);
    _checkpoints = checkpoints;
    _agents = agents ?? ((_, _) => new ValidationOnlyAgentProvider());
    _tools = new WorkflowMcpToolHandler(tools);
  }

  public async Task<Result<bool>> StartAsync(int runId, CancellationToken ct = default)
  {
    Result<WorkflowRun> loaded = await _store.GetRunAsync(runId, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return Result.Failure<bool>(loaded.Error);
    }

    WorkflowRun run = loaded.Value;
    if (run.Status != WorkflowRunStatus.Pending)
    {
      return Result.Failure<bool>(new DomainError("InvalidTransition",
          $"run #{runId} is {run.Status}; only a Pending run can start."));
    }

    Result<WorkflowDefinition> definition = await _store.GetAsync(run.WorkflowId, ct).ConfigureAwait(false);
    if (!definition.IsSuccess)
    {
      return Result.Failure<bool>(definition.Error);
    }

    Result<WorkflowValidationReport> report = _validator.Validate(definition.Value.Yaml);
    if (!report.IsSuccess)
    {
      return Result.Failure<bool>(report.Error);
    }

    if (!report.Value.IsValid)
    {
      return Result.Failure<bool>(new DomainError("InvalidWorkflowYaml",
          $"workflow #{run.WorkflowId} cannot run: " + string.Join("; ", report.Value.Lines)));
    }

    // THE RUN IS MARKED RUNNING BEFORE IT IS HANDED TO THE RUNTIME, so a second start is
    // refused rather than launching a second execution of the same run.
    Result<WorkflowRun> started = await _store.UpdateRunAsync(
        run.Start(DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
    if (!started.IsSuccess)
    {
      return Result.Failure<bool>(started.Error);
    }

    Drive(runId, started.Value, null);
    return Result.Success(true);
  }

  public async Task<Result<bool>> ResumeAsync(int runId, CancellationToken ct = default)
  {
    Result<WorkflowRun> loaded = await _store.GetRunAsync(runId, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return Result.Failure<bool>(loaded.Error);
    }

    WorkflowRun run = loaded.Value;
    if (run.Status is not (WorkflowRunStatus.Paused or WorkflowRunStatus.Running))
    {
      return Result.Failure<bool>(new DomainError("InvalidTransition",
          $"run #{runId} is {run.Status}; only a Paused or Running run can resume."));
    }

    if (string.IsNullOrWhiteSpace(run.CheckpointId))
    {
      return Result.Failure<bool>(new DomainError("InvalidTransition",
          $"run #{runId} has no checkpoint to resume from."));
    }

    if (_driving.ContainsKey(runId))
    {
      // A RUN THAT IS STILL ADVANCING IS NOT RESUMED: two drivers on one run would execute the
      // document twice and record every node twice.
      return Result.Failure<bool>(new DomainError("InvalidTransition",
          $"run #{runId} is already advancing in this process; nothing was resumed."));
    }

    Result<WorkflowRun> resumed = await _store.UpdateRunAsync(
        run.SetStatus(WorkflowRunStatus.Running, DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
    if (!resumed.IsSuccess)
    {
      return Result.Failure<bool>(resumed.Error);
    }

    Drive(runId, resumed.Value, Checkpoint(resumed.Value));
    return Result.Success(true);
  }

  /// <summary>Pauses a Running run at its next superstep boundary.
  ///     <para>A RUN NOTHING IS DRIVING IS ALREADY AT A BOUNDARY, so it settles here rather than
  ///     waiting for a stop that will never come - which is the state a run left by a closed app
  ///     is in.</para></summary>
  public async Task<Result<bool>> PauseAsync(int runId, CancellationToken ct = default)
  {
    Result<WorkflowRun> loaded = await _store.GetRunAsync(runId, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return Result.Failure<bool>(loaded.Error);
    }

    if (loaded.Value.Status != WorkflowRunStatus.Running)
    {
      return Result.Failure<bool>(new DomainError("InvalidTransition",
          $"run #{runId} is {loaded.Value.Status}; only a Running run can pause."));
    }

    if (_driving.ContainsKey(runId) && _runs.TryGetValue(runId, out RunChannel? channel))
    {
      channel.Pause();
      return Result.Success(true);
    }

    return await SettleAsync(runId, WorkflowRunStatus.Paused, ct).ConfigureAwait(false);
  }

  public async Task<Result<bool>> CancelAsync(int runId, CancellationToken ct = default)
  {
    Result<WorkflowRun> loaded = await _store.GetRunAsync(runId, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return Result.Failure<bool>(loaded.Error);
    }

    if (loaded.Value.IsTerminal)
    {
      return Result.Failure<bool>(new DomainError("InvalidTransition",
          $"run #{runId} is {loaded.Value.Status}; a terminal run cannot be cancelled."));
    }

    if (_runs.TryGetValue(runId, out RunChannel? channel))
    {
      channel.Cancel();
    }

    return await SettleAsync(runId, WorkflowRunStatus.Cancelled, ct).ConfigureAwait(false);
  }

  public async IAsyncEnumerable<WorkflowGraphEvent> EventsAsync(int runId,
      [EnumeratorCancellation] CancellationToken ct = default)
  {
    RunChannel channel = _runs.GetOrAdd(runId, _ => new RunChannel());
    await foreach (WorkflowGraphEvent fact in channel.ReadAsync(ct).ConfigureAwait(false))
    {
      yield return fact;
    }
  }

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _lifetime.Cancel();
    _lifetime.Dispose();
    foreach (RunChannel channel in _runs.Values)
    {
      channel.Dispose();
    }

    _runs.Clear();
  }

  /// <summary>The runtime options one run is built with, over the provider the factory answers
  ///     for it.</summary>
  /// <summary>The runtime options one run is built with: the agent provider the factory answers
  ///     for it, and the tool handler that makes an in-process tool node call the harness's own
  ///     surface.
  ///     <para>THE TOOL HANDLER IS ALWAYS SET. A document with no tool node never consults it, and
  ///     a document with one fails the run with 'MCP tool handler not configured' when it is
  ///     missing - so the handler is wired once here rather than left to each caller.</para>
  ///     </summary>
  /// <param name="runId">The run being built.</param>
  /// <param name="definition">The definition it executes.</param>
  private DeclarativeWorkflowOptions Options(int runId, WorkflowDefinition definition) =>
      new(_agents(runId, definition)) { McpToolHandler = _tools };

  private CheckpointManager NewCheckpointManager() => CheckpointManager.CreateJson(_checkpoints);

  /// <summary>The checkpoint a run resumes from, as the runtime's own address for it.</summary>
  /// <param name="run">The run to resume.</param>
  private static CheckpointInfo Checkpoint(WorkflowRun run) =>
      new(run.Id.ToString(CultureInfo.InvariantCulture), run.CheckpointId!);

  /// <summary>Starts driving one run on a background task, so the command returns once the run
  ///     has been handed to the runtime.</summary>
  /// <param name="runId">The run to drive.</param>
  /// <param name="run">The run as it now stands.</param>
  /// <param name="from">The checkpoint to resume from, or null to start from the beginning.
  ///     </param>
  private void Drive(int runId, WorkflowRun run, CheckpointInfo? from)
  {
    RunChannel channel = _runs.GetOrAdd(runId, _ => new RunChannel());
    _ = _driving.TryAdd(runId, 0);
    _ = Task.Run(() => DriveAsync(runId, run, channel, from), CancellationToken.None);
  }

  /// <summary>Drives one run to its end, publishing every fact it produces and restarting from
  ///     the last boundary when the document is edited underneath it.
  ///     <para>AN EDIT IS APPLIED AT A BOUNDARY, NEVER MID-NODE. The version is compared only
  ///     where the runtime has committed a checkpoint, so the restart resumes from a boundary
  ///     that covers every node already completed and no node is executed twice.</para></summary>
  /// <param name="runId">The run being driven.</param>
  /// <param name="run">The run as it stood when the drive began.</param>
  /// <param name="channel">The run's published facts.</param>
  /// <param name="from">The checkpoint to resume from, or null to start at the beginning.
  ///     </param>
  private async Task DriveAsync(int runId, WorkflowRun run, RunChannel channel, CheckpointInfo? from)
  {
    using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(
        _lifetime.Token, channel.Token);
    CheckpointInfo? resumeFrom = from;
    bool lostANode = false;
    try
    {
      while (true)
      {
        Step step = await StepAsync(runId, run.WorkflowId, channel, resumeFrom, linked.Token)
            .ConfigureAwait(false);
        lostANode = step.LostANode;
        if (step.Restart is not { } restart)
        {
          break;
        }

        resumeFrom = restart;
      }

      // THE STREAM ENDING IS THE RUN SETTLING, WHICH IS NOT THE SAME AS SUCCEEDING. A document
      // that declares no output action produces no WorkflowOutputEvent, so the end of the stream
      // is the only signal every document gives - and the runtime reports a failed executor as an
      // event and then ends the graph normally, so a run whose node failed reaches here too. A run
      // that lost a node is FAILED rather than Completed: reporting success over a failed node is
      // the one answer a caller cannot detect.
      //
      // THE STREAM IS THE AUTHORITY, NOT THE RECORD. The publisher writes each node's state as
      // its fact arrives, on its own task, so the record can still be behind the stream at this
      // point - and a status read here would be a race the run's own outcome must not depend on.
      WorkflowRunStatus outcome = lostANode ? WorkflowRunStatus.Failed : WorkflowRunStatus.Completed;
      _ = await SettleAsync(runId, outcome, CancellationToken.None).ConfigureAwait(false);
      await channel.PublishAsync(WorkflowGraphEvent.Run(runId,
          lostANode ? WorkflowGraphEventKind.RunFailed : WorkflowGraphEventKind.RunCompleted,
          lostANode ? "a node failed; the run did not succeed." : null, DateTimeOffset.UtcNow),
          CancellationToken.None).ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
      WorkflowRunStatus stop = channel.PauseRequested
          ? WorkflowRunStatus.Paused
          : WorkflowRunStatus.Cancelled;
      _ = await SettleAsync(runId, stop, CancellationToken.None).ConfigureAwait(false);
      await channel.PublishAsync(WorkflowGraphEvent.Run(runId,
          stop == WorkflowRunStatus.Paused ? WorkflowGraphEventKind.RunPaused : WorkflowGraphEventKind.RunCancelled,
          null, DateTimeOffset.UtcNow), CancellationToken.None).ConfigureAwait(false);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      _ = await SettleAsync(runId, WorkflowRunStatus.Failed, CancellationToken.None).ConfigureAwait(false);
      await channel.PublishAsync(WorkflowGraphEvent.Run(runId, WorkflowGraphEventKind.RunFailed,
          ex.Message, DateTimeOffset.UtcNow), CancellationToken.None).ConfigureAwait(false);
    }
    finally
    {
      _ = _driving.TryRemove(runId, out _);
      channel.Complete();
    }
  }

  /// <summary>Streams one graph to its end, or to the boundary where the document changed.
  ///     <para>IT ANSWERS THE CHECKPOINT TO RESTART FROM, or null when the run reached its end.
  ///     The caller cannot tell an edit from a completion by the stream alone, so the decision is
  ///     made here where the boundary and the version are both in hand.</para></summary>
  /// <param name="runId">The run being driven.</param>
  /// <param name="workflowId">The definition it executes.</param>
  /// <param name="channel">The run's published facts.</param>
  /// <param name="from">The checkpoint to resume from, or null.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Step> StepAsync(int runId, int workflowId, RunChannel channel,
      CheckpointInfo? from, CancellationToken ct)
  {
    Result<WorkflowDefinition> loaded = await _store.GetAsync(workflowId, CancellationToken.None)
        .ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      throw new InvalidOperationException($"workflow #{workflowId} could not be read: "
          + loaded.Error.Message);
    }

    WorkflowDefinition definition = loaded.Value;
    Microsoft.Agents.AI.Workflows.Workflow graph = DeclarativeWorkflowBuilder.Build<string>(
        new StringReader(definition.Yaml), Options(runId, definition));
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using StreamingRun streaming = from is null
        ? await InProcessExecution.RunStreamingAsync(graph, string.Empty, NewCheckpointManager(),
            runId.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false)
        : await InProcessExecution.ResumeStreamingAsync(graph, from, NewCheckpointManager(), ct)
            .ConfigureAwait(false);
#pragma warning restore CA2007

    bool lostANode = false;
    SpeakingNodes speaking = new();
    await foreach (WorkflowEvent source in streaming.WatchStreamAsync(ct).ConfigureAwait(false))
    {
      if (WorkflowGraphEventMapper.Map(runId, source, DateTimeOffset.UtcNow) is not { } mapped)
      {
        continue;
      }

      WorkflowGraphEvent fact = speaking.Attribute(mapped);
      await channel.PublishAsync(fact, ct).ConfigureAwait(false);
      if (fact.Kind == WorkflowGraphEventKind.NodeFailed)
      {
        lostANode = true;
      }

      if (fact.Kind == WorkflowGraphEventKind.Checkpointed
          && await EditedAsync(definition, CancellationToken.None).ConfigureAwait(false))
      {
        return new Step(string.IsNullOrWhiteSpace(fact.Detail) ? null : new CheckpointInfo(
            runId.ToString(CultureInfo.InvariantCulture), fact.Detail), lostANode);
      }
    }

    return new Step(null, lostANode);
  }

  /// <summary>Attributes what a node said to the node that said it.
  ///     <para>THE RUNTIME DOES NOT SAY WHICH NODE SPOKE. An activity event carries the text and
  ///     nothing else, so the speaker is the node currently running - which is the last node the
  ///     stream started.
  ///     </para>
  ///     <para>THE TEXT RIDES THE SETTLE RECORD, not the moment it was said. A node's record is
  ///     replaced when it settles, so a message written while the node was still running would be
  ///     overwritten by the settle that followed it; carrying it forward is what makes the message
  ///     survive the node that produced it.</para></summary>
  private sealed class SpeakingNodes
  {
    private readonly Dictionary<string, string> _said = [];
    private string? _current;

    /// <summary>The fact as it should be recorded, or unchanged when the fact is not about
    ///     speaking.</summary>
    /// <param name="fact">The fact the stream produced.</param>
    public WorkflowGraphEvent Attribute(WorkflowGraphEvent fact)
    {
      ArgumentNullException.ThrowIfNull(fact);
      WorkflowGraphEvent attributed = fact;
      if (fact.Kind == WorkflowGraphEventKind.NodeStarted)
      {
        _current = fact.ActionId;
      }
      else if (fact.Kind == WorkflowGraphEventKind.NodeSpoke)
      {
        attributed = Spoke(fact);
      }
      else if (fact.Kind == WorkflowGraphEventKind.NodeSucceeded
          && _said.TryGetValue(fact.ActionId ?? string.Empty, out string? said))
      {
        attributed = fact with { Detail = said };
      }

      return attributed;
    }

    /// <summary>Records one message against the node that is running, and answers the fact that
    ///     says so.</summary>
    /// <param name="fact">The activity fact.</param>
    private WorkflowGraphEvent Spoke(WorkflowGraphEvent fact)
    {
      if (_current is not { Length: > 0 } speaker)
      {
        return fact;
      }

      string text = fact.Detail ?? string.Empty;
      _said[speaker] = text;
      return fact with { ActionId = speaker };
    }
  }

  /// <summary>What one graph attempt produced: the boundary to restart from when the document
  ///     changed underneath it, and whether a node of that attempt failed.
  ///     <para>BOTH TRAVEL TOGETHER because the caller needs them at the same moment: a restart
  ///     discards the attempt's failure, and the attempt that ends the run is the one whose
  ///     failure decides the run's status.</para></summary>
  /// <param name="Restart">The checkpoint to resume from, or null when the attempt reached its
  ///     end.</param>
  /// <param name="LostANode">True when a node of this attempt failed.</param>
  private sealed record Step(CheckpointInfo? Restart, bool LostANode);

  /// <summary>True when the stored document has moved past the version being executed.
  ///     <para>A DOCUMENT THAT CANNOT BE READ IS NOT AN EDIT. A storage fault must not restart a
  ///     run against a document nobody can produce, so the run keeps executing what it has.
  ///     </para></summary>
  /// <param name="executing">The document version being executed.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<bool> EditedAsync(WorkflowDefinition executing, CancellationToken ct)
  {
    Result<WorkflowDefinition> current = await _store.GetAsync(executing.Id, ct).ConfigureAwait(false);
    return current.IsSuccess && current.Value.Version != executing.Version;
  }

  /// <summary>Moves a run to <paramref name="status"/>, leaving a run that already reached a
  ///     terminal status where it is.
  ///     <para>A TERMINAL RUN IS FROZEN, so a second settle - the cancel command and the stream
  ///     ending, say - must not throw over a status that is already correct.</para></summary>
  /// <param name="runId">The run to settle.</param>
  /// <param name="status">The status to move to.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<bool>> SettleAsync(int runId, WorkflowRunStatus status, CancellationToken ct)
  {
    Result<WorkflowRun> loaded = await _store.GetRunAsync(runId, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return Result.Failure<bool>(loaded.Error);
    }

    if (loaded.Value.IsTerminal || loaded.Value.Status == status)
    {
      return Result.Success(true);
    }

    Result<WorkflowRun> saved = await _store.UpdateRunAsync(
        loaded.Value.SetStatus(status, DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
    return saved.IsSuccess ? Result.Success(true) : Result.Failure<bool>(saved.Error);
  }

  /// <summary>Holds one run's published facts and its cancellation, so a subscriber reads a stream
  ///     rather than polling a status.
  ///     <para>EVERY SUBSCRIBER SEES EVERY FACT. A run has several readers at once - the change
  ///     publisher records what happened, a graph view renders it, a test asserts it - and a
  ///     channel that handed each fact to whichever reader asked first would leave the others
  ///     waiting for a fact that had already been consumed. Each subscriber therefore holds its
  ///     own cursor into one append-only log.</para>
  ///     <para>A SUBSCRIBER THAT ARRIVES LATE STILL SEES THE WHOLE RUN, because the log is not
  ///     drained by reading it. That is what makes a view opened mid-run render the nodes that
  ///     already finished rather than a blank graph.</para></summary>
  private sealed class RunChannel : IDisposable
  {
    private readonly Lock _gate = new();
    private readonly List<WorkflowGraphEvent> _log = [];
    private readonly List<TaskCompletionSource> _waiters = [];
    private readonly CancellationTokenSource _cancelled = new();
    private int _pauseRequested;
    private bool _completed;

    public CancellationToken Token => _cancelled.Token;

    /// <summary>True when the stop that ended this run was a pause rather than a cancel.
    ///     </summary>
    public bool PauseRequested => Volatile.Read(ref _pauseRequested) == 1;

    public void Cancel() => _cancelled.Cancel();

    /// <summary>Asks the run to stop at its next boundary and stay resumable.</summary>
    public void Pause()
    {
      _ = Interlocked.Exchange(ref _pauseRequested, 1);
      _cancelled.Cancel();
    }

    public Task PublishAsync(WorkflowGraphEvent fact, CancellationToken ct)
    {
      lock (_gate)
      {
        _log.Add(fact);
        Wake();
      }

      _ = ct;
      return Task.CompletedTask;
    }

    public void Complete()
    {
      lock (_gate)
      {
        _completed = true;
        Wake();
      }
    }

    /// <summary>Reads one subscriber's view of the run, from the beginning of the log to its end.
    ///     </summary>
    /// <param name="ct">Cancellation; cancelling ends the reader's stream.</param>
    public async IAsyncEnumerable<WorkflowGraphEvent> ReadAsync(
        [EnumeratorCancellation] CancellationToken ct)
    {
      int cursor = 0;
      while (true)
      {
        WorkflowGraphEvent? next = null;
        TaskCompletionSource more;
        lock (_gate)
        {
          if (cursor < _log.Count)
          {
            next = _log[cursor++];
            more = null!;
          }
          else if (_completed)
          {
            yield break;
          }
          else
          {
            more = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add(more);
          }
        }

        if (next is not null)
        {
          yield return next;
          continue;
        }

        try
        {
          await more.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
          lock (_gate)
          {
            _ = _waiters.Remove(more);
          }
        }
      }
    }

    /// <summary>Wakes every reader waiting for the next fact.</summary>
    private void Wake()
    {
      TaskCompletionSource[] waiting = [.. _waiters];
      _waiters.Clear();
      foreach (TaskCompletionSource waiter in waiting)
      {
        _ = waiter.TrySetResult();
      }
    }

    public void Dispose() => _cancelled.Dispose();
  }
}
