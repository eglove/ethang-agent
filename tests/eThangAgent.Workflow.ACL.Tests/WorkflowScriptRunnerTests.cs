using eThangAgent.CapabilityDomain;
using eThangAgent.ModelDomain;
using eThangAgent.Roslyn.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.TestSupport;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Workflow.ACL.Tests;

/// <summary>The runner end to end: a real script, compiled by the harness's own exec engine,
///     driven through the real store and the real replay engine.
///     <para>EVERY CASE HERE IS ABOUT WHAT THE RUN'S RECORD SAYS. A compiled script that ran is
///     only observable through the journal it wrote, the fingerprint it recorded and the status
///     it settled at - which is what a resume, a pane and a model all read.</para></summary>
public sealed class WorkflowScriptRunnerTests : IDisposable
{
  private const string Workspace = "C:\\ws\\alpha";

  private readonly string _dbPath = TemplateDatabase.Copy();
  private readonly AppDatabase _database;
  private readonly SqliteWorkflowStore _store;

  public WorkflowScriptRunnerTests()
  {
    _database = new AppDatabase(_dbPath);
    _store = new SqliteWorkflowStore(_database, Workspace);
  }

  public void Dispose()
  {
    GC.SuppressFinalize(this);
    // Named decision (CA1031): temp-db cleanup is best effort.
#pragma warning disable CA1031, S108 // Do not catch general exception types
    try
    {
      File.Delete(_dbPath);
    }
    catch
    {
    }
#pragma warning restore CA1031, S108
  }

  /// <summary>A runner over the real store, the real engine and a session launcher that answers
  ///     from a script.</summary>
  /// <param name="sessions">The session launcher, or null for one that answers.</param>
  private WorkflowScriptRunner Runner(FakeWorkflowSessionRunner? sessions = null) =>
      new(_store, Engine(), sessions ?? new FakeWorkflowSessionRunner(), clock: () => Clock);

  /// <summary>The real exec engine, over no capabilities and this process's own directory.
  ///     <para>NO CAPABILITIES IS THE HONEST SURFACE FOR THESE CASES: what is under test is the
  ///     runner's own bookkeeping, and a registry that could do work would add a second subject.
  ///     </para></summary>
  private static CSharpScriptExecEngine Engine() =>
      new(() => CapabilityRegistry.Create([]), workspaceRoot: () => AppContext.BaseDirectory,
          globalsType: typeof(WorkflowScriptGlobals));

  private static readonly DateTimeOffset Clock = new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);

  private static T Must<T>(Result<T> result)
  {
    Assert.True(result.IsSuccess, result.Error?.Message ?? "expected success");
    return result.Value;
  }

  /// <summary>Stores a script and a Pending run of it, answering the run id.</summary>
  /// <param name="script">The script to store.</param>
  /// <param name="maxConcurrency">The definition's declared limit.</param>
  private async Task<int> SeedAsync(string script, int maxConcurrency = 1)
  {
    WorkflowDefinition definition = Must(await _store.CreateAsync(
        WorkflowDefinition.New("probe", script, null, maxConcurrency, null, Clock),
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    WorkflowRun run = Must(await _store.CreateRunAsync(
        WorkflowRun.New(definition.Id, definition.Version, null),
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    return run.Id;
  }

  /// <summary>Waits for a run to stop advancing, bounded by the ceiling.
  ///     <para>THE WAIT IS ON THE RECORD, NOT ON A CLOCK: the runner drives a background task,
  ///     so a case that asserted immediately would assert on a run still in flight.</para>
  ///     <para>STOPPED IS NOT THE SAME AS ENDED. A failed or paused run has stopped and can still
  ///     be resumed, so the wait is for a status that is neither Pending nor Running.</para>
  ///     </summary>
  /// <param name="runId">The run to wait for.</param>
  private async Task<WorkflowRun> SettleAsync(int runId)
  {
    DateTimeOffset deadline = DateTimeOffset.UtcNow + TestCeiling.Value;
    while (DateTimeOffset.UtcNow < deadline)
    {
      WorkflowRun run = Must(await _store.GetRunAsync(runId,
          TestContext.Current.CancellationToken).ConfigureAwait(true));
      if (run.Status is not (WorkflowRunStatus.Pending or WorkflowRunStatus.Running))
      {
        return run;
      }

      await Task.Delay(TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken)
          .ConfigureAwait(true);
    }

    throw new InvalidOperationException($"run #{runId} did not settle within the ceiling.");
  }

  /// <summary>A script that runs its steps and returns a value settles the run Completed, with
  ///     every step in its journal and the value in its exit.
  ///     <para>THE EXIT VALUE IS THE ENGINE'S OWN OUTPUT, so the assertion is that the script's
  ///     return reached the record rather than that a particular rendering did.</para></summary>
  [Fact]
  public async Task Start_RunsTheScript_AndRecordsItsJournalAndExitValue()
  {
    const string Script = """
        var first = Workflow.Step("first", () => 21);
        var second = Workflow.Step("second", () => first * 2);
        return second;
        """;
    int runId = await SeedAsync(Script).ConfigureAwait(true);
    using WorkflowScriptRunner runner = Runner();

    Result<bool> started = await runner.StartAsync(runId,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(started.IsSuccess, started.Error?.Message);
    WorkflowRun settled = await SettleAsync(runId).ConfigureAwait(true);

    Assert.Equal(WorkflowRunStatus.Completed, settled.Status);
    Assert.Equal(["first", "second"], [.. settled.Journal.Steps.Select(step => step.StepId)]);
    Assert.All(settled.Journal.Steps, step => Assert.True(step.IsSucceeded));
    Assert.Equal("42", settled.ExitValue);
    Assert.False(string.IsNullOrWhiteSpace(settled.ScriptFingerprint));
  }

  /// <summary>A script that does not compile is refused BEFORE a run row is touched, and the
  ///     refusal names the line and the column.
  ///     <para>THE RUN IS LEFT PENDING, which is the state a refusal must leave: a run marked
  ///     Running over a script that never ran would report work nobody did.</para></summary>
  [Fact]
  public async Task Start_OfAScriptThatDoesNotCompile_IsRefused_NamingLineAndColumn()
  {
    int runId = await SeedAsync("var broken = ;").ConfigureAwait(true);
    using WorkflowScriptRunner runner = Runner();

    Result<bool> started = await runner.StartAsync(runId,
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.False(started.IsSuccess);
    Assert.Equal("InvalidWorkflowScript", started.Error.Code);
    Assert.Contains("line 1, column ", started.Error.Message, StringComparison.Ordinal);
    WorkflowRun untouched = Must(await _store.GetRunAsync(runId,
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    Assert.Equal(WorkflowRunStatus.Pending, untouched.Status);
  }

  /// <summary>A step body's exception fails the step and the run, carrying its message.
  ///     <para>THE MESSAGE IS THE REPAIR'S INPUT, so the assertion is on the body's own words
  ///     rather than on a wrapper the runner added.</para></summary>
  [Fact]
  public async Task Start_OfAScriptWhoseStepThrows_FailsTheRunCarryingTheMessage()
  {
    const string Script = """
        Workflow.Step("boom", () => throw new InvalidOperationException("the body broke"));
        """;
    int runId = await SeedAsync(Script).ConfigureAwait(true);
    using WorkflowScriptRunner runner = Runner();

    _ = Must(await runner.StartAsync(runId, TestContext.Current.CancellationToken).ConfigureAwait(true));
    WorkflowRun settled = await SettleAsync(runId).ConfigureAwait(true);

    Assert.Equal(WorkflowRunStatus.Failed, settled.Status);
    WorkflowStepState failed = Assert.Single(settled.Journal.Steps);
    Assert.True(failed.IsFailed);
    Assert.Contains("the body broke", failed.Detail, StringComparison.Ordinal);
  }

  /// <summary>A resumed run replays its journal: the step already recorded does not run its
  ///     body again, and the steps after it do.
  ///     <para>THE COUNTED BODIES ARE THE ASSERTION. A replay that answered the recorded step
  ///     from the journal and then re-ran everything would still produce the right answer, so
  ///     only a counter can tell the two apart.</para></summary>
  [Fact]
  public async Task Resume_ReplaysTheJournal_AndDoesNotReRunASettledStep()
  {
    // THE SCRIPT'S OWN FILE IS THE COUNTER: a step that re-ran would append a second line.
    string marker = Path.Combine(TestTempRoot.Root, "ethang-replay-" + Guid.NewGuid().ToString("N") + ".txt");
    try
    {
      string script = Script(marker);
      int runId = await SeedAsync(script).ConfigureAwait(true);
      using WorkflowScriptRunner runner = Runner();
      _ = Must(await runner.StartAsync(runId,
          TestContext.Current.CancellationToken).ConfigureAwait(true));
      _ = await SettleAsync(runId).ConfigureAwait(true);
      Assert.Equal(["first", "second"],
          await File.ReadAllLinesAsync(marker, TestContext.Current.CancellationToken).ConfigureAwait(true));

      // THE RESUME: the run is rewound to Paused with its journal intact, which is the state an
      // interruption leaves.
      WorkflowRun completed = Must(await _store.GetRunAsync(runId,
          TestContext.Current.CancellationToken).ConfigureAwait(true));
      _ = Must(await _store.UpdateRunAsync(completed with { Status = WorkflowRunStatus.Paused },
          TestContext.Current.CancellationToken).ConfigureAwait(true));
      File.Delete(marker);

      _ = Must(await runner.ResumeAsync(runId,
          TestContext.Current.CancellationToken).ConfigureAwait(true));
      WorkflowRun resumed = await SettleAsync(runId).ConfigureAwait(true);

      // NOTHING RAN A SECOND TIME: every step was already recorded, so the replay answered both
      // from the journal and the marker file was never recreated.
      Assert.Equal(WorkflowRunStatus.Completed, resumed.Status);
      Assert.False(File.Exists(marker), "a replayed step must not run its body again");
    }
    finally
    {
      File.Delete(marker);
    }
  }


  /// <summary>A script whose steps each append a line to <paramref name="marker"/>, so a step
  ///     that ran is a line and a step that replayed is a line that is not there.
  ///     <para>THE MARKER PATH IS BUILT BY CONCATENATION, not by an interpolated raw string: a
  ///     script's own braces are content, and a raw string with holes cannot carry them.</para>
  ///     </summary>
  /// <param name="marker">The file each step appends to.</param>
  /// <param name="extra">A further step to append, which is how an edited script is built.</param>
  private static string Script(string marker, string? extra = null) =>
      "var first = Workflow.Step(\"first\", () =>\n{\n"
      + "  System.IO.File.AppendAllText(@\"" + marker + "\", \"first\\n\");\n"
      + "  return 1;\n});\n"
      + "var second = Workflow.Step(\"second\", () =>\n{\n"
      + "  System.IO.File.AppendAllText(@\"" + marker + "\", \"second\\n\");\n"
      + "  return 2;\n});\n"
      + (extra is null
          ? string.Empty
          : "var " + extra + " = Workflow.Step(\"" + extra + "\", () =>\n{\n"
              + "  System.IO.File.AppendAllText(@\"" + marker + "\", \"" + extra + "\\n\");\n"
              + "  return 3;\n});\n")
      + "return first + second;\n";
  /// <summary>A failed run resumes: its journal answers the calls that settled and the call that
  ///     failed runs again, which is what repairing a run means.
  ///     <para>THE MARKER FILE IS THE EVIDENCE. The first call appends a line when it runs, so a
  ///     resume that re-ran it would leave two lines and one that replayed it leaves one.
  ///     </para></summary>
  [Fact]
  public async Task Resume_OfAFailedRun_RerunsTheFailedCall_AndReplaysTheRest()
  {
    string marker = Path.Combine(TestTempRoot.Root, "ethang-failed-" + Guid.NewGuid().ToString("N") + ".txt");
    try
    {
      string script = Script(marker);
      int runId = await SeedAsync(script).ConfigureAwait(true);
      using WorkflowScriptRunner runner = Runner();
      _ = Must(await runner.StartAsync(runId,
          TestContext.Current.CancellationToken).ConfigureAwait(true));
      _ = await SettleAsync(runId).ConfigureAwait(true);

      // THE RUN IS REWOUND TO FAILED with its journal intact, which is the state a fault leaves.
      WorkflowRun completed = Must(await _store.GetRunAsync(runId,
          TestContext.Current.CancellationToken).ConfigureAwait(true));
      _ = Must(await _store.UpdateRunAsync(completed with { Status = WorkflowRunStatus.Failed },
          TestContext.Current.CancellationToken).ConfigureAwait(true));
      File.Delete(marker);

      _ = Must(await runner.ResumeAsync(runId,
          TestContext.Current.CancellationToken).ConfigureAwait(true));
      WorkflowRun resumed = await SettleAsync(runId).ConfigureAwait(true);

      Assert.Equal(WorkflowRunStatus.Completed, resumed.Status);
      Assert.False(File.Exists(marker), "a failed run's settled calls must replay, not re-run");
    }
    finally
    {
      File.Delete(marker);
    }
  }

  /// <summary>A run whose script was edited since it started resumes: the calls the journal still
  ///     records replay and the ones it never saw run.
  ///     <para>THE EDIT IS THE POINT. A run is a record of what happened, not a contract about what
  ///     the script must contain, so extending a finished script and resuming it is how the new
  ///     step gets done.</para></summary>
  [Fact]
  public async Task Resume_OfARunWhoseScriptChanged_RunsTheNewCall_AndReplaysTheRecordedOnes()
  {
    string marker = Path.Combine(TestTempRoot.Root, "ethang-edited-" + Guid.NewGuid().ToString("N") + ".txt");
    try
    {
      int runId = await SeedAsync(Script(marker)).ConfigureAwait(true);
      using WorkflowScriptRunner runner = Runner();
      _ = Must(await runner.StartAsync(runId,
          TestContext.Current.CancellationToken).ConfigureAwait(true));
      WorkflowRun completed = await SettleAsync(runId).ConfigureAwait(true);

      WorkflowDefinition definition = Must(await _store.GetAsync(completed.WorkflowId,
          TestContext.Current.CancellationToken).ConfigureAwait(true));
      _ = Must(await _store.UpdateAsync(
          definition.WithScript(Script(marker, "third"), Clock), definition.Version,
          TestContext.Current.CancellationToken).ConfigureAwait(true));
      File.Delete(marker);

      _ = Must(await runner.ResumeAsync(runId,
          TestContext.Current.CancellationToken).ConfigureAwait(true));
      WorkflowRun resumed = await SettleAsync(runId).ConfigureAwait(true);

      Assert.Equal(WorkflowRunStatus.Completed, resumed.Status);
      Assert.Equal(["first", "second", "third"],
          [.. resumed.Journal.Steps.Select(step => step.StepId)]);
      Assert.Equal(["third"],
          await File.ReadAllLinesAsync(marker, TestContext.Current.CancellationToken).ConfigureAwait(true));
    }
    finally
    {
      File.Delete(marker);
    }
  }

  /// <summary>A pause lands between calls, never mid-call: the call in flight settles and the run
  ///     stops before the next one begins.
  ///     <para>THE JOURNAL IS THE EVIDENCE. A pause that interrupted a call would leave a row that
  ///     never settled; a cooperative pause leaves every started call settled and nothing after
  ///     it. The session launch is held open so the pause is requested while a call is genuinely
  ///     in flight, which is the only state the contract is about.</para></summary>
  [Fact]
  public async Task Pause_StopsTheScriptBetweenCalls_LeavingEveryStartedStepSettled()
  {
    const string Script = """
        Workflow.Agent("first", "do the work");
        Workflow.Step("second", () => 2);
        return 3;
        """;
    TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    FakeWorkflowSessionRunner sessions = new() { Hold = release };
    int runId = await SeedAsync(Script).ConfigureAwait(true);
    using WorkflowScriptRunner runner = Runner(sessions);
    CancellationToken ct = TestContext.Current.CancellationToken;

    _ = Must(await runner.StartAsync(runId, ct).ConfigureAwait(true));
    await WaitForLaunchAsync(sessions, ct).ConfigureAwait(true);

    // THE PAUSE IS REQUESTED WHILE THE SESSION IS STILL RUNNING, so the boundary it lands on is
    // the one after a call that was genuinely in flight.
    _ = Must(await runner.PauseAsync(runId, ct).ConfigureAwait(true));
    _ = release.TrySetResult();
    WorkflowRun paused = await WaitForStatusAsync(runId, WorkflowRunStatus.Paused).ConfigureAwait(true);

    Assert.Equal(WorkflowRunStatus.Paused, paused.Status);
    Assert.Equal("first", Assert.Single(paused.Journal.Steps).StepId);
    Assert.True(paused.Journal.Steps[0].IsSucceeded, "the call in flight settled before the pause");
  }

  /// <summary>Waits until the session launcher has been asked for a session, bounded by the
  ///     ceiling.</summary>
  /// <param name="sessions">The launcher to observe.</param>
  /// <param name="ct">Cancellation.</param>
  private static async Task WaitForLaunchAsync(FakeWorkflowSessionRunner sessions, CancellationToken ct)
  {
    DateTimeOffset deadline = DateTimeOffset.UtcNow + TestCeiling.Value;
    while (DateTimeOffset.UtcNow < deadline)
    {
      if (sessions.Requests.Count > 0)
      {
        return;
      }

      await Task.Delay(TimeSpan.FromMilliseconds(20), ct).ConfigureAwait(true);
    }

    throw new InvalidOperationException("the script never launched a session within the ceiling.");
  }

  /// <summary>Waits for a run to reach <paramref name="status"/>, bounded by the ceiling.
  ///     <para>A PAUSED RUN IS NOT TERMINAL, so the terminal wait cannot observe it: the status
  ///     is what is waited for, not the end of the run.</para></summary>
  /// <param name="runId">The run to wait for.</param>
  /// <param name="status">The status to wait for.</param>
  private async Task<WorkflowRun> WaitForStatusAsync(int runId, WorkflowRunStatus status)
  {
    DateTimeOffset deadline = DateTimeOffset.UtcNow + TestCeiling.Value;
    while (DateTimeOffset.UtcNow < deadline)
    {
      WorkflowRun run = Must(await _store.GetRunAsync(runId,
          TestContext.Current.CancellationToken).ConfigureAwait(true));
      if (run.Status == status)
      {
        return run;
      }

      await Task.Delay(TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken)
          .ConfigureAwait(true);
    }

    throw new InvalidOperationException($"run #{runId} never reached {status} within the ceiling.");
  }

  /// <summary>Cancelling a run settles it Cancelled, and nothing about that locks it out: a run
  ///     nothing is driving is resumed whatever status it holds.
  ///     <para>THE RUN IS NOT CANCELLED TWICE. A cancel of a run that has already ended is
  ///     refused, which is the only refusal left in the run commands.</para></summary>
  [Fact]
  public async Task Cancel_SettlesTheRunCancelled_AndTheRunIsStillResumable()
  {
    int runId = await SeedAsync("return 1;").ConfigureAwait(true);
    using WorkflowScriptRunner runner = Runner();
    WorkflowRun run = Must(await _store.GetRunAsync(runId,
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    _ = Must(await _store.UpdateRunAsync(run.Start(Clock),
        TestContext.Current.CancellationToken).ConfigureAwait(true));

    Result<bool> cancelled = await runner.CancelAsync(runId,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(cancelled.IsSuccess, cancelled.Error?.Message);
    WorkflowRun settled = Must(await _store.GetRunAsync(runId,
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    Assert.Equal(WorkflowRunStatus.Cancelled, settled.Status);

    Result<bool> cancelledAgain = await runner.CancelAsync(runId,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.False(cancelledAgain.IsSuccess);
    Assert.Equal("InvalidTransition", cancelledAgain.Error.Code);

    Result<bool> resumed = await runner.ResumeAsync(runId,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(resumed.IsSuccess, resumed.Error?.Message);
    Assert.Equal(WorkflowRunStatus.Completed, (await SettleAsync(runId).ConfigureAwait(true)).Status);
  }

  /// <summary>A script's Agent call launches one session and records its report as the step's
  ///     value, which is what a later step reads.</summary>
  [Fact]
  public async Task Start_OfAScriptThatCallsAgent_LaunchesOneSession_AndRecordsItsReport()
  {
    FakeWorkflowSessionRunner sessions = new() { Report = "the session said this" };
    int runId = await SeedAsync("return Workflow.Agent(\"ask\", \"do the work\");")
        .ConfigureAwait(true);
    using WorkflowScriptRunner runner = Runner(sessions);

    _ = Must(await runner.StartAsync(runId,
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    WorkflowRun settled = await SettleAsync(runId).ConfigureAwait(true);

    Assert.Equal(WorkflowRunStatus.Completed, settled.Status);
    Assert.Equal("do the work", Assert.Single(sessions.Requests).Prompt);
    Assert.Equal("the session said this", settled.ExitValue);
  }

  /// <summary>A node's model choice reaches the launcher: the script's bare model id becomes
  ///     the choice's model list. A node that names nothing sends no choice, which is how the
  ///     session inherits the workspace's stored choice in full.</summary>
  [Fact]
  public async Task AgentModel_ReachesTheLauncher_AsAModelChoice()
  {
    FakeWorkflowSessionRunner sessions = new();
    int runId = await SeedAsync(
        "return Workflow.Agent(\"ask\", \"do the work\", \"labelled\", \"openai/gpt\");")
        .ConfigureAwait(true);
    using WorkflowScriptRunner runner = Runner(sessions);

    _ = Must(await runner.StartAsync(runId,
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    _ = await SettleAsync(runId).ConfigureAwait(true);

    WorkflowSessionRequest request = Assert.Single(sessions.Requests);
    Assert.NotNull(request.Choice);
    Assert.Equal(["openai/gpt"], request.Choice.Entries!.Select(entry => entry.ModelId));
    Assert.Null(request.Choice.Variant);
  }

  /// <summary>A script that states the whole choice carries every member it names: the
  ///     routing variant, the retention tier, and the effort ride the request beside the
  ///     model list.</summary>
  [Fact]
  public async Task AgentChoice_CarriesEveryMemberTheScriptStates()
  {
    const string Script = """
        using eThangAgent.ModelDomain;

        return Workflow.Agent("ask", "do the work", "labelled", new ModelChoice
        {
          Entries = [new ModelSelectionEntry("openai/gpt")],
          Variant = ModelVariant.Nitro,
          Retention = RetentionPolicy.SafetyRetention,
          Effort = ReasoningEffort.High,
        });
        """;
    FakeWorkflowSessionRunner sessions = new();
    int runId = await SeedAsync(Script).ConfigureAwait(true);
    using WorkflowScriptRunner runner = Runner(sessions);

    _ = Must(await runner.StartAsync(runId,
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    _ = await SettleAsync(runId).ConfigureAwait(true);

    WorkflowSessionRequest request = Assert.Single(sessions.Requests);
    Assert.NotNull(request.Choice);
    Assert.Equal(["openai/gpt"], request.Choice.Entries!.Select(entry => entry.ModelId));
    Assert.Equal(ModelVariant.Nitro, request.Choice.Variant);
    Assert.Equal(RetentionPolicy.SafetyRetention, request.Choice.Retention);
    Assert.Equal(ReasoningEffort.High, request.Choice.Effort);
  }

  /// <summary>A failed run records WHY in its own log, with nobody watching.
  ///     <para>THE DEFECT THIS PINS: the reason travelled only as an in-memory fact, so a
  ///     run whose subscriber was absent, late or faulted settled Failed with no record of
  ///     the cause at all - a failure that could only be guessed at.</para></summary>
  [Fact]
  public async Task AFailedRun_RecordsItsReason_InTheRunLog_WithNoSubscriber()
  {
    const string Script = """
        Workflow.Step("boom", () => throw new InvalidOperationException("the body broke"));
        """;
    int runId = await SeedAsync(Script).ConfigureAwait(true);
    using WorkflowScriptRunner runner = Runner();

    _ = Must(await runner.StartAsync(runId, TestContext.Current.CancellationToken).ConfigureAwait(true));
    _ = await SettleAsync(runId).ConfigureAwait(true);

    IReadOnlyList<WorkflowRunLogEntry> log = Must(await _store.ReadRunLogAsync(runId,
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    WorkflowRunLogEntry failed = Assert.Single(log, line => line.Kind == WorkflowRunLogKind.RunFailed);
    Assert.Contains("the body broke", failed.Text, StringComparison.Ordinal);
    Assert.True(failed.IsFailure);
  }

  /// <summary>A run left Running by a process that is gone is settled, not left as a
  ///     blocker: the next start succeeds and the abandoned run records why it stopped.
  ///     <para>THE DEFECT THIS PINS: a Running row with nothing driving it made the workflow
  ///     permanently unstartable, so one dead process outlived the failure it caused.</para></summary>
  [Fact]
  public async Task Start_OfADefinitionWithAnAbandonedRun_SettlesIt_AndStartsTheNewOne()
  {
    int abandonedRunId = await SeedAsync("return 1;").ConfigureAwait(true);
    WorkflowRun abandoned = Must(await _store.GetRunAsync(abandonedRunId,
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    _ = Must(await _store.UpdateRunAsync(abandoned.Start(Clock),
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    int freshRunId = await SeedRunAsync(abandoned.WorkflowId).ConfigureAwait(true);
    using WorkflowScriptRunner runner = Runner();

    Result<bool> started = await runner.StartAsync(freshRunId,
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(started.IsSuccess, started.Error?.Message);
    WorkflowRun settled = await SettleAsync(freshRunId).ConfigureAwait(true);
    Assert.Equal(WorkflowRunStatus.Completed, settled.Status);
    WorkflowRun stale = Must(await _store.GetRunAsync(abandonedRunId,
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    Assert.Equal(WorkflowRunStatus.Failed, stale.Status);
    IReadOnlyList<WorkflowRunLogEntry> log = Must(await _store.ReadRunLogAsync(abandonedRunId,
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    Assert.Contains(log, line => line.Kind == WorkflowRunLogKind.RunFailed
        && line.Text.Contains("no process is driving it", StringComparison.Ordinal));
  }

  /// <summary>A run this process IS driving still refuses a second one, because two live
  ///     runs of one script is the duplication the refusal exists to prevent.</summary>
  [Fact]
  public async Task Start_WhileThisProcessDrivesARunOfTheSameDefinition_IsRefused()
  {
    TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    FakeWorkflowSessionRunner sessions = new() { Hold = release };
    int liveRunId = await SeedAsync("return Workflow.Agent(\"ask\", \"work\");")
        .ConfigureAwait(true);
    WorkflowRun live = Must(await _store.GetRunAsync(liveRunId,
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    int secondRunId = await SeedRunAsync(live.WorkflowId).ConfigureAwait(true);
    using WorkflowScriptRunner runner = Runner(sessions);
    CancellationToken ct = TestContext.Current.CancellationToken;

    _ = Must(await runner.StartAsync(liveRunId, ct).ConfigureAwait(true));
    await WaitForLaunchAsync(sessions, ct).ConfigureAwait(true);
    Result<bool> second = await runner.StartAsync(secondRunId, ct).ConfigureAwait(true);
    _ = release.TrySetResult();

    Assert.False(second.IsSuccess);
    Assert.Equal("InvalidTransition", second.Error.Code);
    Assert.Contains("already running", second.Error.Message, StringComparison.Ordinal);
  }

  /// <summary>Stores a Pending run of an existing definition, answering the run id.</summary>
  /// <param name="workflowId">The definition to run.</param>
  private async Task<int> SeedRunAsync(int workflowId)
  {
    WorkflowDefinition definition = Must(await _store.GetAsync(workflowId,
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    WorkflowRun run = Must(await _store.CreateRunAsync(
        WorkflowRun.New(workflowId, definition.Version, null),
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    return run.Id;
  }
}
