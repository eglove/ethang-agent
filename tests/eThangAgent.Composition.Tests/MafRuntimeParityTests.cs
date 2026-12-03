using System.Globalization;
using System.Text.Json;
using eThangAgent.Agent.Application;
using eThangAgent.AgentDomain;
using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.OpenRouter.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.DependencyInjection;
using Ag = eThangAgent.AgentDomain.Agent;

// CA2007: 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007 // Consider calling ConfigureAwait on the awaited task

namespace eThangAgent.Composition.Tests;

/// <summary>The migration's parity evidence, measured over the container the app builds rather
///     than over a runtime assembled by hand: one real composition root, one real OpenRouter
///     ACL, one local mock provider, and the production turn handler.
///     <para>WHAT PARITY MEANS HERE: the four facts a session's behaviour is observed through -
///     the conversation a turn leaves behind, the usage rows it records, the child transcript
///     it persists, and the repair an interruption performs - are the facts the
///     pre-migration implementation produced. A defect in the runtime swap that no domain test
///     can see (a discarded request field, a lost usage row, an unrecorded child message)
///     surfaces here and nowhere else.</para>
///     <para>THE TWO AWKWARD CASES ARE THE POINT: a provider that fails twice then succeeds
///     must succeed without spending a model-walk entry, and a turn at 60 tool iterations must
///     complete. Both are asserted end to end, because the cap and the retry were each proved
///     in a unit test against a scripted client and neither proof survives a composition that
///     wires the wrong client.</para></summary>
[Trait("Category", "Process")]
public sealed class MafRuntimeParityTests
{
  private const string Model = "alpha/model";
  private const string OtherModel = "alpha/backup-model";

  /// <summary>One composed session: the container, the workspace it is rooted at, the mock
  ///     provider it calls, and the handler every assertion drives.
  ///     <para>THE TURN RUNS IN THIS PROCESS, as the composed-session rig does: the subject is
  ///     what the session sends and what it records, and a host-run turn would put both behind
  ///     a pipe.</para></summary>
  private sealed class Session : IAsyncDisposable
  {
    private readonly ServiceProvider _services;
    private readonly TestAppDatabase _db;
    private readonly string _root;

    private Session(ServiceProvider services, TestAppDatabase db, string root, string workspace,
        MockProviderServer provider, AgentId rootId)
    {
      _services = services;
      _db = db;
      _root = root;
      Workspace = workspace;
      Provider = provider;
      RootId = rootId;
    }

    public MockProviderServer Provider { get; }

    public string Workspace { get; }

    public AgentId RootId { get; }

    public Conversation Conversation => _services.GetRequiredService<Conversation>();

    public IAgentStore Store => _services.GetRequiredService<IAgentStore>();

    public IAgentRuntime Runtime => _services.GetRequiredService<IAgentRuntime>();

    /// <summary>Opens a session over a fresh database and workspace, with
    ///     <paramref name="modelIds"/> as the live selection and the first id serving.
    ///     <para>THE PROVIDER'S OWN RETRY IS PINNED TO ONE ATTEMPT, so the attempts a test
    ///     counts are the TURN's. Left at its default of four, a failing provider would recover
    ///     inside the ACL and the turn's retry path would never run.</para></summary>
    public static async Task<Session> StartAsync(params string[] modelIds)
    {
      ArgumentNullException.ThrowIfNull(modelIds);
      string root = TestTempRoot.CreateDirectory("ethang-parity").FullName;
      string workspace = Directory.CreateDirectory(Path.Combine(root, "ws")).FullName;
      TestAppDatabase db = TestAppDatabase.Create();
      MockProviderServer provider = new([.. modelIds.Select(MockModel.Of)]);
      provider.Start();
      provider.ServedModelId = modelIds[0];

      AgentSettings settings = new AgentSettings(
          new OpenRouterSettings("sk-or-test", provider.BaseUrl) { Retry = new RetryPolicy(1) },
          new AgentRunOptions(null, 2))
          .WithWorkspaceRoot(workspace)
          .WithWorkspaceId(WorkspaceIdentity.For(workspace));

      ServiceProvider services = new ServiceCollection()
          .AddEThangAgentCore(settings, Providers.OpenRouter,
              ModelConfig.Create(modelIds[0], 4096, 0.7f, 32_768).Value!,
              new AgentHostOptions(FixedWorkspaceContext.ForPath(workspace), new UnrootedPathResolver()),
              db.Database)
          .AddInProcessAgentRuntime(settings)
          .BuildServiceProvider();
      services.GetRequiredService<SessionModelPreferences>().ModelIds = modelIds;
      Result<AgentId> bootstrapped = await RootSessionBootstrapper.PersistRootAsync(
          services.GetRequiredService<IAgentStore>(), workspace, Providers.OpenRouter,
          modelIds[0], TestContext.Current.CancellationToken).ConfigureAwait(true);
      Assert.True(bootstrapped.IsSuccess, bootstrapped.Error?.Message);
      services.GetRequiredService<RootSessionIdentity>().Id = bootstrapped.Value;
      return new Session(services, db, root, workspace, provider, bootstrapped.Value);
    }

    /// <summary>Sends one turn through the container's handler.</summary>
    public Task<Result<string>> SendAsync(string text, TurnCallbacks? callbacks = null,
        CancellationToken ct = default)
        => _services.GetRequiredService<SendMessageCommandHandler>()
            .Handle(new SendMessageCommand(text), callbacks, ct: ct)
            .WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken);

    /// <summary>The usage rows the turn persisted, in insertion order: the ledger's own record
    ///     rather than the live callback's, so a row the store dropped is visible here.
    ///     </summary>
    public async Task<IReadOnlyList<AgentUsageRecorded>> UsageEventsAsync(AgentId agentId)
    {
      Result<IReadOnlyList<AgentDomainEvent>> events = await ((SqliteAgentStore)
          _services.GetRequiredService<IAgentStore>())
          .GetEventsAsync(agentId, TestContext.Current.CancellationToken).ConfigureAwait(true);
      Assert.True(events.IsSuccess, events.Error?.Message);
      return [.. events.Value.OfType<AgentUsageRecorded>()];
    }

    public async ValueTask DisposeAsync()
    {
      await _services.DisposeAsync().ConfigureAwait(false);
      Provider.Dispose();
      _db.Dispose();
      try
      {
        Directory.Delete(_root, recursive: true);
      }
      catch (IOException)
      {
        // Left behind deliberately: a passing test must not fail on cleanup.
      }
      catch (UnauthorizedAccessException)
      {
        // Same.
      }
    }
  }

  /// <summary>A responses body whose only output item is one function call.</summary>
  private static string FunctionCall(string callId, string arguments) =>
      JsonSerializer.Serialize(new
      {
        model = (string?)null,
        status = "completed",
        output = new object[]
        {
          new { type = "function_call", call_id = callId, name = "exec", arguments },
        },
        usage = new { input_tokens = 11, output_tokens = 5 },
      });

  /// <summary>A responses body carrying two function calls in one reply: the batch an
  ///     interruption has to answer call by call.</summary>
  private static string TwoFunctionCalls(string firstArguments, string secondArguments) =>
      JsonSerializer.Serialize(new
      {
        model = (string?)null,
        status = "completed",
        output = new object[]
        {
          new { type = "function_call", call_id = "call_a", name = "exec", arguments = firstArguments },
          new { type = "function_call", call_id = "call_b", name = "exec", arguments = secondArguments },
        },
        usage = new { input_tokens = 11, output_tokens = 5 },
      });

  /// <summary>The exec arguments for one program, in the envelope the tool declares.</summary>
  private static string Exec(string title, string program) =>
      JsonSerializer.Serialize(new { timeoutSeconds = 30, title, program });

  /// <summary>A ROOT TURN CALLS EXEC, READS A FILE INSIDE THE SCRIPT, AND ANSWERS.
  ///     <para>THE READ IS THE PART ONLY A COMPOSED SESSION CAN PROVE: the script resolves the
  ///     path through the workspace the container handed the engine, so a container that wired
  ///     the wrong root - or no root - fails here with FileNotFound rather than passing on a
  ///     bare 'the tool ran'.</para>
  ///     <para>THE CONVERSATION ORDER IS THE PROTOCOL: one assistant message carrying the call,
  ///     one tool message answering that call's id, then the answer. A runtime that appends the
  ///     answer before the result, or loses the pairing, breaks a later request.</para></summary>
  [Fact]
  public async Task RootTurn_CallsExec_ReadsAFileInsideTheScript_AndAnswers()
  {
    await using Session session = await Session.StartAsync(Model).ConfigureAwait(true);
    await File.WriteAllTextAsync(Path.Combine(session.Workspace, "notes.txt"),
        "parity line one\nparity line two\n", TestContext.Current.CancellationToken).ConfigureAwait(true);
    int calls = 0;
    session.Provider.Responder = _ =>
    {
      calls++;
      return calls == 1
          ? MockAnswer.Ok(FunctionCall("call_1", Exec("read the notes",
              "return Tools.read(new { path = ResolvePath(\"notes.txt\"), startLine = 1, endLine = 5 });")))
          : MockAnswer.Ok(MockProviderServer.Completion(null, "the notes read parity line one"));
    };
    List<string> toolResults = [];

    Result<string> turn = await session.SendAsync("read my notes",
        new TurnCallbacks(OnToolResult: (name, summary, content, isError, rich) => toolResults.Add(content)),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(turn.IsSuccess, turn.Error?.Message);
    Assert.Equal("the notes read parity line one", turn.Value);
    string toolResult = Assert.Single(toolResults);
    Assert.Contains("parity line one", toolResult, StringComparison.Ordinal);
    Assert.DoesNotContain("Error [", toolResult, StringComparison.Ordinal);

    IReadOnlyList<Message> messages = session.Conversation.Messages;
    Assert.Equal(Role.User, messages[0].Role);
    Assert.Equal("read my notes", messages[0].Content);
    Message call = Assert.Single(messages, m => m.Role is Role.Assistant && m.ToolCalls is { Count: > 0 });
    ToolCall requested = Assert.Single(call.ToolCalls!);
    Assert.Equal("exec", requested.Name);
    Assert.Equal("call_1", requested.Id);
    Message answered = Assert.Single(messages, m => m.Role is Role.Tool);
    Assert.Equal("call_1", answered.ToolCallId);
    Assert.Equal("the notes read parity line one", messages[^1].Content);
    Assert.Equal(Role.Assistant, messages[^1].Role);
    Assert.True(messages.ToList().IndexOf(answered) < messages.Count - 1,
        "the tool result must precede the answer that reads it");
  }

  /// <summary>A ROOT TURN RECORDS ONE USAGE ROW PER MODEL CALL, carrying the turn id, the
  ///     iteration number and the provider's own token counts.
  ///     <para>THE ROWS COME FROM THE LEDGER, not from the live callback: a row the store
  ///     dropped still fired the callback, so reading the ledger is the only way to prove the
  ///     row was persisted.</para>
  ///     <para>TWO CALLS, TWO ROWS, ONE TURN, ITERATIONS 0 AND 1. The iteration is the
  ///     pre-migration numbering: the row is written before the counter advances, so the first
  ///     call of a turn is iteration 0.</para></summary>
  [Fact]
  public async Task RootTurn_RecordsOneUsageRowPerModelCall_CarryingTurnIterationAndTokens()
  {
    await using Session session = await Session.StartAsync(Model).ConfigureAwait(true);
    int calls = 0;
    session.Provider.Responder = _ =>
    {
      calls++;
      return calls == 1
          ? MockAnswer.Ok(FunctionCall("call_1", Exec("one step", "return \"step one\";")))
          : MockAnswer.Ok(MockProviderServer.Completion(null, "both steps done",
              inputTokens: 21, outputTokens: 9));
    };

    Result<string> turn = await session.SendAsync("do two steps",
        ct: TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(turn.IsSuccess, turn.Error?.Message);
    Assert.Equal(2, session.Provider.ResponseRequestCount);
    IReadOnlyList<AgentUsageRecorded> rows = await session.UsageEventsAsync(session.RootId)
        .ConfigureAwait(true);
    Assert.Equal(2, rows.Count);
    Guid turnId = Assert.Single(rows.Select(row => row.TurnId).Distinct().ToList());
    Assert.NotEqual(Guid.Empty, turnId);
    Assert.Equal([0, 1], rows.Select(row => row.Iteration));
    Assert.Equal([11, 21], rows.Select(row => row.InputTokens));
    Assert.Equal([5, 9], rows.Select(row => row.OutputTokens));
    Assert.All(rows, row => Assert.Equal(session.RootId, row.AgentId));
    Assert.All(rows, row => Assert.Equal(Model, row.ModelId));
  }

  /// <summary>A CHILD SPAWNED FROM THE ROOT RUNS TO COMPLETION AND ITS TRANSCRIPT PERSISTS IN
  ///     THE ORDER THE MESSAGES WERE EXCHANGED.
  ///     <para>THE CHILD IS STARTED THROUGH THE CONTAINER'S OWN RUNTIME, so the run path under
  ///     test is the one a spawn takes: the record is persisted, dispatched, and settled by the
  ///     runtime rather than by a direct call to the loop.</para>
  ///     <para>THE TRANSCRIPT IS READ BACK FROM THE STORE, which is what a resumed run and the
  ///     app's own cell both read. A runtime that kept the history in its own session and never
  ///     wrote it would pass every in-memory assertion and fail here.</para></summary>
  [Fact]
  public async Task ChildAgent_SpawnedFromTheRoot_RunsToCompletion_AndPersistsItsTranscriptInOrder()
  {
    await using Session session = await Session.StartAsync(Model).ConfigureAwait(true);
    int calls = 0;
    session.Provider.Responder = _ =>
    {
      calls++;
      return calls == 1
          ? MockAnswer.Ok(FunctionCall("child_1", Exec("child step", "return \"child step ran\";")))
          : MockAnswer.Ok(MockProviderServer.Completion(null, "child report: the work is done"));
    };
    AgentId childId = AgentId.NewId();
    AgentRecord child = AgentRecord.Started(childId, Model, label: "parity child",
        taskPrompt: "do the child work", DateTimeOffset.UtcNow,
        contract: null, provider: Providers.OpenRouter,
        workspaceId: WorkspaceIdentity.For(session.Workspace));
    Result<string> saved = await session.Store.SaveAsync(child, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(saved.IsSuccess, saved.Error?.Message);

    Result<AgentId> started = await session.Runtime.Start(child, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(started.IsSuccess, started.Error?.Message);
    Result<AgentRunOutcome> settled = await session.Runtime
        .WhenSettledAsync(childId, TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(settled.IsSuccess, settled.Error?.Message);
    Assert.Equal(AgentStatus.Completed, settled.Value.Status);
    Assert.Equal("child report: the work is done", settled.Value.Report);
    Result<AgentRecord> row = await session.Store.GetAsync(childId, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(row.IsSuccess, row.Error?.Message);
    Assert.Equal(AgentStatus.Completed, row.Value.Status);
    Assert.Equal("child report: the work is done", row.Value.FinalReport);

    Result<IReadOnlyList<Message>> persisted = await session.Store
        .GetTranscriptAsync(childId, TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(persisted.IsSuccess, persisted.Error?.Message);
    IReadOnlyList<Message> transcript = persisted.Value;
    Assert.Equal("do the child work", transcript[0].Content);
    Assert.Equal(Role.User, transcript[0].Role);
    Message call = Assert.Single(transcript, m => m.Role is Role.Assistant && m.ToolCalls is { Count: > 0 });
    Assert.Equal("exec", Assert.Single(call.ToolCalls!).Name);
    Message answered = Assert.Single(transcript, m => m.Role is Role.Tool);
    Assert.Equal("child_1", answered.ToolCallId);
    Assert.Contains("child step ran", answered.Content, StringComparison.Ordinal);
    Assert.Equal("child report: the work is done", transcript[^1].Content);
    Assert.Equal(Role.Assistant, transcript[^1].Role);
    Assert.True(transcript.ToList().IndexOf(answered) < transcript.Count - 1,
        "the persisted transcript must keep the tool result ahead of the final report");
  }

  /// <summary>AN INTERRUPTED TURN LEAVES THE CONVERSATION WELL-FORMED: every tool call has a
  ///     matching result, and the partial answer is absent.
  ///     <para>THE INTERRUPTION LANDS MID-BATCH - after the assistant message that carries two
  ///     calls, while the first call is still running - which is the one window where a
  ///     conversation can be left with dangling calls. Both calls are answered, because a later
  ///     request carrying an unanswered call is rejected by the provider.</para>
  ///     <para>THE PARTIAL ANSWER IS THE SECOND HALF: the cancelled turn must add no assistant
  ///     message after the tool results, so nothing a user reads is presented as the answer to a
  ///     turn that never finished.</para>
  ///     <para>THE INTERRUPTION IS ARRANGED THROUGH A GATE THE TEST OWNS, never a clock. The
  ///     first call's script signals <c>started</c> on entry and blocks on <c>release</c>; the
  ///     test waits for <c>started</c>, cancels, and only then sets <c>release</c>. So the first
  ///     call is provably in flight when the cancellation is delivered and the second call has
  ///     provably not begun, which is the state the assertions read.</para></summary>
  [Fact]
  public async Task InterruptedTurn_AnswersEveryToolCall_AndLeavesNoPartialAnswer()
  {
    await using Session session = await Session.StartAsync(Model).ConfigureAwait(true);
    using CancellationTokenSource cts = new();
    using InterruptionGate gate = InterruptionGate.Create();
    int calls = 0;
    session.Provider.Responder = _ =>
    {
      calls++;
      return calls == 1
          ? MockAnswer.Ok(TwoFunctionCalls(
              Exec("slow step", gate.SlowStepProgram),
              Exec("fast step", "return \"fast done\";")))
          : MockAnswer.Ok(MockProviderServer.Completion(null, "the answer that must not appear"));
    };

    Task<Result<string>> turn = session.SendAsync("run two steps", ct: cts.Token);
    await gate.Started.WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    await cts.CancelAsync().ConfigureAwait(true);
    gate.Release();
    Result<string> settled = await turn.ConfigureAwait(true);

    Assert.False(settled.IsSuccess, "a cancelled turn is a failure, never a success with no answer");
    Assert.Equal(Ag.TurnCancelledCode, settled.Error.Code);
    IReadOnlyList<Message> messages = session.Conversation.Messages;
    Message call = Assert.Single(messages, m => m.Role is Role.Assistant && m.ToolCalls is { Count: > 0 });
    Assert.Equal(["call_a", "call_b"], call.ToolCalls!.Select(c => c.Id));
    List<Message> answered = [.. messages.Where(m => m.Role is Role.Tool)];
    Assert.Equal(["call_a", "call_b"], answered.Select(m => m.ToolCallId));
    Assert.All(answered, m => Assert.Equal(Ag.InterruptedToolResult, m.Content));
    Assert.DoesNotContain(messages, m => m.Content.Contains("must not appear", StringComparison.Ordinal));
    Assert.Equal(Role.Tool, messages[^1].Role);
  }

  /// <summary>A TURN WHOSE PROVIDER FAILS TWICE THEN SUCCEEDS SUCCEEDS, WITHOUT SPENDING A
  ///     MODEL-WALK ENTRY.
  ///     <para>THE RETRY IS VISIBLE ON THE TURN'S RETRY CHANNEL, NOT IN THE USAGE ROWS: a
  ///     failed provider call produces no response and therefore records no row, which is the
  ///     documented contract. What the rows must show is the shape a retried turn has always
  ///     had - exactly one row, numbered iteration 0 - so a retry can never be mistaken for a
  ///     second model call.</para>
  ///     <para>THE WALK DID NOT ADVANCE: no drop was reported, and every request the provider
  ///     received named the FIRST configured model. A walk that advanced on a transient fault
  ///     would spend the session's backup on a hiccup and leave the user on a model they did not
  ///     choose.</para></summary>
  [Fact]
  public async Task TurnWhoseProviderFailsTwiceThenSucceeds_Succeeds_WithoutAdvancingTheWalk()
  {
    await using Session session = await Session.StartAsync(Model, OtherModel).ConfigureAwait(true);
    int calls = 0;
    session.Provider.Responder = _ =>
    {
      calls++;
      return calls <= 2
          ? MockAnswer.Refuse(500, /*lang=json,strict*/ "{\"error\":\"upstream hiccup\"}")
          : MockAnswer.Ok(MockProviderServer.Completion(null, "recovered on the same model"));
    };
    List<(int Attempt, string Reason)> retries = [];
    List<string> dropped = [];

    Result<string> turn = await session.SendAsync("say something",
        new TurnCallbacks(
            OnStreamRetrying: (attempt, delay, reason) => retries.Add((attempt, reason)),
            OnModelDropped: (model, vendor, code, reason) => dropped.Add(model + "/" + code)),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(turn.IsSuccess, turn.Error?.Message);
    Assert.Equal("recovered on the same model", turn.Value);
    Assert.Equal(3, session.Provider.ResponseRequestCount);
    Assert.Equal([2, 3], retries.Select(retry => retry.Attempt));
    Assert.All(retries, retry => Assert.Contains("500", retry.Reason, StringComparison.Ordinal));
    Assert.Empty(dropped);
    Assert.All(session.Provider.ResponseBodies, body => Assert.Contains(Model, body, StringComparison.Ordinal));
    IReadOnlyList<AgentUsageRecorded> rows = await session.UsageEventsAsync(session.RootId)
        .ConfigureAwait(true);
    AgentUsageRecorded row = Assert.Single(rows);
    Assert.Equal(0, row.Iteration);
    Assert.Equal(Model, row.ModelId);
  }

  /// <summary>A TURN AT 60 TOOL ITERATIONS COMPLETES.
  ///     <para>THE CAP IS GONE END TO END, which is a different claim from the unit test that
  ///     proves the factory lifts it: this turn runs through the container's own client, its
  ///     policy middleware and its invoker, so a second construction path that left the default
  ///     of 40 in place would fail here at iteration 40 and nowhere else.</para>
  ///     <para>SIXTY-ONE MODEL CALLS, SIXTY-ONE USAGE ROWS: the count is the assertion. A turn
  ///     that stopped early would still report success with a truncated answer.</para></summary>
  [Fact]
  public async Task TurnAtSixtyToolIterations_Completes()
  {
    await using Session session = await Session.StartAsync(Model).ConfigureAwait(true);
    int calls = 0;
    session.Provider.Responder = _ =>
    {
      calls++;
      string step = calls.ToString(CultureInfo.InvariantCulture);
      return calls <= 60
          ? MockAnswer.Ok(FunctionCall("call_" + calls.ToString("D2", CultureInfo.InvariantCulture),
              Exec("step " + step, "return \"step " + step + "\";")))
          : MockAnswer.Ok(MockProviderServer.Completion(null, "sixty steps done"));
    };

    Result<string> turn = await session.SendAsync("do sixty steps",
        ct: TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(turn.IsSuccess, turn.Error?.Message);
    Assert.Equal("sixty steps done", turn.Value);
    Assert.Equal(61, session.Provider.ResponseRequestCount);
    Assert.Equal(60, session.Conversation.Messages.Count(m => m.Role is Role.Tool));
    IReadOnlyList<AgentUsageRecorded> rows = await session.UsageEventsAsync(session.RootId)
        .ConfigureAwait(true);
    Assert.Equal(61, rows.Count);
    Assert.Equal(Enumerable.Range(0, 61), rows.Select(row => row.Iteration));
  }

  /// <summary>The two named events one interrupted batch is arranged through: the first call's
  ///     script signals <c>started</c> on entry and blocks on <c>release</c>, so the test knows
  ///     the call is running before it cancels and the call cannot finish before it is told to.
  ///     <para>THE NAMES CARRY A GUID because the events are process-wide and the suite runs
  ///     several sessions at once; a fixed name would let one run's script release another's
  ///     block. The script reaches them by name because a program sees only <c>Shell</c>,
  ///     <c>Tools</c> and the BCL, never a field on this class.</para>
  ///     <para>BOTH WAITS ARE BOUNDED: a script whose gate is never released gives up and returns
  ///     its own text, and the test's wait for <c>started</c> is bounded by the ceiling, so a
  ///     broken gate fails a fact instead of hanging the run.</para></summary>
  private sealed class InterruptionGate : IDisposable
  {
    private readonly EventWaitHandle _started;
    private readonly EventWaitHandle _release;
    private readonly RegisteredWaitHandle _registration;

    private InterruptionGate(EventWaitHandle started, EventWaitHandle release, string program,
        Task startedTask, RegisteredWaitHandle registration)
    {
      _started = started;
      _release = release;
      _registration = registration;
      Started = startedTask;
      SlowStepProgram = program;
    }

    /// <summary>Completes once the first call's script has entered the gate, and faults when it
    ///     never does.</summary>
    public Task Started { get; }

    /// <summary>The exec arguments for the call that blocks inside the gate.</summary>
    public string SlowStepProgram { get; }

    public static InterruptionGate Create()
    {
      string id = Guid.NewGuid().ToString("N");
      string startedName = "eThangAgent.parity.started." + id;
      string releaseName = "eThangAgent.parity.release." + id;
      EventWaitHandle started = new(false, EventResetMode.ManualReset, startedName);
      EventWaitHandle release = new(false, EventResetMode.ManualReset, releaseName);
      TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
      RegisteredWaitHandle registration = ThreadPool.RegisterWaitForSingleObject(
          started, Signalled, entered, TestCeiling.Value, executeOnlyOnce: true);
      return new InterruptionGate(started, release, Program(startedName, releaseName),
          entered.Task, registration);
    }

    /// <summary>Lets the blocked call finish; called only after the cancellation is delivered.
    ///     </summary>
    public void Release() => _release.Set();

    public void Dispose()
    {
      _ = _registration.Unregister(null);
      _started.Dispose();
      _release.Dispose();
    }

    /// <summary>Completes the wait when the script enters the gate, and faults it when the gate
    ///     was never entered inside the ceiling.</summary>
    private static void Signalled(object? state, bool timedOut)
    {
      TaskCompletionSource entered = (TaskCompletionSource)state!;
      if (timedOut)
      {
        _ = entered.TrySetException(new TimeoutException(
            "the first tool call never entered the interruption gate"));
        return;
      }

      _ = entered.TrySetResult();
    }

    private static string Program(string startedName, string releaseName) =>
        "System.Threading.EventWaitHandle started = new(false, "
        + "System.Threading.EventResetMode.ManualReset, \"" + startedName + "\");\n"
        + "started.Set();\n"
        + "System.Threading.EventWaitHandle release = "
        + "System.Threading.EventWaitHandle.OpenExisting(\"" + releaseName + "\");\n"
        + "release.WaitOne(TimeSpan.FromSeconds(60));\n"
        + "return \"slow done\";";
  }
}

#pragma warning restore CA2007 // Consider calling ConfigureAwait on the awaited task
