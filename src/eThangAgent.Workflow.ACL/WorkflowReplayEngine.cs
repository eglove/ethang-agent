using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using eThangAgent.Roslyn.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Workflow.ACL;

/// <summary>The replay engine one run's script calls into: it decides, per call, whether the
///     journal already answers for that id or the call runs for real.
///     <para>RESUME IS REPLAY, NOT REHYDRATION. The script re-executes from the top and this
///     engine walks its journal forward, matching each call to the row recorded under its id. A
///     call recorded as succeeded answers from the record and its body never runs; the first call
///     with no row executes for real; a call recorded as failed executes again, which is the
///     repair-then-resume contract.</para>
///     <para>EVERY SETTLE IS WRITTEN BEFORE THE SCRIPT MOVES ON. The journal row is persisted as
///     each call settles rather than at the end of the run, so a process kill loses at most the
///     call that was in flight.</para>
///     <para>THE ENGINE OWNS NO POLICY ABOUT WHAT A STEP MEANS. It records what happened and
///     answers what was recorded; whether a failure fails the run, and what a fan-out does with a
///     failing item, belongs to the call that asked.</para></summary>
/// <param name="runId">The run whose journal this engine reads and writes.</param>
/// <param name="journal">The journal as it stands when the script starts.</param>
/// <param name="store">Where each settle is written.</param>
/// <param name="sessions">The launcher a session call goes through.</param>
/// <param name="gate">The completion gate a settled session is judged by, or null when the host
///     wired none.</param>
/// <param name="events">Where the run's facts are published, or null when the host keeps none.
///     </param>
/// <param name="clock">The clock.</param>
public sealed class WorkflowReplayEngine(int runId, WorkflowJournal journal, IWorkflowStore store,
    IWorkflowSessionRunner sessions, IWorkflowCompletionGate? gate,
    Action<WorkflowGraphEvent>? events, Func<DateTimeOffset> clock) : IWorkflowCallContext
{
  private readonly IWorkflowStore _store = store ?? throw new ArgumentNullException(nameof(store));
  private readonly IWorkflowSessionRunner _sessions =
      sessions ?? throw new ArgumentNullException(nameof(sessions));
  private readonly IWorkflowCompletionGate? _gate = gate;
  private readonly Action<WorkflowGraphEvent>? _events = events;
  private readonly Func<DateTimeOffset> _clock = clock ?? throw new ArgumentNullException(nameof(clock));
  private readonly Lock _gateLock = new();
  private WorkflowJournal _journal = journal ?? throw new ArgumentNullException(nameof(journal));

  /// <summary>The run's pause and cancellation state, or null on a host that drives no run - a
  ///     test engine then never pauses and never cancels.</summary>
  public WorkflowRunScope? Scope { get; init; }

  /// <summary>How many session launches may be in flight at once, or null to bound nothing. A
  ///     workflow that declares a limit passes its gate here, so a script's fan-out is bounded by
  ///     the definition's own number.</summary>
  public WorkflowConcurrencyGate? Slots { get; init; }


  /// <summary>The journal as it now stands, including every call this script settled.</summary>
  public WorkflowJournal Journal
  {
    get
    {
      lock (_gateLock)
      {
        return _journal;
      }
    }
  }

  /// <inheritdoc />
  public async Task<object?> StepAsync(string stepId, Func<Task<object?>> body, CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(body);
    AtCallBoundary();
    if (Replay(stepId) is { } recorded)
    {
      return new RecordedValue(recorded.Value ?? string.Empty);
    }

    DateTimeOffset startedAt = _clock();
    Publish(WorkflowGraphEvent.Node(runId, WorkflowGraphEventKind.NodeStarted, stepId, null, startedAt));
    object? value;
    try
    {
      value = await body().ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
      throw;
    }
    // Named decision (CA1031): a step body's exception fails the step and the run, carrying the
    // exception's message - that is the contract, not an escape hatch.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
    {
      await SettleFailedAsync(stepId, WorkflowStepKind.Step, ex.Message, startedAt, ct)
          .ConfigureAwait(false);
      throw;
    }
#pragma warning restore CA1031 // Do not catch general exception types

    await SettleAsync(stepId, WorkflowStepKind.Step, value, startedAt, ct).ConfigureAwait(false);
    return value;
  }

  /// <inheritdoc />
  public async Task<string> AgentAsync(string stepId, string prompt, string? label, string? model,
      CancellationToken ct)
  {
    AtCallBoundary();
    if (Replay(stepId) is { } recorded)
    {
      return Read<string>(recorded.Value) ?? string.Empty;
    }

    DateTimeOffset startedAt = _clock();
    Publish(WorkflowGraphEvent.Node(runId, WorkflowGraphEventKind.NodeStarted, stepId, null, startedAt));
    Launch launched = await LaunchAsync(stepId, prompt, label ?? stepId, ct).ConfigureAwait(false);
    if (launched.Refusal is { } refusal)
    {
      await SettleFailedAsync(stepId, WorkflowStepKind.Agent, refusal, startedAt, ct).ConfigureAwait(false);
      throw new InvalidOperationException(refusal);
    }

    string report = launched.Report ?? string.Empty;
    await SettleAsync(stepId, WorkflowStepKind.Agent, report, startedAt, ct).ConfigureAwait(false);
    return report;
  }

  /// <summary>Launches the session one call asks for, answering its report or why it could not
  ///     count as done.
  ///     <para>THE RUN'S DECLARED LIMIT BOUNDS ITS IN-FLIGHT SESSIONS. A script's fan-out is
  ///     concurrent, so without this a workflow that declared two sessions at a time would launch
  ///     all of them.</para></summary>
  /// <param name="stepId">The call's id.</param>
  /// <param name="prompt">What the session is asked to do.</param>
  /// <param name="label">The cell label.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Launch> LaunchAsync(string stepId, string prompt, string label, CancellationToken ct)
  {
    WorkflowSessionRequest request = WorkflowSessionRequest.New(prompt, label, null,
        Slots?.MaxConcurrency ?? WorkflowDefinition.DefaultMaxConcurrency);
    using IDisposable? slot = Slots is null ? null : await Slots.AcquireAsync(ct).ConfigureAwait(false);
    Result<WorkflowSessionOutcome> settled = await _sessions.RunAsync(request, ct).ConfigureAwait(false);
    if (!settled.IsSuccess)
    {
      return new Launch(null, $"the session step '{stepId}' could not launch: {settled.Error.Message}");
    }

    WorkflowSessionOutcome outcome = settled.Value;
    if (!outcome.IsSuccess)
    {
      return new Launch(null, $"the session step '{stepId}' failed in session '{outcome.SessionId}': "
          + (string.IsNullOrWhiteSpace(outcome.Report) ? "the session reported nothing." : outcome.Report));
    }

    string? refusal = await GateRefusalAsync(stepId, outcome.SessionId, ct).ConfigureAwait(false);
    return new Launch(outcome.Report ?? string.Empty, refusal);
  }

  /// <summary>What one launch produced: the session's report, and why it may not count as done when
  ///     it may not.
  ///     <para>THE TWO TRAVEL TOGETHER because a caller that read one without the other would record
  ///     a report for a call the gate refused.</para></summary>
  /// <param name="Report">The session's report, or null when it never settled.</param>
  /// <param name="Refusal">Why the call cannot count as done, or null when it can.</param>
  private sealed record Launch(string? Report, string? Refusal);

  /// <summary>Why a settled session may not count as done, or null when it may.
  ///     <para>THE GATE IS CONSULTED ONLY FOR A SESSION THAT SETTLED AS DONE, and only when the
  ///     host wired one: a host with no gate judges nothing, which is a different fact from a
  ///     gate that refused.</para></summary>
  private async Task<string?> GateRefusalAsync(string stepId, string sessionId, CancellationToken ct)
  {
    if (_gate is null)
    {
      return null;
    }

    Result<bool> allowed = await _gate.EvaluateAsync(sessionId, ct).ConfigureAwait(false);
    return allowed.IsSuccess
        ? Unbacked(stepId, sessionId, allowed.Value)
        : Unanswered(stepId, sessionId, allowed.Error);
  }

  /// <summary>The refusal for a gate that answered, or null when it allowed completion.</summary>
  private static string? Unbacked(string stepId, string sessionId, bool allowed) =>
      allowed ? null : $"the session step '{stepId}' settled in session '{sessionId}' but its work cannot be backed.";

  /// <summary>The refusal for a gate that could not answer.</summary>
  private static string Unanswered(string stepId, string sessionId, DomainError error) =>
      $"the session step '{stepId}' settled in session '{sessionId}' but the completion gate could "
      + $"not answer: {error.Message}";


  /// <inheritdoc />
  public async Task<IReadOnlyList<TResult>> ParallelAsync<T, TResult>(string stepId,
      IEnumerable<T> items, Func<T, int, Task<TResult>> body, int maxConcurrency,
      CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(items);
    ArgumentNullException.ThrowIfNull(body);
    AtCallBoundary();
    IReadOnlyList<T> input = [.. items];

    // A FAN-OUT WHOSE EVERY ITEM IS ALREADY RECORDED REPLAYS WHOLE, and one that is partly
    // recorded runs only the items with no outcome - so a resume after repair re-runs the item
    // that failed and the ones that never started, and nothing else.
    ConcurrentDictionary<int, WorkflowItemRecord> settled = RecordedItems(stepId);
    List<int> pending = [.. Enumerable.Range(0, input.Count).Where(index => !settled.ContainsKey(index))];
    if (pending.Count > 0)
    {
      DateTimeOffset startedAt = _clock();
      Publish(WorkflowGraphEvent.Node(runId, WorkflowGraphEventKind.NodeStarted, stepId, null, startedAt));
      await RunItemsAsync(input, body, maxConcurrency, pending, settled, ct).ConfigureAwait(false);
      await SettleFanOutAsync(stepId, WorkflowStepKind.Parallel, input.Count, settled, startedAt, ct)
          .ConfigureAwait(false);
    }

    // THE FIRST ITEM THAT FAILED FAILS THE RUN, naming the item. The items already in flight were
    // allowed to settle before this point, so nothing is left running that nothing waits for.
    return FirstFailure(stepId, input.Count, settled) is { } failure
        ? throw new InvalidOperationException(failure)
        : [.. Enumerable.Range(0, input.Count).Select(index => Read<TResult>(settled[index].Value))];
  }

  /// <inheritdoc />
  public async Task<IReadOnlyList<WorkflowItemOutcome<TResult>>> ParallelSettledAsync<T, TResult>(
      string stepId, IEnumerable<T> items, Func<T, int, Task<TResult>> body, int maxConcurrency,
      CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(items);
    ArgumentNullException.ThrowIfNull(body);
    AtCallBoundary();
    IReadOnlyList<T> input = [.. items];
    ConcurrentDictionary<int, WorkflowItemRecord> settled = RecordedItems(stepId);
    List<int> pending = [.. Enumerable.Range(0, input.Count).Where(index => !settled.ContainsKey(index))];
    if (pending.Count > 0)
    {
      DateTimeOffset startedAt = _clock();
      Publish(WorkflowGraphEvent.Node(runId, WorkflowGraphEventKind.NodeStarted, stepId, null, startedAt));
      await RunItemsAsync(input, body, maxConcurrency, pending, settled, ct).ConfigureAwait(false);
      await SettleFanOutAsync(stepId, WorkflowStepKind.ParallelSettled, input.Count, settled, startedAt, ct)
          .ConfigureAwait(false);
    }

    // AN ITEM'S FAILURE IS THAT ITEM'S OUTCOME: the fan-out completes and carries the error as
    // data, so a resume does not re-run the items that already settled.
    return [.. Enumerable.Range(0, input.Count).Select(index =>
    {
      WorkflowItemRecord record = settled[index];
      return record.Error is null
          ? WorkflowItemOutcomes.Success(index, Read<TResult>(record.Value))
          : WorkflowItemOutcomes.Failure<TResult>(index, record.Error);
    })];
  }

  /// <inheritdoc />
  public T Value<T>(string stepId) => Read<T>((_journal.Find(stepId)
      ?? throw new InvalidOperationException(
          $"the step '{stepId}' has no recorded value; Workflow.Value reads a step that already ran.")).Value);

  /// <inheritdoc />
  public void Log(string message) =>
      Publish(WorkflowGraphEvent.Run(runId, WorkflowGraphEventKind.NodeSpoke, message, _clock()));

  /// <inheritdoc />
  public void Fail(string reason) =>
      throw new InvalidOperationException(
          string.IsNullOrWhiteSpace(reason)
              ? "Workflow.Fail was called with no reason."
              : $"the workflow failed: {reason}");

  /// <summary>The row that answers <paramref name="stepId"/> without running its body, or null
  ///     when the call must execute.
  ///     <para>ONLY A SUCCEEDED ROW REPLAYS. A failed row re-executes, and a row that is still
  ///     Running belongs to a call the process died inside, so it re-executes too.</para>
  ///     <para>A CALL THE JOURNAL HAS NEVER SEEN, SITTING AFTER A RECORDED FAILURE, IS REFUSED.
  ///     The script has reached a call the run never got to, which means the script changed
  ///     shape since the run started; re-running from here would silently redo work the journal
  ///     already covers, so the misalignment is named instead.</para></summary>
  /// <param name="stepId">The call's id.</param>
  private WorkflowStepState? Replay(string stepId)
  {
    WorkflowStepState? recorded = _journal.Find(stepId);
    return recorded switch
    {
      { IsSucceeded: true } => recorded,
      null when _journal.IsAfterAFailure(stepId) => throw new InvalidOperationException(
          $"the step '{stepId}' has no recorded outcome but sits after a recorded failure; the "
          + "script no longer lines up with the journal this run recorded, so it cannot be resumed "
          + "from here."),
      _ => null,
    };
  }

  /// <summary>Runs the pending items with at most <paramref name="maxConcurrency"/> in flight,
  ///     recording each item's outcome as it settles.
  ///     <para>THE RESULTS ARE KEYED BY INDEX, so completion order never reaches the script: the
  ///     caller reads them back in input order.</para>
  ///     <para>AN ITEM'S EXCEPTION IS ITS OUTCOME. Whether that fails the run is decided by the
  ///     caller, which is the only difference between the two fan-outs.</para></summary>
  private static async Task RunItemsAsync<T, TResult>(IReadOnlyList<T> input,
      Func<T, int, Task<TResult>> body, int maxConcurrency, IReadOnlyList<int> pending,
      ConcurrentDictionary<int, WorkflowItemRecord> settled, CancellationToken ct)
  {
    int limit = WorkflowSessionRequest.RequireConcurrency(maxConcurrency);
    using SemaphoreSlim slots = new(limit, limit);
    List<Task> running = [];
    foreach (int index in pending)
    {
      await slots.WaitAsync(ct).ConfigureAwait(false);
      int captured = index;
      running.Add(Task.Run(async () =>
      {
        try
        {
          TResult value = await body(input[captured], captured).ConfigureAwait(false);
          settled[captured] = new WorkflowItemRecord(JsonValueProjection.ToJson(value), null);
        }
        catch (OperationCanceledException)
        {
          throw;
        }
        // Named decision (CA1031): an item's failure is that item's outcome, which is what the
        // fan-out records; the caller decides whether it fails the run.
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex)
        {
          settled[captured] = new WorkflowItemRecord(null, ex.Message);
        }
#pragma warning restore CA1031 // Do not catch general exception types
        finally
        {
          _ = slots.Release();
        }
      }, ct));
    }

    // EVERY ITEM IS AWAITED, INCLUDING AFTER ONE FAILS: a fan-out that abandoned its in-flight
    // items would leave sessions running that nothing is waiting for.
    await Task.WhenAll(running).ConfigureAwait(false);
  }

  /// <summary>The failure sentence for the first item that failed, or null when every item
  ///     produced a value.</summary>
  private static string? FirstFailure(string stepId, int count,
      ConcurrentDictionary<int, WorkflowItemRecord> settled)
  {
    int failed = Enumerable.Range(0, count)
        .FirstOrDefault(index => settled[index].Error is not null, -1);
    return failed < 0
        ? null
        : $"the fan-out '{stepId}' failed at item {failed.ToString(CultureInfo.InvariantCulture)}: "
            + settled[failed].Error;
  }

  /// <summary>The item outcomes already recorded for <paramref name="stepId"/>, keyed by index.
  ///     <para>IT READS THE JOURNAL, NOT A FIELD. A resume builds a new engine over the journal the
  ///     previous run wrote, so an in-memory map would be empty and a resumed fan-out would re-run
  ///     every item - which is the whole failure the journal exists to prevent.</para></summary>
  /// <param name="stepId">The fan-out's id.</param>
  private ConcurrentDictionary<int, WorkflowItemRecord> RecordedItems(string stepId)
  {
    WorkflowStepState? row = _journal.Find(stepId);
    if (row is not { IsSucceeded: true } || string.IsNullOrEmpty(row.Value))
    {
      return new ConcurrentDictionary<int, WorkflowItemRecord>();
    }

    List<WorkflowItemRecord>? recorded = JsonSerializer.Deserialize<List<WorkflowItemRecord>>(row.Value);
    return recorded is null
        ? new ConcurrentDictionary<int, WorkflowItemRecord>()
        : new ConcurrentDictionary<int, WorkflowItemRecord>(
            recorded.Select((item, index) => KeyValuePair.Create(index, item)));
  }

  /// <summary>Records a settled call and publishes the fact.</summary>
  private async Task SettleAsync(string stepId, WorkflowStepKind kind, object? value,
      DateTimeOffset startedAt, CancellationToken ct)
  {
    string json = JsonValueProjection.ToJson(value);
    await RecordAsync(WorkflowStepState.Checked(stepId, kind, WorkflowNodeStatus.Succeeded,
        json, startedAt, _clock(), Preview(json)), ct).ConfigureAwait(false);
    Publish(WorkflowGraphEvent.Node(runId, WorkflowGraphEventKind.NodeSucceeded, stepId,
        Preview(json), _clock()));
  }

  /// <summary>Records a failed call and publishes the fact.</summary>
  private async Task SettleFailedAsync(string stepId, WorkflowStepKind kind, string reason,
      DateTimeOffset startedAt, CancellationToken ct)
  {
    await RecordAsync(WorkflowStepState.Checked(stepId, kind, WorkflowNodeStatus.Failed, null,
        startedAt, _clock(), reason), ct).ConfigureAwait(false);
    Publish(WorkflowGraphEvent.Node(runId, WorkflowGraphEventKind.NodeFailed, stepId, reason, _clock()));
  }

  /// <summary>Records a fan-out's settle, carrying every item's outcome so a resume can skip the
  ///     items that already ran.</summary>
  private async Task SettleFanOutAsync(string stepId, WorkflowStepKind kind, int count,
      ConcurrentDictionary<int, WorkflowItemRecord> settled, DateTimeOffset startedAt,
      CancellationToken ct)
  {
    List<WorkflowItemRecord> ordered = [.. Enumerable.Range(0, count)
        .Select(index => settled.TryGetValue(index, out WorkflowItemRecord? record)
            ? record
            : new WorkflowItemRecord(null, "the item never ran."))];
    string json = JsonSerializer.Serialize(ordered);
    string? firstError = ordered.FirstOrDefault(item => item.Error is not null)?.Error;
    WorkflowNodeStatus status = kind == WorkflowStepKind.Parallel && firstError is not null
        ? WorkflowNodeStatus.Failed
        : WorkflowNodeStatus.Succeeded;
    await RecordAsync(WorkflowStepState.Checked(stepId, kind, status,
        status == WorkflowNodeStatus.Succeeded ? json : null, startedAt, _clock(),
        firstError ?? Preview(json)), ct).ConfigureAwait(false);
    WorkflowGraphEventKind kind2 = status == WorkflowNodeStatus.Succeeded
        ? WorkflowGraphEventKind.NodeSucceeded
        : WorkflowGraphEventKind.NodeFailed;
    Publish(WorkflowGraphEvent.Node(runId, kind2, stepId, firstError ?? Preview(json), _clock()));
  }

  /// <summary>Writes one row and folds it into the in-memory journal.
  ///     <para>A WRITE THAT FAILS DOES NOT FAIL THE CALL. The call already did its work; losing
  ///     the record means a resume repeats it, which is worse than the alternative only if the
  ///     record could have been written - so the failure is surfaced on the run's facts and the
  ///     script continues.</para></summary>
  private async Task RecordAsync(WorkflowStepState state, CancellationToken ct)
  {
    lock (_gateLock)
    {
      _journal = _journal.Record(state);
    }

    Result<WorkflowStepState> saved = await _store.RecordStepAsync(runId, state, ct).ConfigureAwait(false);
    if (!saved.IsSuccess)
    {
      Publish(WorkflowGraphEvent.Run(runId, WorkflowGraphEventKind.NodeSpoke,
          $"the journal could not record step '{state.StepId}': {saved.Error.Message}", _clock()));
    }
  }

  /// <summary>Publishes one fact, or does nothing when the host keeps none.</summary>
  private void Publish(WorkflowGraphEvent fact) => _events?.Invoke(fact);

  /// <summary>Stops the script at a call boundary when the run has been asked to pause, or when it
  ///     has been cancelled.
  ///     <para>IT RUNS BEFORE THE REPLAY CHECK, so a paused run stops at the call it had reached
  ///     rather than after answering the next one - and a resume replays from a journal that
  ///     describes exactly what had settled.</para></summary>
  private void AtCallBoundary()
  {
    if (Scope is null)
    {
      return;
    }

    Scope.Token.ThrowIfCancellationRequested();
    Scope.ThrowIfPaused();
  }

  /// <summary>Projects a recorded value onto the type the script asked for.
  ///     <para>A RECORDED VALUE IS JSON, so it comes back as the projected shape rather than the
  ///     type the script declared - the serializer cannot be handed a script-declared type
  ///     without pinning the submission assembly for the process lifetime.</para></summary>
  private static T Read<T>(string? json) =>
      string.IsNullOrEmpty(json) ? default! : JsonSerializer.Deserialize<T>(json)!;

  /// <summary>A bounded preview of a recorded value, for a step's detail.</summary>
  private static string? Preview(string? json) =>
      string.IsNullOrEmpty(json) ? null : Bounded(json);

  /// <summary><paramref name="json"/> cut to the preview length.</summary>
  private static string Bounded(string json) => json.Length <= 200 ? json : json[..200] + "...";

  /// <summary>One item's recorded outcome: its value as JSON, or the error that stopped it.
  ///     <para>IT IS NESTED AND INTERNAL BECAUSE IT IS THE JOURNAL ROW'S SHAPE, not a type a
  ///     caller handles: a fan-out's outcomes are read back through
  ///     <see cref="WorkflowItemOutcome{T}"/>.</para></summary>
  /// <param name="Value">The item's value as JSON, or null when it failed.</param>
  /// <param name="Error">Why the item failed, or null when it produced a value.</param>
  internal sealed record WorkflowItemRecord(string? Value, string? Error);
}
