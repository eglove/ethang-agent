using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using eThangAgent.Roslyn.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Workflow.ACL;

/// <summary>Executes a workflow's C# script on the harness's own exec engine, and answers a resume
///     by replaying it against the journal the run recorded.
///     <para>THE SCRIPT IS COMPILED ONCE PER EXECUTION AND RUNS IN A COLLECTIBLE
///     <c>AssemblyLoadContext</c>. The engine owns that contract - the leak it prevents is
///     measured in its own file - so this runner reuses the engine rather than compiling
///     anything itself. The engine is copied per run with a globals factory that carries the
///     run's replay engine, which is what gives the script its <c>Workflow</c> member.</para>
///     <para>RESUME IS REPLAY. A resumed run re-executes the script from the top and the replay
///     engine answers each call from its journal row, so no completed step runs twice. Nothing
///     is rehydrated and no checkpoint is read: the journal is the whole of the resume state.
///     </para>
///     <para>THE RUN OWNS ITS OWN SCOPE. Cancelling a run cancels its in-flight sessions and its
///     script's synchronous surfaces; pausing it stops the script at its next call boundary,
///     never mid-call.</para>
///     <para>ONE DRIVER PER RUN. Two drivers on one run would execute the script twice and
///     record every step twice, so a start or a resume of a run this process is already driving
///     is refused rather than duplicated.</para></summary>
/// <param name="store">The definitions, runs and journals.</param>
/// <param name="engine">The exec engine whose compilation and execution path is reused.</param>
/// <param name="sessions">The launcher a <c>Workflow.Agent</c> call goes through.</param>
/// <param name="clock">The clock.</param>
public sealed class WorkflowScriptRunner(IWorkflowStore store, IExecEngine engine,
    IWorkflowSessionRunner sessions, Func<DateTimeOffset>? clock = null)
    : IWorkflowGraphRunner, IWorkflowRunLiveness, IDisposable
{
  private readonly IWorkflowStore _store = store ?? throw new ArgumentNullException(nameof(store));
  private readonly IExecEngine _engine = engine ?? throw new ArgumentNullException(nameof(engine));
  private readonly IWorkflowSessionRunner _sessions =
      sessions ?? throw new ArgumentNullException(nameof(sessions));
  private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
  private readonly ConcurrentDictionary<int, DrivenRun> _driven = new();
  private readonly ConcurrentDictionary<int, RunChannel> _channels = new();
  private bool _disposed;

  /// <inheritdoc />
  public bool IsBeingDriven(int runId) => _driven.ContainsKey(runId);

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

    if (_driven.ContainsKey(runId))
    {
      return Result.Failure<bool>(AlreadyDriving(runId));
    }

    // WHETHER A RUN IS ADVANCING IS THIS PROCESS'S KNOWLEDGE, NOT A STATUS COLUMN'S. A run
    // left Running by a process that is gone blocks nothing: it is settled here, with the
    // reason recorded, so one dead process cannot outlive the failure it caused.
    if (await SettleAbandonedAsync(run, ct).ConfigureAwait(false) is { } alreadyRunning)
    {
      return Result.Failure<bool>(alreadyRunning);
    }

    Result<WorkflowDefinition> loadedDefinition = await _store.GetAsync(run.WorkflowId, ct)
        .ConfigureAwait(false);
    if (!loadedDefinition.IsSuccess)
    {
      return Result.Failure<bool>(loadedDefinition.Error);
    }

    WorkflowDefinition definition = loadedDefinition.Value;
    Result<string> script = ScriptOf(definition);
    if (!script.IsSuccess)
    {
      return Result.Failure<bool>(script.Error);
    }

    Result<WorkflowScriptReport> report = ScriptValidator.Validate(script.Value);
    if (!report.IsSuccess)
    {
      return Result.Failure<bool>(report.Error);
    }

    if (!report.Value.IsValid)
    {
      return Result.Failure<bool>(new DomainError("InvalidWorkflowScript",
          $"workflow #{run.WorkflowId} cannot run: " + string.Join("; ", report.Value.Lines)));
    }

    // THE FINGERPRINT IS WRITTEN AS THE RUN STARTS, not when it was created: the provider
    // creates a run before a script has been read, and a run that recorded no fingerprint could
    // not tell a resume whether the script still describes it.
    Result<WorkflowRun> started = await _store.UpdateRunAsync(
        run.Start(_clock()).WithScriptFingerprint(Fingerprint(script.Value)), ct)
        .ConfigureAwait(false);
    if (!started.IsSuccess)
    {
      return Result.Failure<bool>(started.Error);
    }

    Drive(started.Value, script.Value, definition.MaxConcurrency);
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
    if (Resumable(run) is { } refusal)
    {
      return Result.Failure<bool>(refusal);
    }

    Result<WorkflowDefinition> loadedDefinition = await _store.GetAsync(run.WorkflowId, ct)
        .ConfigureAwait(false);
    if (!loadedDefinition.IsSuccess)
    {
      return Result.Failure<bool>(loadedDefinition.Error);
    }

    WorkflowDefinition definition = loadedDefinition.Value;
    Result<string> script = ScriptOf(definition);
    if (!script.IsSuccess)
    {
      return Result.Failure<bool>(script.Error);
    }

    if (Changed(run, script.Value) is { } changed)
    {
      return Result.Failure<bool>(changed);
    }

    Result<WorkflowScriptReport> report = ScriptValidator.Validate(script.Value);
    if (!report.IsSuccess)
    {
      return Result.Failure<bool>(report.Error);
    }

    if (!report.Value.IsValid)
    {
      return Result.Failure<bool>(new DomainError("InvalidWorkflowScript",
          $"workflow #{run.WorkflowId} cannot resume: " + string.Join("; ", report.Value.Lines)));
    }

    Result<WorkflowRun> resumed = await _store.UpdateRunAsync(
        run.SetStatus(WorkflowRunStatus.Running, _clock()), ct).ConfigureAwait(false);
    if (!resumed.IsSuccess)
    {
      return Result.Failure<bool>(resumed.Error);
    }

    Drive(resumed.Value, script.Value, definition.MaxConcurrency);
    return Result.Success(true);
  }

  /// <summary>Why <paramref name="run"/> may not be resumed, or null when it may.
  ///     <para>A RUN RECORDED BEFORE SCRIPTS CARRIED A FINGERPRINT IS READABLE BUT NOT RESUMABLE.
  ///     Its journal describes a document that no longer exists, so replaying it would answer
  ///     calls from rows that were never written for this script.</para></summary>
  /// <param name="run">The run to check.</param>
  private DomainError? Resumable(WorkflowRun run) =>
      run.Status is not (WorkflowRunStatus.Paused or WorkflowRunStatus.Running)
          ? new DomainError("InvalidTransition",
              $"run #{run.Id} is {run.Status}; only a Paused or Running run can resume.")
          : NotResumable(run);

  /// <summary>Why a Paused or Running run still may not be resumed, or null when it may.
  ///     </summary>
  /// <param name="run">The run to check.</param>
  private DomainError? NotResumable(WorkflowRun run) =>
      run.IsLegacy
          ? new DomainError("LegacyRunNotResumable",
              $"run #{run.Id} was recorded before scripts carried a fingerprint, so its journal cannot" +
              " be replayed against the script as it now stands. Start a new run.")
          : Driving(run.Id);

  /// <summary>Why a run this process is already driving may not be driven again, or null when
  ///     nothing is driving it.</summary>
  /// <param name="runId">The run to check.</param>
  private DomainError? Driving(int runId) =>
      _driven.ContainsKey(runId) ? AlreadyDriving(runId) : null;

  /// <summary>The script a definition executes: the file it names, or its own stored text.
  ///     <para>A DEFINITION CREATED FROM A PATH IS A RECORD OF THAT FILE'S RUNS, so the file is
  ///     what runs. Reading it here rather than at create time is what makes an edit take effect
  ///     on the next start - and what makes a resume's fingerprint comparison a comparison
  ///     against the file as it now stands.</para>
  ///     <para>A FILE THAT CANNOT BE READ IS A NAMED REFUSAL. It is not a script that does not
  ///     compile, and reporting it as one would send its author looking for a syntax error.
  ///     </para></summary>
  /// <param name="definition">The definition to resolve.</param>
  private static Result<string> ScriptOf(WorkflowDefinition definition)
  {
    if (definition.ScriptPath is not { } path)
    {
      return Result.Success(definition.Script);
    }

    try
    {
      return Result.Success(File.ReadAllText(path));
    }
    catch (IOException ex)
    {
      return Result.Failure<string>(Unreadable(path, ex));
    }
    catch (UnauthorizedAccessException ex)
    {
      return Result.Failure<string>(Unreadable(path, ex));
    }
  }

  /// <summary>The refusal a script file that cannot be read earns.</summary>
  /// <param name="path">The file that could not be read.</param>
  /// <param name="ex">What went wrong.</param>
  private static DomainError Unreadable(string path, Exception ex) =>
      new("WorkflowScriptUnreadable",
          $"the workflow script '{path}' could not be read: {ex.Message}");

  /// <summary>Why the script no longer describes <paramref name="run"/>'s journal, or null when
  ///     it still does.</summary>
  /// <param name="run">The run being resumed.</param>
  /// <param name="script">The script as it now stands.</param>
  private static DomainError? Changed(WorkflowRun run, string script)
  {
    string fingerprint = Fingerprint(script);
    return string.Equals(fingerprint, run.ScriptFingerprint, StringComparison.Ordinal)
        ? null
        : new DomainError("ScriptChangedSinceRunStarted",
            $"run #{run.Id} started with script {run.ScriptFingerprint} and the script is now" +
            $" {fingerprint}, so its journal no longer describes the script that would replay it." +
            " Start a new run, or restore the script the run started with.");
  }

  /// <summary>Asks a Running run to stop at its next call boundary, leaving it resumable.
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

    if (_driven.TryGetValue(runId, out DrivenRun? driven))
    {
      driven.Scope.RequestPause();
      return Result.Success(true);
    }

    return await MoveAsync(runId, WorkflowRunStatus.Paused, ct).ConfigureAwait(false);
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

    if (_driven.TryGetValue(runId, out DrivenRun? driven))
    {
      driven.Scope.Cancel();
    }

    return await MoveAsync(runId, WorkflowRunStatus.Cancelled, ct).ConfigureAwait(false);
  }

  public async IAsyncEnumerable<WorkflowGraphEvent> EventsAsync(int runId,
      [EnumeratorCancellation] CancellationToken ct = default)
  {
    RunChannel channel = _channels.GetOrAdd(runId, _ => new RunChannel());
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
    foreach (RunChannel channel in _channels.Values)
    {
      channel.Dispose();
    }

    _channels.Clear();
  }

  /// <summary>The script validator this runner consults before a start or a resume.
  ///     <para>IT COMPILES AGAINST THE WORKFLOW'S GLOBALS, so a script calling <c>Workflow</c>
  ///     validates against the same surface its execution provides.</para></summary>
  private ScriptWorkflowValidator ScriptValidator =>
      new(_engine is CSharpScriptExecEngine concrete
          ? concrete.WithGlobals(static context => context.Default(), typeof(WorkflowScriptGlobals))
          : _engine);

  /// <summary>The refusal a second driver of one run earns.</summary>
  /// <param name="runId">The run being driven twice.</param>
  private static DomainError AlreadyDriving(int runId) =>
      new("InvalidTransition",
          $"run #{runId} is already advancing in this process; nothing was resumed. Two drivers" +
          " would execute the script twice and record every step twice.");

  /// <summary>The fingerprint of a script: a hash of its exact text, so an edit of any kind is a
  ///     different fingerprint.
  ///     <para>IT IS THE DOMAIN'S, NOT THIS RUNNER'S. Three separate readers compare it - this
  ///     runner records it, a resume refuses a mismatch, and the catalog reports a script as
  ///     changed - so the hash lives in one place rather than three.</para></summary>
  /// <param name="script">The script's text.</param>
  public static string Fingerprint(string script) => WorkflowScriptFingerprint.Of(script);

  /// <summary>Starts driving one run on a background task, so the command returns once the run
  ///     has been handed to the engine.</summary>
  /// <param name="run">The run as it now stands.</param>
  /// <param name="script">The script it executes.</param>
  /// <param name="maxConcurrency">How many of its sessions may be in flight at once.</param>
  private void Drive(WorkflowRun run, string script, int maxConcurrency)
  {
    RunChannel channel = _channels.GetOrAdd(run.Id, _ => new RunChannel());
    // Named decision (CA2000, CA2025): the driven run OUTLIVES this call - the background task
    // below owns it and disposes it in its own finally, which is the only place that knows when
    // the run's scope and slots stop being used.
#pragma warning disable CA2000, CA2025 // Dispose objects before losing scope
    DrivenRun driven = new(new WorkflowRunScope(),
        new WorkflowConcurrencyGate(maxConcurrency));
#pragma warning restore CA2000, CA2025 // Dispose objects before losing scope
    if (!_driven.TryAdd(run.Id, driven))
    {
      driven.Dispose();
      return;
    }

    // Named decision (CA2025): the task is deliberately not awaited - a start returns once the run
    // has been handed to the engine - and it owns the driven run for its whole life.
#pragma warning disable CA2025 // Ensure tasks using IDisposable instances complete before disposal
    _ = Task.Run(() => DriveAsync(run, script, driven, channel), CancellationToken.None);
#pragma warning restore CA2025 // Ensure tasks using IDisposable instances complete before disposal
  }

  /// <summary>Builds the replay engine one execution reads and writes the journal through.
  ///     <para>THE JOURNAL IS READ ONCE, BEFORE THE SCRIPT RUNS. A resume replays against what
  ///     the previous execution recorded; a fresh run reads an empty journal, which is the same
  ///     code path.</para></summary>
  /// <param name="runId">The run being driven.</param>
  /// <param name="driven">The run's scope and session slots.</param>
  /// <param name="channel">The run's published facts.</param>
  private async Task<WorkflowReplayEngine> ReplayAsync(int runId, DrivenRun driven, RunChannel channel)
  {
    Result<WorkflowJournal> journal = await _store.ReadJournalAsync(runId, CancellationToken.None)
        .ConfigureAwait(false);
    return new WorkflowReplayEngine(runId,
        journal.IsSuccess ? journal.Value : WorkflowJournal.Empty, _store, _sessions,
        channel.Publish, _clock)
    {
      Scope = driven.Scope,
      Slots = driven.Slots,
    };
  }

  /// <summary>Drives one run to its end, publishing every fact its script produces.
  ///     <para>THE OUTCOME IS CLASSIFIED FROM WHAT THREW, NOT FROM THE RECORD. A pause unwinds
  ///     the script through <see cref="WorkflowPausedException"/>; a cancel through the run's
  ///     own token; anything else is a step's failure or the script's own fault, and the run is
  ///     Failed carrying the message.</para></summary>
  /// <param name="run">The run being driven.</param>
  /// <param name="script">The script it executes.</param>
  /// <param name="driven">The run's scope and session slots.</param>
  /// <param name="channel">The run's published facts.</param>
  private async Task DriveAsync(WorkflowRun run, string script, DrivenRun driven,
      RunChannel channel)
  {
    int runId = run.Id;
    try
    {
      await AnnounceAsync(runId, WorkflowGraphEventKind.RunStarted, null, channel)
          .ConfigureAwait(false);
      WorkflowReplayEngine replay = await ReplayAsync(runId, driven, channel).ConfigureAwait(false);
      ExecRunResult result = await ExecuteAsync(script, replay, driven.Scope)
          .ConfigureAwait(false);
      if (result.ErrorLines.Count > 0)
      {
        // A PAUSE UNWINDS THE SCRIPT, AND THE ENGINE REPORTS A SCRIPT FAULT AS A RESULT rather
        // than as a thrown exception - so the run's own pause flag is what distinguishes a pause
        // from a failure here. Without this a paused run would be recorded Failed, and its journal
        // would still describe exactly where it stopped.
        if (driven.Scope.IsPauseRequested)
        {
          await SettleAsync(runId, WorkflowRunStatus.Paused, null,
              WorkflowGraphEventKind.RunPaused, channel).ConfigureAwait(false);
          return;
        }

        await SettleAsync(runId, WorkflowRunStatus.Failed, string.Join("\n", result.ErrorLines),
            WorkflowGraphEventKind.RunFailed, channel).ConfigureAwait(false);
        return;
      }

      // THE EXIT VALUE IS THE SCRIPT'S OUTPUT AS THE ENGINE REPORTS IT: every line it printed
      // plus the value it returned. Splitting the two would be a guess about a boundary the
      // engine does not mark.
      await RecordExitAsync(runId, result.Output).ConfigureAwait(false);
      await SettleAsync(runId, WorkflowRunStatus.Completed, null,
          WorkflowGraphEventKind.RunCompleted, channel).ConfigureAwait(false);
    }
    catch (WorkflowPausedException)
    {
      await SettleAsync(runId, WorkflowRunStatus.Paused, null,
          WorkflowGraphEventKind.RunPaused, channel).ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
      await SettleAsync(runId, WorkflowRunStatus.Cancelled, null,
          WorkflowGraphEventKind.RunCancelled, channel).ConfigureAwait(false);
    }
    // Named decision (CA1031): a script's fault fails the run carrying its message - that is the
    // contract, and the message is what a reader repairs from.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
    {
      await SettleAsync(runId, WorkflowRunStatus.Failed, ex.Message,
          WorkflowGraphEventKind.RunFailed, channel).ConfigureAwait(false);
    }
#pragma warning restore CA1031 // Do not catch general exception types
    finally
    {
      _ = _driven.TryRemove(runId, out DrivenRun? _);
      driven.Dispose();
      channel.Complete();
    }
  }

  /// <summary>Compiles and runs one script against its replay engine, with the run's globals.
  ///     <para>THE ENGINE IS COPIED, NOT REBUILT. Its registry, workspace, verification sink and
  ///     snapshot seam are the host's; only the globals factory differs, and it is the one thing
  ///     that carries the run's replay engine.</para></summary>
  /// <param name="script">The script's text.</param>
  /// <param name="replay">The run's replay engine.</param>
  /// <param name="scope">The run's pause and cancellation state.</param>
  private async Task<ExecRunResult> ExecuteAsync(string script, IWorkflowCallContext replay,
      WorkflowRunScope scope)
  {
    IExecEngine widened = _engine is CSharpScriptExecEngine concrete
        ? concrete.WithGlobals(context => new WorkflowScriptGlobals(context.Registry,
            context.Workspace, context.Temp, replay, captureStdout: true,
            verificationSink: context.VerificationSink, execBudget: context.ExecBudget,
            ceilings: context.Ceilings, progress: context.Progress,
            handoffTurn: context.HandoffTurn, shellToken: scope.Token),
            typeof(WorkflowScriptGlobals))
        : _engine;
    return await widened.ExecuteAsync(new ExecProgram(script), scope.Token).ConfigureAwait(false);
  }

  /// <summary>Writes the script's output onto the run's record.
  ///     <para>A WRITE THAT FAILS DOES NOT FAIL THE RUN. The script already ran; losing the
  ///     exit value costs a reader a detail, not the work.</para></summary>
  /// <param name="runId">The run to record.</param>
  /// <param name="exitValue">What the script produced.</param>
  private async Task RecordExitAsync(int runId, string exitValue)
  {
    Result<WorkflowRun> loaded = await _store.GetRunAsync(runId, CancellationToken.None)
        .ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return;
    }

    _ = await _store.UpdateRunAsync(loaded.Value.WithExitValue(exitValue), CancellationToken.None)
        .ConfigureAwait(false);
  }

  /// <summary>Moves a run to <paramref name="status"/> and publishes the fact that says so.
  ///     <para>A TERMINAL RUN IS FROZEN, so a second settle - the cancel command and the script
  ///     unwinding, say - must not throw over a status that is already correct.</para></summary>
  /// <param name="runId">The run to settle.</param>
  /// <param name="status">The status to move to.</param>
  /// <param name="detail">What happened, or null when the status says it.</param>
  /// <param name="kind">The fact to publish.</param>
  /// <param name="channel">The run's channel.</param>
  private async Task SettleAsync(int runId, WorkflowRunStatus status, string? detail,
      WorkflowGraphEventKind kind, RunChannel channel)
  {
    _ = await MoveAsync(runId, status, CancellationToken.None).ConfigureAwait(false);
    await AnnounceAsync(runId, kind, detail, channel).ConfigureAwait(false);
  }

  /// <summary>Records a run-level line in the run's own log, then publishes the fact.
  ///     <para>THE LOG LINE IS THE DURABLE HALF. A fact reaches whoever is subscribed at that
  ///     moment; a run whose subscriber was absent, late or faulted would leave no record of
  ///     why it stopped, and a failure nobody can read is a failure nobody can repair.</para>
  ///     <para>A WRITE THAT FAILS DOES NOT FAIL THE SETTLE. The status is already recorded and
  ///     the run is already over; losing the line costs a reader a detail, not the work.</para>
  ///     </summary>
  /// <param name="runId">The run the line belongs to.</param>
  /// <param name="kind">The fact being recorded.</param>
  /// <param name="detail">What happened, or null when the kind says it.</param>
  /// <param name="channel">The run's channel.</param>
  private async Task AnnounceAsync(int runId, WorkflowGraphEventKind kind, string? detail,
      RunChannel channel)
  {
    await LogAsync(runId, kind, detail).ConfigureAwait(false);
    channel.Publish(WorkflowGraphEvent.Run(runId, kind, detail, _clock()));
  }

  /// <summary>Writes one run-level line into the run's log, or nothing when the fact is not
  ///     a run-level line.</summary>
  /// <param name="runId">The run the line belongs to.</param>
  /// <param name="kind">The fact being recorded.</param>
  /// <param name="detail">What happened, or null when the kind says it.</param>
  private async Task LogAsync(int runId, WorkflowGraphEventKind kind, string? detail)
  {
    if (!RunLogKinds.TryGetValue(kind, out WorkflowRunLogKind logKind))
    {
      return;
    }

    string text = string.IsNullOrWhiteSpace(detail) ? Said(logKind) : detail;
    try
    {
      _ = await _store.AppendRunLogAsync(runId,
          WorkflowRunLogEntry.Checked(_clock(), logKind, text, null), CancellationToken.None)
          .ConfigureAwait(false);
    }
    // Named decision (CA1031): the run is already settled, and a log fault must not throw
    // out of the settle path.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception)
    {
      // Swallowed deliberately: see the named decision above.
    }
#pragma warning restore CA1031
  }

  /// <summary>What a run-level line says when the fact carried no detail of its own.
  ///     </summary>
  /// <param name="kind">The line's kind.</param>
  private static string Said(WorkflowRunLogKind kind) =>
      RunSaid.TryGetValue(kind, out string? said) ? said : "a run fact was recorded.";

  /// <summary>What each run-level line says when the fact carried no detail of its own.
  ///     </summary>
  private static readonly Dictionary<WorkflowRunLogKind, string> RunSaid =
      new()
      {
        [WorkflowRunLogKind.RunStarted] = "run started.",
        [WorkflowRunLogKind.RunCompleted] = "run completed.",
        [WorkflowRunLogKind.RunFailed] = "run failed.",
        [WorkflowRunLogKind.RunPaused] = "run paused.",
        [WorkflowRunLogKind.RunCancelled] = "run cancelled.",
      };

  /// <summary>The log kind each run-level fact becomes. A node fact and a message are the
  ///     publisher's to record; these are the run's own, and the runner writes them because it
  ///     is the only party that always exists when a run stops.</summary>
  private static readonly Dictionary<WorkflowGraphEventKind, WorkflowRunLogKind> RunLogKinds =
      new()
      {
        [WorkflowGraphEventKind.RunStarted] = WorkflowRunLogKind.RunStarted,
        [WorkflowGraphEventKind.RunCompleted] = WorkflowRunLogKind.RunCompleted,
        [WorkflowGraphEventKind.RunFailed] = WorkflowRunLogKind.RunFailed,
        [WorkflowGraphEventKind.RunPaused] = WorkflowRunLogKind.RunPaused,
        [WorkflowGraphEventKind.RunCancelled] = WorkflowRunLogKind.RunCancelled,
      };

  /// <summary>Settles every run of <paramref name="load"/>'s definition that is still Running
  ///     and that nothing in this process is driving, answering the refusal when one IS being
  ///     driven.
  ///     <para>TWO RUNS OF ONE SCRIPT IS THE DUPLICATION THIS REFUSES, and only a live driver
  ///     can cause it. A row left Running by a process that died is not a driver, so it is
  ///     settled rather than obeyed.</para></summary>
  /// <param name="load">The run being started.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<DomainError?> SettleAbandonedAsync(WorkflowRun load, CancellationToken ct)
  {
    Result<IReadOnlyList<WorkflowRun>> siblings = await _store.ListRunsAsync(load.WorkflowId, ct)
        .ConfigureAwait(false);
    if (!siblings.IsSuccess)
    {
      return null;
    }

    foreach (WorkflowRun other in siblings.Value)
    {
      if (other.Id == load.Id || other.Status != WorkflowRunStatus.Running)
      {
        continue;
      }

      if (_driven.ContainsKey(other.Id))
      {
        return new DomainError("InvalidTransition",
            $"workflow #{load.WorkflowId} is already running as run #{other.Id}; pause or cancel"
            + " it before starting another. Running it twice would execute one script as two runs.");
      }

      await SettleAsync(other.Id, WorkflowRunStatus.Failed, Abandoned(other.Id),
          WorkflowGraphEventKind.RunFailed,
          _channels.GetOrAdd(other.Id, _ => new RunChannel())).ConfigureAwait(false);
    }

    return null;
  }

  /// <summary>Why a run was settled instead of resumed: nothing in this process was driving
  ///     it, so its row was the only thing still claiming it was advancing.</summary>
  /// <param name="runId">The abandoned run.</param>
  private static string Abandoned(int runId) =>
      $"run #{runId} was left Running and no process is driving it, so it was settled Failed"
      + " rather than left as a blocker. Start it again to run it.";

  /// <summary>Moves a run to <paramref name="status"/>, leaving a run that already reached a
  ///     terminal status where it is.</summary>
  /// <param name="runId">The run to settle.</param>
  /// <param name="status">The status to move to.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<bool>> MoveAsync(int runId, WorkflowRunStatus status, CancellationToken ct)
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
        loaded.Value.SetStatus(status, _clock()), ct).ConfigureAwait(false);
    return saved.IsSuccess ? Result.Success(true) : Result.Failure<bool>(saved.Error);
  }

  /// <summary>One run's scope and its session slots, held together because they are the run's own
  ///     state and are released together.</summary>
  private sealed class DrivenRun(WorkflowRunScope scope, WorkflowConcurrencyGate slots) : IDisposable
  {
    public WorkflowRunScope Scope { get; } = scope;

    public WorkflowConcurrencyGate Slots { get; } = slots;

    public void Dispose()
    {
      Scope.Dispose();
      Slots.Dispose();
    }
  }

  /// <summary>Holds one run's published facts, so a subscriber reads a stream rather than polling
  ///     a status.
  ///     <para>EVERY SUBSCRIBER SEES EVERY FACT. A run has several readers at once - the change
  ///     publisher records what happened, a graph view renders it, a test asserts it - and a
  ///     channel that handed each fact to whichever reader asked first would leave the others
  ///     waiting for a fact that had already been consumed. Each subscriber therefore holds its
  ///     own cursor into one append-only log.</para>
  ///     <para>A SUBSCRIBER THAT ARRIVES LATE STILL SEES THE WHOLE RUN, because the log is not
  ///     drained by reading it.</para></summary>
  private sealed class RunChannel : IDisposable
  {
    private readonly Lock _gate = new();
    private readonly List<WorkflowGraphEvent> _log = [];
    private readonly List<TaskCompletionSource> _waiters = [];
    private bool _completed;

    public void Publish(WorkflowGraphEvent fact)
    {
      lock (_gate)
      {
        _log.Add(fact);
        Wake();
      }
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
        TaskCompletionSource? more = null;
        lock (_gate)
        {
          if (cursor < _log.Count)
          {
            next = _log[cursor++];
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
          await more!.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
          lock (_gate)
          {
            _ = _waiters.Remove(more!);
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

    public void Dispose() => Complete();
  }
}
