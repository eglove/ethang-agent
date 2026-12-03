using System.Collections.Concurrent;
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
///     </summary>
public sealed class DeclarativeWorkflowGraphRunner : IWorkflowGraphRunner, IDisposable
{
  private readonly IWorkflowStore _store;
  private readonly IWorkflowYamlValidator _validator;
  private readonly ICheckpointStore<JsonElement> _checkpoints;
  private readonly Func<int, ResponseAgentProvider> _agents;
  private readonly ConcurrentDictionary<int, RunChannel> _runs = new();
  private readonly CancellationTokenSource _lifetime = new();
  private bool _disposed;

  /// <summary>Builds a runner over the store it reads definitions from and the checkpoint store
  ///     it writes to.</summary>
  /// <param name="store">The workflow store.</param>
  /// <param name="validator">The validator, used to refuse a document before a run starts.
  ///     </param>
  /// <param name="checkpoints">The checkpoint store.</param>
  /// <param name="agents">The agent provider each run is built against, keyed by run id, or null
  ///     to build every run against a provider that refuses agent invocation. A provider holds a
  ///     run's concurrency gate, so it is created per run rather than shared.</param>
  public DeclarativeWorkflowGraphRunner(IWorkflowStore store, IWorkflowYamlValidator validator,
      ICheckpointStore<JsonElement> checkpoints, Func<int, ResponseAgentProvider>? agents = null)
  {
    _store = store ?? throw new ArgumentNullException(nameof(store));
    _validator = validator ?? throw new ArgumentNullException(nameof(validator));
    ArgumentNullException.ThrowIfNull(checkpoints);
    _checkpoints = checkpoints;
    _agents = agents ?? (_ => new ValidationOnlyAgentProvider());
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

    Microsoft.Agents.AI.Workflows.Workflow graph = DeclarativeWorkflowBuilder.Build<string>(
        new StringReader(definition.Value.Yaml), Options(runId));
    // THE RUN IS MARKED RUNNING BEFORE IT IS HANDED TO THE RUNTIME, so a second start is
    // refused rather than launching a second execution of the same run.
    Result<WorkflowRun> started = await _store.UpdateRunAsync(
        run.Start(DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
    if (!started.IsSuccess)
    {
      return Result.Failure<bool>(started.Error);
    }

    RunChannel channel = _runs.GetOrAdd(runId, _ => new RunChannel());
    _ = Task.Run(() => DriveAsync(runId, graph, channel, null, ct), CancellationToken.None);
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

    Result<WorkflowDefinition> definition = await _store.GetAsync(run.WorkflowId, ct).ConfigureAwait(false);
    if (!definition.IsSuccess)
    {
      return Result.Failure<bool>(definition.Error);
    }

    string? checkpoint = run.CheckpointId;
    if (string.IsNullOrWhiteSpace(checkpoint))
    {
      return Result.Failure<bool>(new DomainError("InvalidTransition",
          $"run #{runId} has no checkpoint to resume from."));
    }

    Microsoft.Agents.AI.Workflows.Workflow graph = DeclarativeWorkflowBuilder.Build<string>(
        new StringReader(definition.Value.Yaml), Options(runId));
    CheckpointInfo from = new(runId.ToString(System.Globalization.CultureInfo.InvariantCulture), checkpoint);
    RunChannel channel = _runs.GetOrAdd(runId, _ => new RunChannel());
    _ = Task.Run(() => DriveAsync(runId, graph, channel, from, ct), CancellationToken.None);
    return Result.Success(true);
  }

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

    // The pause lands at the next node boundary: the runtime finishes the superstep it is in and
    // the checkpoint it commits is what a resume starts from.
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

  private DeclarativeWorkflowOptions Options(int runId) => new(_agents(runId));

  /// <summary>Drives one run to its end, publishing every fact it produces.</summary>
  private async Task DriveAsync(int runId, Microsoft.Agents.AI.Workflows.Workflow graph,
      RunChannel channel, CheckpointInfo? from, CancellationToken ct)
  {
    using CancellationTokenSource linked =
        CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token, channel.Token);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using StreamingRun run = from is null
          ? await InProcessExecution.RunStreamingAsync(graph, string.Empty, NewCheckpointManager(),
              runId.ToString(System.Globalization.CultureInfo.InvariantCulture), linked.Token)
              .ConfigureAwait(false)
          : await InProcessExecution.ResumeStreamingAsync(graph, from, NewCheckpointManager(), linked.Token)
              .ConfigureAwait(false);
#pragma warning restore CA2007

      await foreach (WorkflowEvent source in run.WatchStreamAsync(linked.Token).ConfigureAwait(false))
      {
        if (WorkflowGraphEventMapper.Map(runId, source, DateTimeOffset.UtcNow) is { } fact)
        {
          await channel.PublishAsync(fact, linked.Token).ConfigureAwait(false);
        }
      }

      // THE STREAM ENDING IS THE RUN COMPLETING. A document that declares no output action
      // produces no WorkflowOutputEvent, so the end of the stream is the only signal every
      // document gives; the run's status is recorded here rather than left to the caller.
      _ = await SettleAsync(runId, WorkflowRunStatus.Completed, CancellationToken.None).ConfigureAwait(false);
      await channel.PublishAsync(WorkflowGraphEvent.Run(runId, WorkflowGraphEventKind.RunCompleted,
          null, DateTimeOffset.UtcNow), CancellationToken.None).ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
      _ = await SettleAsync(runId, WorkflowRunStatus.Cancelled, CancellationToken.None).ConfigureAwait(false);
      await channel.PublishAsync(WorkflowGraphEvent.Run(runId, WorkflowGraphEventKind.RunCancelled,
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
      channel.Complete();
    }
  }

  private CheckpointManager NewCheckpointManager() => CheckpointManager.CreateJson(_checkpoints);

  private async Task<Result<bool>> SettleAsync(int runId, WorkflowRunStatus status, CancellationToken ct)
  {
    Result<WorkflowRun> loaded = await _store.GetRunAsync(runId, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return Result.Failure<bool>(loaded.Error);
    }

    Result<WorkflowRun> saved = await _store.UpdateRunAsync(
        loaded.Value.SetStatus(status, DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
    return saved.IsSuccess ? Result.Success(true) : Result.Failure<bool>(saved.Error);
  }

  /// <summary>Holds one run's published facts and its cancellation, so a subscriber reads a stream
  ///     rather than polling a status.</summary>
  private sealed class RunChannel : IDisposable
  {
    private readonly ConcurrentQueue<WorkflowGraphEvent> _pending = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _cancelled = new();
    private bool _completed;

    public CancellationToken Token => _cancelled.Token;

    public void Cancel() => _cancelled.Cancel();

    public async Task PublishAsync(WorkflowGraphEvent fact, CancellationToken ct)
    {
      _pending.Enqueue(fact);
      _ = _signal.Release();
      await Task.CompletedTask.ConfigureAwait(false);
      _ = ct;
    }

    public void Complete()
    {
      _completed = true;
      _ = _signal.Release();
    }

    public async IAsyncEnumerable<WorkflowGraphEvent> ReadAsync(
        [EnumeratorCancellation] CancellationToken ct)
    {
      while (true)
      {
        while (_pending.TryDequeue(out WorkflowGraphEvent? fact))
        {
          yield return fact;
        }

        if (_completed)
        {
          yield break;
        }

        await _signal.WaitAsync(ct).ConfigureAwait(false);
      }
    }

    public void Dispose()
    {
      _cancelled.Dispose();
      _signal.Dispose();
    }
  }
}
