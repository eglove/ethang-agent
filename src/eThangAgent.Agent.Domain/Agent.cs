using System.Diagnostics.CodeAnalysis;
using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain;

public class Agent(IModelProvider provider, Conversation conversation, ModelConfig config,
    IToolRegistry tools, AgentOptions? options = null)
{
  /// <summary>Bounded auto-continuations per turn when a response ends with
  ///     <see cref="FinishReason.Length"/>.</summary>
  public const int DefaultMaxAutoContinuations = 8;

  /// <summary>Default utilization percent that trips the prune. The pressure
  ///     policy's small-window ceiling: <see cref="ContextPressurePolicy.For"/> derives every
  ///     pressure from the context window, and windows at or below
  ///     <see cref="ContextPressurePolicy.SmallWindowMax"/> keep this ceiling.</summary>
  public const double DefaultPressureCeiling = 80.0;

  /// <summary>Verbatim prefix of the one-time soft reminder the loop appends when
  ///     utilization first reaches the policy's soft level: names the pressure, names the
  ///     tool, names the ceiling. Never repeats until the pressure cycle resets.</summary>
  public const string SoftReminderPrefix = "[context:";

  /// <summary>How many times above the conversation's own character estimate a
  ///     provider-reported input-token count may sit and still be believed. Server-side
  ///     tool calls (OpenRouter web_search) ride the provider's token accounting with
  ///     their search pages but never enter the message history, so a report far beyond
  ///     estimate x this factor is inflation, not context — a prune must not fire on
  ///     it. 4 is beyond any legitimate ratio: a real request's system prompt and tool
  ///     definitions are a fraction of a genuinely full context, never 4x it.</summary>
  public const double MaxTrustedUsageOverEstimate = 4.0;

  /// <summary>Appended as a System message after a length-truncated assistant response.
  ///     Verbatim contract: the model must resume exactly where it stopped.</summary>
  public const string ContinuationPrompt =
      "[Your previous message was cut off by the output limit. Continue exactly where you stopped; do not repeat earlier text.]";

  /// <summary>Appended as a System message after a length-truncated response that
  ///     carried NO visible text: the output budget was consumed before any content
  ///     surfaced (typically hidden reasoning). The generic continuation prompt is
  ///     wrong here — there is nothing to resume — and it invites a full
  ///     re-derivation, i.e. another truncated multi-minute stall (2026-10-08:
  ///     subagents sat in consecutive 3-10 minute provider calls producing empty
  ///     responses). This nudge names the situation and demands the short path.</summary>
  public const string EmptyContinuationPrompt =
      "[Your previous response hit the output limit with no visible text — the budget was consumed before any content surfaced, likely by hidden reasoning. Do NOT re-derive your previous work: give the answer or next tool call directly and concisely, skipping any long reasoning pass.]";

  /// <summary>Appended as a System message the moment a content-free answer arrives.
  ///     Verbatim contract: the reply produced nothing, and what to do instead.</summary>
  public const string EmptyAnswerNudge =
      "[Your previous reply came back empty — no text and no tool call reached me, so nothing happened. Do not wait and do not re-read what you already have: make the next tool call, or state your answer, in this reply. If you cannot proceed, say plainly what is blocking you.]";

  /// <summary>Replaces a content-free answer in the transcript. An empty assistant message is
  ///     not a turn boundary: it is a provider fault the model must not be paid for re-reading.</summary>
  public const string EmptyAnswerDrop = "[an empty reply was dropped: it carried no text and no tool call.]";

  /// <summary>Failure code returned when the per-turn empty-answer budget is spent: the turn
  ///     ends loudly instead of succeeding with an answer that says nothing.</summary>
  public const string MaxEmptyAnswersCode = "MaxEmptyAnswers";

  /// <summary>Error code returned (as a Result failure, never an exception) when the turn's
  ///     token fires mid-loop.</summary>
  public const string TurnCancelledCode = "TurnCancelled";

  /// <summary>Error code returned (as a Result failure, never an exception) when the
  ///     repeat guard ends the turn: the same call repeated past the critical error
  ///     (the 14th breaker-counted call). A child's turn ends and settles back to the
  ///     parent; at root the turn ends and control returns to the user.</summary>
  public const string RepeatGuardStopCode = "RepeatGuardStop";

  /// <summary>Synthetic tool result appended for each tool call left unanswered by an
  ///     interruption. Verbatim contract: tells the model why its calls produced nothing.</summary>
  public const string InterruptedToolResult = "[turn interrupted by the user; this call never ran]";

  /// <summary>Verbatim prefix of the System message appended when the provider fails
  ///     mid-turn: the persisted transcript records WHY the turn stopped instead of
  ///     ending on a bare tool result (the failure was previously UI-notice only).</summary>
  public const string TurnFailedPrefix = "[turn failed] ";

  /// <summary>Verbatim final System line appended when the repeat guard ends the turn:
  ///     the conversation ends on WHY the turn stopped, never on a bare tool result.</summary>
  public const string RepeatGuardStopLine = "[repeat guard] turn ended: the same call repeated past the critical error";

  /// <summary>Verbatim prefix of the System message appended when a run finishes
  ///     well inside the budget it asked for. It states the two numbers the result already
  ///     carries and names the narrowing move; it never tells the caller to raise a budget.
  ///     At most once per turn, so it can never become background noise.</summary>
  public const string OverProvisionedPrefix = "[budget] ";

  /// <summary>Verbatim prefix a tool result carries when the conversation shrank
  ///     during this turn (the context_edit tool's contract). The loop rests
  ///     auto-pruning for the rest of the turn; persistence replaces the
  ///     transcript instead of appending the turn's slice.</summary>
  public const string ContextShrinkSentinel = "[context: shrank";

  /// <summary>Provider error code for a context-window overflow. The provider ACL maps
  ///     the wire-level fact (an HTTP 400 body naming the context-length fault) to this
  ///     domain code; the domain reacts to the code and never knows HTTP exists. On it,
  ///     the loop runs one FORCED prune (bypassing the utilization threshold) and
  ///     re-sends the same request once.</summary>
  public const string ContextWindowExceededCode = "ContextWindowExceeded";

  /// <summary>Failure code returned when an overflow recovery cannot run because the serving
  ///     model's context window is unresolved: retrying without a prune would fail identically.</summary>
  public const string PruneUnavailableCode = "PruneUnavailable";

  /// <summary>Verbatim prefix of the System line a successful prune appends: the model is
  ///     told the middle of its conversation is gone, so it does not act on a history it
  ///     can no longer read.</summary>
  public const string PruneNoticePrefix = "[context: pruned";

  private readonly IModelProvider _provider = provider ?? throw new ArgumentNullException(nameof(provider));
  private readonly IToolRegistry _tools = tools ?? throw new ArgumentNullException(nameof(tools));
  private readonly ISystemPromptProvider? _systemPrompt = options?.SystemPrompt;
  private readonly IContextMonitor? _contextMonitor = options?.ContextMonitor;
  private readonly IContextWindowSource? _windowSource = options?.WindowSource;
  private readonly IImageStore? _images = options?.Images;
  private readonly IAgentHeartbeat? _heartbeat = options?.Heartbeat;
  private readonly IAgentEvents? _events = options?.Events;
  private readonly int _maxAutoContinuations = options?.MaxAutoContinuations ?? DefaultMaxAutoContinuations;
  // The empty-answer budget is the SAME KNOB, never a second one: both are 'the provider gave
  // the loop nothing to act on', so a host that tunes one tunes both.
  private readonly int _maxEmptyAnswers = options?.MaxAutoContinuations ?? DefaultMaxAutoContinuations;
  private readonly string? _sessionId = options?.SessionId;
  private readonly Action<string>? _onStreamActivity = options?.OnStreamActivity;
  private readonly IAgentEventLog? _eventLog = options?.EventLog;
  private readonly IUsagePriceSource? _usagePrices = options?.UsagePrices;
  private readonly string? _workspaceId = options?.WorkspaceId;
  private readonly Func<TimeSpan, CancellationToken, Task>? _turnRetryDelay = options?.TurnRetryDelay;
  private readonly ModelWalkSource? _modelWalk = options?.ModelWalk;
  private readonly ToolRepeatGuard _repeatGuard = new();
  private readonly ReadFreshnessLedger _readLedger = new();

  /// <summary>THE REQUEST PREFIX, SNAPSHOTTED ONCE PER TURN (issue #267). The system
  ///     prompt and the tool definitions are the leading bytes of every request, so a
  ///     value that changes between iterations invalidates the provider's prompt cache
  ///     from its first changed character - every later token re-billed at full input
  ///     price, silently. Before this field existed the loop called
  ///     <c>_systemPrompt.Build()</c> at three sites and read
  ///     <c>_tools.Definitions</c> at two, all inside the iteration loop, so ANY
  ///     provider whose Build() was not pure (a store read, a file read, a listing that
  ///     hot-reloaded mid-turn) rewrote the prefix and there was nothing to notice it
  ///     with.
  ///     <para>The snapshot is taken at the START of each turn and reused for every
  ///     iteration of that turn. That is the deliberate boundary: content that
  ///     legitimately changes mid-session (a skill installed while the user works) takes
  ///     effect on the NEXT turn, which is a cache miss the user asked for, instead of
  ///     on an arbitrary iteration, which is a cache miss nobody asked for. Null until
  ///     the first turn runs; legacy wiring with no prompt provider snapshots null.</para></summary>
  private RequestPrefix _turnPrefix = RequestPrefix.Unrendered;

  public Conversation Conversation { get; } = conversation ?? throw new ArgumentNullException(nameof(conversation));

  private static IDisposable SubscribeSink(Conversation conversation, IAgentTranscriptStore sink)
  {
    return conversation.Subscribe(
        onAdded: message => _ = PersistQuietlyAsync(sink, message),
        onReplaced: () => _ = ReplaceQuietlyAsync(conversation, sink));
  }

  /// <summary>Incremental transcript persistence: when a sink is wired, every
  ///     conversation mutation flows to it at the safe point where the message is
  ///     added. A sink fault is swallowed (best-effort persistence): the loop must
  ///     never crash because persistence hiccupped — the terminal flush retries.</summary>
  private static async Task PersistQuietlyAsync(IAgentTranscriptStore sink, Message message)
  {
    try
    {
      await sink.AppendAsync(message).ConfigureAwait(false);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // Swallowed deliberately: best-effort incremental persistence; the terminal
      // flush retries anything left pending.
    }
  }

  private static async Task ReplaceQuietlyAsync(Conversation conversation, IAgentTranscriptStore sink)
  {
    try
    {
      await sink.ReplaceAsync(conversation.Messages).ConfigureAwait(false);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // Swallowed deliberately: see PersistQuietlyAsync.
    }
  }
  public ModelConfig Config { get; } = config ?? throw new ArgumentNullException(nameof(config));

  // Incremental transcript persistence: subscribed here (after the conversation
  // property initializer) so the subscription sees no earlier state; seed messages
  // from resume hydration were persisted by their original run and are not re-sent.
  /// <summary>The live transcript subscription handle; null when no sink is wired.
  ///     Observable, and DISPOSABLE by whoever owns this agent's lifetime: a host that
  ///     rebuilds an agent over the same conversation (the root holder) retires the old
  ///     subscription, because two live subscriptions would push every message twice.
  ///     Non-null means the loop persists incrementally.</summary>
  internal IDisposable? TranscriptSubscription { get; } = SubscribeTranscript(conversation, options?.TranscriptSink);

  /// <summary>Subscribes the wired sink and, when it is the ROOT's sink, registers the lease
  ///     with it so the sink retires the previous build's subscription. Roots are rebuilt on
  ///     every model change over the same conversation; a second live subscription would push
  ///     every message twice. Child sinks are per-run and need no retirement.</summary>
  private static IDisposable? SubscribeTranscript(Conversation conversation, IAgentTranscriptStore? sink)
  {
    if (sink is null)
    {
      return null;
    }

    IDisposable lease = SubscribeSink(conversation, sink);
    if (sink is RootTranscriptSink rootSink)
    {
      rootSink.TrackSubscription(lease);
    }

    return lease;
  }

  /// <summary>Identity of this agent: the persisted id when the options carry one, otherwise a fresh one.</summary>
  public AgentId Id { get; } = options?.Id ?? AgentId.NewId();

  /// <summary>Tool calls executed during the most recent SendMessage; 0 when the turn ended without any.</summary>
  public int LastTurnToolCalls { get; private set; }

  /// <summary>True when a tool result carried <see cref="ContextShrinkSentinel"/>
  ///     during the most recent SendMessage; reset at the start of each turn.</summary>
  public bool ShrankThisTurn { get; private set; }

  private bool _shrankThisTurnObserved;

  /// <summary>True once the over-provisioned nudge has spoken this turn. Turn-local,
  ///     reset at the turn's start beside <c>_shrankThisTurnObserved</c>: the fact is
  ///     worth stating once, and repeating it on every cheap run would train the model
  ///     to skip every line the harness adds.</summary>
  private bool _budgetNudgeShown;

  /// <summary>One-time soft reminder state: true from the iteration the reminder was
  ///     appended until the pressure cycle resets (a successful prune or an
  ///     observed context shrink). A failed prune does NOT reset it.</summary>
  private bool _softReminderShown;

  /// <summary>The model the provider named as serving the most recent call, or the
  ///     configured model when it named none. Tools that attribute their work read it
  ///     through <c>AmbientServingModel</c> for the duration of each call.</summary>
  private string? _servingModelId;

  /// <summary>True when the last successful compaction's outcome WAS a handoff
  ///     (issue #234): the composition layer reads this after the turn ends and launches
  ///     the new session with the outcome's summary as its seed. One-shot per
  ///     compaction: the composition resets it via <see cref="ClearHandoffPending"/>
  ///     after it acts. The handoff acts at the turn's END, not mid-decision: the
  ///     turn continues normally after the compaction.</summary>
  public bool HandoffPending { get; private set; }

  /// <summary>The handoff summary the last handoff outcome carried (issue #234): the
  ///     seed the new session launches with. Null when no handoff is pending. Cleared
  ///     with <see cref="ClearHandoffPending"/>.</summary>
  public string? HandoffSummary { get; private set; }

  /// <summary>Clears <see cref="HandoffPending"/> after the composition has acted on it
  ///     (launched the new session with the compaction's summary as its seed).</summary>
  public void ClearHandoffPending()
  {
    HandoffPending = false;
    HandoffSummary = null;
  }

  /// <summary>TEST SEAM (issue #234 fix round): drives the handoff-pending state
  ///     directly, so the host's emit tests can stage a pending handoff without running
  ///     a compaction. Production never calls this — the flag is set only from a
  ///     compaction outcome.</summary>
  internal void SetHandoffForTests(bool pending, string? summary)
  {
    HandoffPending = pending;
    HandoffSummary = summary;
  }

  /// <summary>
  /// Runs one user turn through the provider/tool loop. Content deltas stream out through
  /// <see cref="TurnCallbacks.OnContentDelta"/> exactly as the provider emits them — every
  /// iteration, interstitial text between tool calls included — and
  /// <see cref="TurnCallbacks.OnIterationEnd"/> fires once after each provider response so
  /// observers can separate iterations. All callbacks are optional: providers without
  /// streaming support simply never invoke the delta callback, and the returned result is
  /// identical either way. Callbacks may fire on arbitrary threads; observers must marshal
  /// to their own context.
  ///
  /// Steering: when <paramref name="inbox"/> is supplied, messages posted to it while the
  /// turn runs are drained as User messages — once before the turn starts (leftovers from a
  /// previous turn) and once at each iteration boundary after the cancellation check. They
  /// are never drained between an assistant tool-call message and its results.
  ///
  /// Interruption: cancellation is a Result failure, not a crash. When <paramref name="ct"/>
  /// fires mid-turn the conversation is repaired first — every unanswered tool call receives
  /// the synthetic <see cref="InterruptedToolResult"/> so history stays protocol-valid — and
  /// the method returns Failure(TurnCancelled).
  /// </summary>
  public async Task<Result<string>> SendMessage(string text,
      TurnCallbacks? callbacks = null,
      IAgentInbox? inbox = null,
      IReadOnlyList<MessagePart>? imageParts = null,
      string? userMessageId = null,
      CancellationToken ct = default)
  {
    try
    {
      return await RunTurnAsync(text, callbacks, inbox, imageParts, userMessageId, ct)
          .ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
      RepairInterruptedToolCalls();
      return Result.Failure<string>(new DomainError(TurnCancelledCode, RuntimeErrors.TurnCancelled));
    }
  }

  /// <summary>The frozen request prefix for one turn (issue #267): the rendered system
  ///     prompt and the tool definitions, read ONCE at the turn's start and reused by
  ///     every iteration. Both are leading bytes of the request, so this snapshot is what
  ///     makes the prefix provably stable within a turn - the property prompt caching
  ///     depends on and the harness previously could not state.</summary>
  private sealed record RequestPrefix(string? SystemPrompt, IReadOnlyList<ToolDefinition> Tools)
  {
    /// <summary>The pre-turn state: no prompt rendered, no tools read. Every turn
    ///     replaces it before its first iteration, so this value is only ever observed
    ///     by code that runs outside a turn (nothing does today - the estimate path it
    ///     guards runs inside one).</summary>
    public static RequestPrefix Unrendered { get; } = new(null, []);
  }

  /// <summary>Turn-local loop state: the bounded-retry counters an overflow recovery
  ///     or an auto-continuation set for the REMAINDER of the turn (never carried
  ///     between turns).</summary>
  private sealed class TurnState
  {
    // Auto-continuations used by this turn only: reset at the turn's start, never
    // carried between turns. Properties, not fields: the repo's naming rules prefix
    // every field — including nested-class ones.
    public int Continuations { get; set; }
    // Content-free answers this turn: a separate counter from Continuations because the
    // remedies differ, even though the budget is one knob.
    public int EmptyAnswers { get; set; }
    // Turn identity for the reasoning telemetry channel (issue #263): a fresh id per
    // turn, so a resumed conversation's traces never collide with an earlier turn's.
    public Guid TurnId { get; init; } = Guid.NewGuid();
    // 0-based provider call within this turn: the other half of a trace's identity.
    public int Iteration { get; set; }
    // Overflow recovery is turn-local: one forced prune and one re-send per
    // turn — a second overflow fails the turn, bounded.
    public bool OverflowRecovered { get; set; }
    public bool AutoPruneBlocked { get; set; }
    // The handoff fallback ran this turn: a second answer ends the turn rather than pruning
    // again, and the handoff is never requested again.
    public bool HandoffResolved { get; set; }
    // Usage rows this turn could not persist (issue #23 B8). The FIRST drop is surfaced
    // as a notice; later ones only increment, so a persistently failing store is visible
    // without spamming the transcript once per provider call.
    public int UsageDrops { get; set; }
    // Failed attempts this turn's CURRENT request has spent, and the total time those waits
    // have taken: the two numbers TurnRetryPolicy bounds. Reset when a response arrives.
    public int RetryAttempts { get; set; }
    public TimeSpan RetrySlept { get; set; }
    // Fragments the CURRENT request streamed. Cleared before each attempt; a non-zero count
    // after a failure means the failed attempt's text reached an observer.
    public int StreamedDeltas { get; set; }
    // This turn's model walk, or null when the agent sends its own single provider. Held on
    // the turn so each entry is attempted at most once and the spent message can name every
    // model this turn tried.
    public ModelWalk? Walk { get; set; }
    // The provider and config the CURRENT attempt sends. Null means the agent's own provider
    // and config: the single-model shape every unwired caller keeps.
    public IModelProvider? AttemptProvider { get; set; }
    public ModelConfig? AttemptConfig { get; set; }
    // The vendor serving the CURRENT attempt, or null when the agent sends its own single
    // provider. It decides which catalog prices the call: a session's list may name a different
    // vendor per entry.
    public string? AttemptVendor { get; set; }
    // The serving model's resolved context window, with the model and vendor it was resolved
    // for: a walk can enter a different entry mid-turn, and the pressure phase reads the
    // window on every iteration.
    public int? ServingWindow { get; set; }
    public string? ServingWindowModel { get; set; }
    public string? ServingWindowVendor { get; set; }
  }

  /// <summary>The turn loop proper (everything <see cref="SendMessage"/> advertises in
  ///     its contract comment): drain, iterate model calls, execute tool calls, and
  ///     manage context pressure, until the model answers without tool calls.</summary>
  private async Task<Result<string>> RunTurnAsync(string text, TurnCallbacks? callbacks,
      IAgentInbox? inbox, IReadOnlyList<MessagePart>? imageParts, string? userMessageId,
      CancellationToken ct)
  {
    // THE HANDOFF AMBIENT IS PER TURN: pushed here and disposed with the turn, so a nested
    // or resumed run cannot inherit a handoff turn's narrowed surface or its spawned id.
    using IDisposable handoffScope = HandoffLedger.Push();
    LastTurnToolCalls = 0;
    ShrankThisTurn = false;
    _shrankThisTurnObserved = false;
    _budgetNudgeShown = false;
    _repeatGuard.Reset();
    _readLedger.Reset();
    TurnState state = new();
    if (_modelWalk is { } source)
    {
      // THE WALK IS BUILT AT TURN START, so a model the user added or dropped between turns
      // is what this turn walks. An empty list is a named failure, reported before any attempt.
      Result<ModelWalk> walk = source.Begin();
      if (!walk.IsSuccess)
      {
        return Result.Failure<string>(walk.Error);
      }

      state.Walk = walk.Value;
    }
    // The request prefix is frozen for the whole turn (issue #267): one system-prompt
    // render and one tool-definition read, reused by every iteration. See _turnPrefix.
    _turnPrefix = new RequestPrefix(_systemPrompt?.Build(), _tools.Definitions);
    _ = DrainInbox(inbox);
    // A turn whose input this conversation already holds is ALREADY DELIVERED: a resent
    // turn after a host loss must leave exactly one copy, and the identity - never the
    // text - is the key, because the same sentence typed twice is two messages.
    if (!Conversation.HoldsUserMessage(userMessageId))
    {
      Conversation.AddUserMessage(text, imageParts, userMessageId);
    }
    Beat();
    Result<string> outcome = await RunIterationsAsync(state, callbacks, inbox, ct).ConfigureAwait(false);
    // A TURN THAT DELIVERS NOTHING ENDS LOUDLY. Every model-facing tool result appends its own
    // lines to the conversation, so an empty terminal success is an answer that says nothing -
    // and a session left in that state waits, visible to nobody, until a human types 'continue'
    // (2026-11-16: two chain sessions sat idle that way).
    return outcome is { IsSuccess: true } && string.IsNullOrWhiteSpace(outcome.Value)
      ? Result.Failure<string>(new DomainError(MaxEmptyAnswersCode,
          "the turn produced no answer: the model's last reply carried no text and no tool call."))
      : outcome;
  }

  /// <summary>The turn's iteration loop, split out so the empty-answer check above owns the
  ///     terminal result rather than every exit having to remember it.</summary>
  /// <param name="state">The turn-local counters.</param>
  /// <param name="callbacks">The turn's observer surface.</param>
  /// <param name="inbox">Steering input, drained at each safe point.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<string>> RunIterationsAsync(TurnState state, TurnCallbacks? callbacks,
      IAgentInbox? inbox, CancellationToken ct)
  {
    // No iteration cap by design: the loop runs until the model answers without
    // tool calls. Termination is the model's job — but cancellation is checked
    // every round, because nothing else in the loop is obliged to observe ct
    // (fakes, cached providers, and instant tools may never see it).
    while (true)
    {
      ct.ThrowIfCancellationRequested();
      Beat();
      _ = DrainInbox(inbox);
      await ManageContextAsync(state, callbacks, ct).ConfigureAwait(false);
      // Snapshot, not view: Conversation.Messages is a live wrapper over the growing
      // list, so handing it out directly would let every consumer of this request
      // (retries, logging, tests) read messages added by later iterations.
      ModelRequest request = new(
          [.. Conversation.Messages], _turnPrefix.Tools, _turnPrefix.SystemPrompt, _sessionId);
      // Stream-activity stamping: every fragment (content or reasoning) proves the
      // provider stream is alive. The stamp rides the option, not the turn callbacks,
      // so children get it without a UI surface. Null option: byte-identical legacy.
      // A transient fault retries the SAME request, so one iteration is one logical provider
      // call however many attempts that takes.
      Result<ModelResponse> result = await SendWithTransientRetryAsync(request, callbacks, state, ct)
          .ConfigureAwait(false);
      if (!result.IsSuccess)
      {
        Result<string>? failure = await HandleProviderFailureAsync(result.Error, state, callbacks, ct)
            .ConfigureAwait(false);
        if (failure is { } failureOutcome)
        {
          return failureOutcome;
        }

        continue; // overflow recovery ran: re-send
      }

      // The usage counts are recorded BEFORE the iteration advances: the safe point is the
      // moment the response exists, so a crash later in the turn still leaves every completed
      // iteration persisted (issue #270). The record reads state.Iteration here; recording
      // usage from ReportUsage instead would number it one ahead, because that runs after the
      // increment inside HandleSuccessAsync.
      await RecordUsageTelemetryAsync(result.Value, state, callbacks).ConfigureAwait(false);
      state.Iteration++;
      callbacks?.OnIterationEnd?.Invoke();

      Result<string>? handled = await HandleSuccessAsync(result.Value, state, callbacks, inbox, ct).ConfigureAwait(false);
      if (handled is { } handledOutcome)
      {
        return handledOutcome;
      }
    }
  }

  /// <summary>The successful-response phase: usage accounting, server-tool surfacing,
  ///     the no-tool-call finish policy, or the tool-call batch execution. Returns the
  ///     turn's terminal Result, or null to continue the loop.</summary>
  private async Task<Result<string>?> HandleSuccessAsync(ModelResponse response, TurnState state,
      TurnCallbacks? callbacks, IAgentInbox? inbox, CancellationToken ct)
  {
    // Snapshot, not view: Conversation.Messages is a live wrapper over the growing
    // list, so handing it out directly would let every consumer of this request
    // (retries, logging, tests) read messages added by later iterations.
    _servingModelId = response.ServedModelId ?? Config.ModelId;
    ReportUsage(new ModelRequest([.. Conversation.Messages], _turnPrefix.Tools,
        _turnPrefix.SystemPrompt, _sessionId), response, callbacks);
    await SurfaceServerToolCallsAsync(response, callbacks, ct).ConfigureAwait(false);
    if (response.ToolCalls.Count == 0)
    {
      return await FinishWithoutToolCallsAsync(response, state, callbacks, inbox, ct)
          .ConfigureAwait(false);
    }

    Conversation.AddAssistantMessage(response.Content ?? "",
        [.. response.ToolCalls.Select(tc => new ToolCall(tc.Id, tc.Name, tc.Arguments))]);
    return await ExecuteToolCallsAsync(response.ToolCalls, callbacks, ct).ConfigureAwait(false)
        ? HandoffCompleted(callbacks)
        : Result.Failure<string>(new DomainError(RepeatGuardStopCode, RuntimeErrors.RepeatGuardStop));
  }

  /// <summary>The per-iteration context-pressure phase: the shrink observation, the
  ///     threshold prune, and the turn-local auto-prune backstop.</summary>
  private async Task ManageContextAsync(TurnState state, TurnCallbacks? callbacks,
      CancellationToken ct)
  {
    if (state.AutoPruneBlocked)
    {
      return;
    }

    bool shrinkObserved = SetShrankIfObserved();
    if (shrinkObserved)
    {
      callbacks?.OnContextShrunk?.Invoke();
    }

    bool pruned = !shrinkObserved
        && await TryHandlePressureAsync(callbacks, state, ct).ConfigureAwait(false);
    // A prune that failed blocks the backstop for the rest of the turn: the
    // conversation did not shrink, so utilization would re-fire every iteration.
    state.AutoPruneBlocked = pruned || shrinkObserved;
  }

  /// <summary>A failed provider call: the caller-stop check, the one-shot overflow
  ///     recovery, or the transcript turn-failure line. Returns the turn's terminal
  ///     Result, or null when the loop may re-send (overflow recovery ran).</summary>
  private async Task<Result<string>?> HandleProviderFailureAsync(DomainError error, TurnState state,
      TurnCallbacks? callbacks, CancellationToken ct)
  {
    // A caller stop that landed DURING the provider call arrives here as a provider
    // failure: the ACL maps every OperationCanceledException to ProviderTimeout and
    // cannot tell a caller stop from a genuine timeout. Our own ct is the authority
    // for who cancelled — take the interruption path (repair + TurnCancelled), never
    // a "[turn failed] ProviderTimeout" line for the user's own stop.
    if (ct.IsCancellationRequested || error.Code is TurnCancelledCode)
    {
      RepairInterruptedToolCalls();
      return Result.Failure<string>(new DomainError(TurnCancelledCode, RuntimeErrors.TurnCancelled));
    }

    // Context-window overflow recovery: the provider ACL's distinct code is the
    // seam — the domain knows nothing about HTTP. One forced prune (the
    // utilization check cannot see the drift that just overflowed) and one
    // re-send of the SAME request; a second overflow fails the turn.
    if (error.Code is ContextWindowExceededCode && !state.OverflowRecovered)
    {
      Result<string>? recovered = await RecoverFromContextOverflowAsync(error, state, callbacks, ct)
          .ConfigureAwait(false);
      if (recovered is null)
      {
        state.OverflowRecovered = true;
        // The monitor's utilization report predates the overflow — re-running the
        // threshold check on it would prune again on stale state. The turn rests
        // the backstop here exactly as a successful threshold prune does.
        state.AutoPruneBlocked = true;
        return null;
      }

      return recovered;
    }

    // The failure becomes part of the transcript: a turn that dies on a provider
    // error must not leave the conversation ending on a bare tool result with no
    // record of why — the model (and any resumed session) reads this line.
    string failure = $"{TurnFailedPrefix}Error [{error.Code}]: {error.Message}";
    Conversation.AddSystemMessage(failure);
    callbacks?.OnSystemMessage?.Invoke(failure);
    return Result.Failure<string>(error);
  }

  /// <summary>The context window of the model that is actually serving this turn: the
  ///     attempt's own model when a walk entered an entry, the configured model otherwise.
  ///     Null (no window source wired and no monitor, or the catalog does not know the model)
  ///     means no pressure decision can be planned against it, and every caller skips.
  ///     <para>THE MONITOR'S WINDOW IS THE FALLBACK, because it is the window the accounting
  ///     was built with and therefore the one utilization was computed against.</para>
  ///     <para>ONE LOOKUP PER MODEL PER TURN, cached on the turn: a lookup walks every
  ///     configured vendor's catalog, and the pressure phase runs on every iteration.</para>
  ///     </summary>
  private async Task<int?> ServingWindowAsync(TurnState state, CancellationToken ct)
  {
    string modelId = state.AttemptConfig?.ModelId ?? Config.ModelId;
    string? vendor = state.AttemptVendor;
    if (state.ServingWindow is { } cached && state.ServingWindowModel == modelId
        && state.ServingWindowVendor == vendor)
    {
      return cached;
    }

    int? window = _windowSource is null
        ? _contextMonitor?.Status.ContextWindow ?? Config.ContextWindow
        : await _windowSource.WindowForAsync(modelId, vendor, ct).ConfigureAwait(false);
    state.ServingWindow = window;
    state.ServingWindowModel = modelId;
    state.ServingWindowVendor = vendor;
    return window;
  }

  /// <summary>Records one provider call's token accounting AND cost as TELEMETRY (issues
  ///     #270, #23), beside the reasoning trace and at the same safe point, under
  ///     <see cref="CancellationToken.None"/> — the usage of a turn about to be cancelled is
  ///     exactly the usage worth keeping.
  ///     <para>A response carrying no usage report records nothing (an absent report is a
  ///     different fact from a zero one), and a persistence fault is SWALLOWED: the
  ///     established best-effort discipline, so the turn never fails because its telemetry
  ///     hiccupped. Nothing here reads back into the request, so the model's next request
  ///     is byte-identical whether or not this ran.</para>
  ///     <para>PRICE IS RESOLVED HERE, at write time, because the catalog keeps no price
  ///     history: a call not priced when it happens is unpriced forever. A null price
  ///     source stamps nulls — the row still records its tokens and cost reads as null
  ///     rather than being fabricated.</para>
  ///     <para>LEGACY SHAPE (B9): with neither a price source nor a workspace id wired,
  ///     the row is written exactly as it was before this change — every member this issue
  ///     added stays null. That is what makes the unwired path byte-identical rather than
  ///     merely equivalent.</para>
  ///     <para>A record the domain REJECTS, or a store that faults, is COUNTED and surfaced
  ///     once per turn (B8): a drop is never silent, but it is also never turn-failing.</para></summary>
  private async Task RecordUsageTelemetryAsync(ModelResponse response, TurnState state, TurnCallbacks? callbacks)
  {
    if (_eventLog is null || response.Usage is not { } usage)
    {
      return;
    }

    try
    {
      Result<AgentUsageRecorded> record = await BuildUsageRecordAsync(response, usage, state).ConfigureAwait(false);
      if (!record.IsSuccess)
      {
        CountUsageDrop(state, callbacks, record.Error.Message);
        return;
      }

      _ = await _eventLog.AppendEventAsync(record.Value, CancellationToken.None).ConfigureAwait(false);
      // The live-spend signal (issue #24) fires only AFTER the row is persisted: a total
      // that counted a call the ledger dropped would disagree with the persisted rollup
      // the next tab open seeds from.
      callbacks?.OnUsageRecorded?.Invoke(record.Value.ToUsageRow());
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // Swallowed deliberately: telemetry is best-effort, never turn-failing. The DROP is
      // still counted and surfaced once per turn, so a persistently failing store is
      // visible instead of silently losing every row.
      CountUsageDrop(state, callbacks, ex.Message);
    }
  }

  /// <summary>Builds the row to persist for one provider call. With NEITHER a price source
  ///     NOR a workspace id wired the record keeps the LEGACY PRICE SHAPE — the positional
  ///     constructor with every price, class, and attribution member null (B9). The two
  ///     MODEL IDS are the deliberate exception (issue #290): they describe the call, not
  ///     the wiring, so an unwired session still records what it asked for and what served
  ///     it — otherwise it could never say which model ran. Otherwise the row carries its
  ///     class, provider, workspace, and the three prices resolved at write time.
  ///     <para>PRICING FOLLOWS THE SERVED ID when the provider named one: a router's call
  ///     priced from the requested id is priced from a table belonging to a model that did
  ///     not run.</para>
  ///     <para>Construction is strictly validated (B10): a record the domain cannot
  ///     honestly write is a named failure the caller counts as a drop.</para></summary>
  private async Task<Result<AgentUsageRecorded>> BuildUsageRecordAsync(ModelResponse response,
      TokenUsage usage, TurnState state)
  {
    DateTimeOffset at = DateTimeOffset.UtcNow;
    // Timing and the serving provider describe the CALL, not the wiring (issue #292), so
    // they are stamped on the legacy shape too — the same exception the model ids already
    // take. An unwired session still learns how long its calls took.
    UsageTiming timing = UsageTiming.From(response);
    return _usagePrices is null && _workspaceId is null
        ? Result.Success(new AgentUsageRecorded(Id, at, state.TurnId, state.Iteration,
            usage.InputTokens, usage.OutputTokens, usage.CachedInputTokens, usage.ReasoningTokens,
            // The pricing basis is stamped here too, so an unwired row still groups under the
            // model that served it rather than under the null bucket (issue #290).
            ModelId: response.ServedModelId ?? Config.ModelId,
            RequestedModelId: Config.ModelId, ServedModelId: response.ServedModelId,
            DurationMs: timing.DurationMs, FirstTokenMs: timing.FirstTokenMs,
            ServedProvider: response.ServedProvider, ReportedCost: usage.ReportedCost, ExpectsReportedCost: true,
            ServedServiceTier: response.ServedServiceTier))
        : AgentUsageRecorded.Create(Id, at, state.TurnId, state.Iteration, usage,
            new UsageAttribution(UsageCallClass.MainLoop, _workspaceId, Config.PricingProvider,
                await ResolvePricesAsync(response, usage, state.AttemptVendor).ConfigureAwait(false),
                Config.ModelId, response.ServedModelId, timing, response.ServedProvider, response.ServedServiceTier));
  }

  /// <summary>The three prices to stamp on this call's row: the catalog's current prices
  ///     for the serving model, or <see cref="UsagePrices.Unknown"/> when no price source is
  ///     wired (legacy) or the catalog cannot answer. Never a guess, never a zero.
  ///     <para>The catalog lookup is the only await in the recording path that can be slow,
  ///     and it is memoized per (model, provider) for the process lifetime, so the steady
  ///     state is a dictionary read.</para></summary>
  private async Task<UsagePrices> ResolvePricesAsync(ModelResponse response, TokenUsage usage,
      string? vendorId) =>
      _usagePrices is null
          ? UsagePrices.Unknown
          : await _usagePrices.PricesForAsync(PricingModelId(response), usage.InputTokens,
              vendorId, CancellationToken.None).ConfigureAwait(false);

  /// <summary>The model whose price table applies to this response (issue #290): the SERVED
  ///     model when the provider named one, the requested model only as the fallback. Pricing
  ///     a router's call from the requested id prices a model that did not run — the wrong
  ///     table, confidently applied.</summary>
  private string PricingModelId(ModelResponse response) => response.ServedModelId ?? Config.ModelId;

  /// <summary>Counts a dropped usage row and surfaces the fact ONCE per turn (B8): the
  ///     first drop of a turn emits a notice, later drops only increment the counter. The
  ///     notice goes to the display channel, never into the conversation — a telemetry
  ///     hiccup must not change a single request byte.</summary>
  private static void CountUsageDrop(TurnState state, TurnCallbacks? callbacks, string reason)
  {
    state.UsageDrops++;
    if (state.UsageDrops == 1)
    {
      callbacks?.OnSystemMessage?.Invoke(
          $"[usage ledger] a usage row could not be recorded ({reason}); further drops this turn are counted but not reported.");
    }
  }

  /// <summary>Beats the wired heartbeat at a loop safe point, or no-op when none is
  ///     wired (legacy wiring beats nothing: byte-identical behavior).</summary>
  /// <summary>Consumes the mid-turn shrink observation: reads whether a tool
  ///     result carried the sentinel and propagates it to the public property.</summary>
  private bool SetShrankIfObserved()
  {
    if (_shrankThisTurnObserved)
    {
      ShrankThisTurn = true;
    }

    return _shrankThisTurnObserved;
  }

  private void Beat()
  {
    _heartbeat?.Beat(Id);
    _events?.Publish(new AgentProgressEvent(Id, DateTimeOffset.UtcNow, AgentPhase.ModelCall, "iteration"));
  }

  /// <summary>Publishes a progress event to the wired event stream, or no-op when none
  ///     is wired. Labels are short phase tags, never content (D5).</summary>
  private void PublishProgress(AgentPhase phase, string label)
      => _events?.Publish(new AgentProgressEvent(Id, DateTimeOffset.UtcNow, phase, label));

  /// <summary>Pressure phase of an iteration: derives the pressure policy from the SERVING
  ///     model's resolved context window (per iteration, so a mid-session window change or a
  ///     backup model re-derives automatically) and acts on the utilization report. At or
  ///     above the policy's soft level (and below its ceiling) the ONE-TIME soft reminder is
  ///     appended — a System message naming the pressure, the context_edit tool, and the
  ///     ceiling; it never repeats until the pressure cycle resets. At the ceiling the turn is
  ///     told to hand the work to a successor, once, and the phase reports itself spent so the
  ///     instruction is never repeated on a later iteration. The deterministic prune is the
  ///     FALLBACK from that instruction (<see cref="PruneInsteadOfEndingAsync"/>) and the
  ///     recovery from a provider overflow. A window that does not resolve does nothing at
  ///     all: neither a reminder nor a handoff can be planned against one.</summary>
  private async Task<bool> TryHandlePressureAsync(TurnCallbacks? callbacks, TurnState state,
      CancellationToken ct)
  {
    if (_contextMonitor is not { } monitor)
    {
      return false;
    }

    // Null utilization (nothing reported yet) fires neither reminder nor prune —
    // lifted >= semantics: the original guard read utilization >= threshold, under
    // which null fell through.
    if (monitor.Status.UtilizationPercent is not { } utilization)
    {
      return false;
    }

    // Inflation guard FIRST: a provider-reported input-token count far beyond what the
    // conversation itself could hold is server-tool accounting, not context. It fires
    // NEITHER the reminder NOR the prune — running the prune on it fails spuriously
    // (PruneImpossible on a tiny conversation); skipping quietly is correct — the next
    // honest report prunes.
    if (UsageInflated(monitor))
    {
      return false;
    }

    // The policy and the prune both read the SERVING model's window: a model walk can
    // serve an attempt on a backup whose window differs from the configured model's.
    if (await ServingWindowAsync(state, ct).ConfigureAwait(false) is not { } window)
    {
      return false;
    }

    ContextPressurePolicy policy = ContextPressurePolicy.For(window);
    if (utilization < policy.SoftReminderPercent)
    {
      return false;
    }

    ShowSoftReminderIfPressured(policy, utilization, callbacks);
    if (utilization < policy.CeilingPercent)
    {
      return false;
    }

    RequestHandoffIfNeeded(callbacks, state);
    return true;
  }

  /// <summary>The ONE-TIME handoff request at the policy's ceiling: appends
  ///     <see cref="HandoffInstruction.Text"/> and marks the turn, which narrows the capability
  ///     surface to agent.launch and refuses Shell. The ledger's own flag is the guard, so the
  ///     model is never re-instructed after every provider call, and a turn whose fallback
  ///     prune already ran is never re-instructed at all.</summary>
  private void RequestHandoffIfNeeded(TurnCallbacks? callbacks, TurnState state)
  {
    if (state.HandoffResolved || HandoffLedger.Current is not { IsHandoffTurn: false } ledger)
    {
      return;
    }

    ledger.RequestHandoff();
    InjectSystemLine(HandoffInstruction.Text, callbacks);
  }

  /// <summary>Inflation guard: a provider-reported input-token count far beyond what
  ///     the conversation itself could hold is server-tool accounting, not context. It
  ///     fires NEITHER the reminder NOR the prune — running the prune on it fails
  ///     spuriously (PruneImpossible on a tiny conversation); skipping quietly is
  ///     correct — the next honest report prunes.</summary>
  private bool UsageInflated(IContextMonitor monitor)
  {
    long estimateChars = _turnPrefix.SystemPrompt?.Length ?? 0;
    foreach (Message message in Conversation.Messages)
    {
      estimateChars += message.Content.Length;
      if (message.ToolCalls is { Count: > 0 } calls)
      {
        estimateChars += calls.Sum(call => call.Arguments.Length + call.Name.Length);
      }
    }

    long estimateTokens = estimateChars / ContextEvictionPolicy.CharsPerTokenEstimate;
    return monitor.Status.LastInputTokens is { } reported
        && reported > (long)(estimateTokens * MaxTrustedUsageOverEstimate);
  }

  /// <summary>The ONE-TIME soft reminder at or above the policy's soft level (and
  ///     below its ceiling): a System message naming the pressure, the context_edit
  ///     tool, and the ceiling; it never repeats until the pressure cycle resets.</summary>
  public static string SoftReminderText(double utilization, double ceilingPercent)
      => $"{SoftReminderPrefix} {utilization:0}% full — trim tool results you no longer need with "
          + $"Tools.context_edit inside exec (action List, then action Trim); at "
          + $"{ceilingPercent:0}% the harness hands this work to a new agent.]";

  private void ShowSoftReminderIfPressured(ContextPressurePolicy policy, double utilization,
      TurnCallbacks? callbacks)
  {
    if (utilization < policy.SoftReminderPercent || utilization >= policy.CeilingPercent || _softReminderShown)
    {
      return;
    }

    _softReminderShown = true;
    string reminder = SoftReminderText(utilization, policy.CeilingPercent);
    Conversation.AddSystemMessage(reminder);
    callbacks?.OnSystemMessage?.Invoke(reminder);
  }

  /// <summary>The observer surface every successful prune fires — identical for the
  ///     threshold backstop and the forced overflow recovery: one System line stating what
  ///     the rewrite removed, the OnPruned callback, and the re-fired context snapshot. The
  ///     line is what tells the model the middle of its conversation is gone; without it the
  ///     next request carries a history the model has no record of losing.</summary>
  private void NotifyPruned(TurnCallbacks? callbacks, PruneOutcome outcome)
  {
    AnnouncePrune(outcome, callbacks);
    callbacks?.OnPruned?.Invoke(outcome);
    ReportUsageFromMonitor(callbacks);
  }

  /// <summary>Appends the one System line a successful prune states, and reports it to the
  ///     turn's observers. A rewrite that changed nothing states nothing.</summary>
  private void AnnouncePrune(PruneOutcome outcome, TurnCallbacks? callbacks)
  {
    if (!outcome.Changed)
    {
      return;
    }

    string line = PruneNoticeText(outcome);
    Conversation.AddSystemMessage(line);
    callbacks?.OnSystemMessage?.Invoke(line);
  }

  /// <summary>The prune line: how many messages the middle of the conversation lost, and
  ///     that the work continues from what remains.</summary>
  public static string PruneNoticeText(PruneOutcome outcome)
  {
    ArgumentNullException.ThrowIfNull(outcome);
    string middle = outcome.MessagesEvicted > 0
        ? $"the middle of the conversation was pruned: {outcome.MessagesEvicted} older message(s) "
            + $"removed, {outcome.MessagesKept} kept"
        : "the middle of the conversation was pruned: oversized older tool results were replaced "
            + "by their relocation markers";
    return $"{PruneNoticePrefix} {middle}. The work continues from what remains.]";
  }

  /// <summary>Forced prune after a ContextWindowExceeded provider failure, bypassing the
  ///     utilization threshold: the threshold reads the LAST request's usage report — a
  ///     snapshot that cannot see the tool-result drift that just overflowed the window. The
  ///     eviction plan is built from the current messages directly, against the serving
  ///     model's context window, through the same <see cref="ContextPruner"/> the ceiling
  ///     backstop uses. Null means recovery ran and the caller may re-send the SAME request
  ///     once; a non-null result is the turn's terminal failure — the prune error is the
  ///     actionable cause, so it surfaces in both the returned Result and the transcript's
  ///     turn-failure line.</summary>
  private async Task<Result<string>?> RecoverFromContextOverflowAsync(DomainError overflowError,
      TurnState state, TurnCallbacks? callbacks, CancellationToken ct)
  {
    // A serving model whose window is not resolved cannot plan a prune: re-sending would
    // fail identically, so the turn ends on the overflow itself.
    if (await ServingWindowAsync(state, ct).ConfigureAwait(false) is not { } window)
    {
      string line = $"{TurnFailedPrefix}Error [{PruneUnavailableCode}]: the serving model has no resolved context window; cannot recover from a context-window overflow. (underlying: Error [{overflowError.Code}]: {overflowError.Message})";
      Conversation.AddSystemMessage(line);
      callbacks?.OnSystemMessage?.Invoke(line);
      return Result.Failure<string>(new DomainError(PruneUnavailableCode, overflowError.Message));
    }

    Beat();
    PublishProgress(AgentPhase.ModelCall, "overflow-recovery");
    Result<PruneOutcome> pruned = ContextPruner.Apply(Conversation, window,
        ContextPressurePolicy.For(window).TargetPercent);
    if (!pruned.IsSuccess)
    {
      string line = $"{TurnFailedPrefix}Error [{pruned.Error.Code}]: {pruned.Error.Message} (underlying: Error [{overflowError.Code}]: {overflowError.Message})";
      Conversation.AddSystemMessage(line);
      callbacks?.OnSystemMessage?.Invoke(line);
      return Result.Failure<string>(pruned.Error);
    }

    // Same observer surface as the threshold backstop.
    _readLedger.Reset();  // history was replaced: nothing held before is held now
    _softReminderShown = false;  // a successful prune starts a new pressure cycle
    NotifyPruned(callbacks, pruned.Value);
    return null;
  }

  /// <summary>Final-response policy for an iteration whose answer carries no tool calls.
  ///     A length-truncated answer is not final: the partial message stays in history,
  ///     the model is nudged to continue (bounded — a pathological model cannot spin
  ///     forever; leniency with a visible cap, never a silent retry), and null is
  ///     returned so the loop continues. A complete answer is appended and returned.
  ///     <para>THE MID-STREAM SAFE POINT (issue #253 B2): the answer is appended FIRST, so
  ///     the assistant message precedes anything drained after it — then the inbox is
  ///     drained once more, and a message that arrived while the model was streaming
  ///     continues the turn instead of being deferred. Before this, a pure-text turn had
  ///     exactly one iteration, so a steer typed during it waited for a later turn that a
  ///     conversation ending here would never open. The drain is AFTER the assistant
  ///     message on purpose: draining before it would put the user's message ahead of the
  ///     answer the model already produced, rewriting the exchange out of order.</para></summary>
  private async Task<Result<string>?> FinishWithoutToolCallsAsync(ModelResponse response,
      TurnState state, TurnCallbacks? callbacks, IAgentInbox? inbox, CancellationToken ct)
  {
    string content = response.Content ?? "";
    // AN EMPTY ANSWER IS NOT A FINISHED TURN (2026-11-16). With no text and no tool call the
    // loop has nothing to act on, so returning here leaves the session idle until a human types
    // 'continue' - the silent stop this nudge exists to remove. It shares the truncated
    // answer's budget because it is the same fact: the provider gave nothing to act on.
    if (response.FinishReason is not FinishReason.Length)
    {
      if (string.IsNullOrWhiteSpace(content))
      {
        return ContinueAfterEmptyAnswer(state, callbacks);
      }

      // AN ANSWER DURING A HANDOFF TURN IS NOT THE END OF THE WORK: the model was told to hand
      // the work to a successor and answered instead, so the harness prunes the middle of the
      // conversation and the turn continues here. The answer is appended first, so the
      // transcript keeps what the model said before the prune moved the history under it.
      // The fallback runs ONCE per turn (state.HandoffResolved): a second answer ends the turn,
      // which is what stops a model that keeps answering from pruning forever.
      return HandoffLedger.Current is { IsHandoffTurn: true, Launched: null } && !state.HandoffResolved
          ? await PruneInsteadOfEndingAsync(content, state, callbacks, ct).ConfigureAwait(false)
          : CompleteAnswer(content, inbox);
    }

    if (state.Continuations >= _maxAutoContinuations)
    {
      return Result.Failure<string>(new DomainError("MaxOutputContinuations",
          $"Output limit reached {_maxAutoContinuations + 1} times without a complete answer."));
    }

    state.Continuations++;
    Conversation.AddAssistantMessage(content);
    // An empty truncated response gets the empty-specific nudge: 'continue exactly
    // where you stopped' is meaningless when nothing surfaced, and it invites a
    // full re-derivation — the multi-minute empty-stall shape.
    string continuationPrompt = string.IsNullOrWhiteSpace(content)
        ? EmptyContinuationPrompt
        : ContinuationPrompt;
    Conversation.AddSystemMessage(continuationPrompt);
    callbacks?.OnSystemMessage?.Invoke(continuationPrompt);
    return null;
  }

  /// <summary>The remedy for a content-free answer: one bounded nudge, then a loud failure. The
  ///     empty reply is dropped from the transcript (it carries nothing) and the nudge says what
  ///     to do instead, so the model is never paid for re-reading its own silence.</summary>
  /// <param name="state">The turn-local counters, which own the budget.</param>
  /// <param name="callbacks">The turn's observer surface.</param>
  private Result<string>? ContinueAfterEmptyAnswer(TurnState state, TurnCallbacks? callbacks)
  {
    if (state.EmptyAnswers >= _maxEmptyAnswers)
    {
      return Result.Failure<string>(new DomainError(MaxEmptyAnswersCode,
          $"the model produced {_maxEmptyAnswers + 1} replies in a row with no text and no tool call."));
    }

    state.EmptyAnswers++;
    Conversation.AddAssistantMessage(EmptyAnswerDrop);
    Conversation.AddSystemMessage(EmptyAnswerNudge);
    callbacks?.OnSystemMessage?.Invoke(EmptyAnswerNudge);
    return null;
  }

  /// <summary>The handoff fallback: the model answered without launching, so the middle of
  ///     the conversation is pruned and the turn continues instead of ending. The answer is
  ///     appended first (it is what the model said, and the prune must not move history out
  ///     from under a message the model has already produced), then the deterministic prune
  ///     runs against the serving model's window and states one System line. A prune that
  ///     cannot run states why and the turn still continues: an answer is never the end of a
  ///     handoff turn, and the handoff is not requested again in it.
  ///     <para>THE FLAG IS SET BEFORE THE PRUNE, so a prune that cannot run cannot re-fire the
  ///     instruction on the next iteration.</para></summary>
  private async Task<Result<string>?> PruneInsteadOfEndingAsync(string content, TurnState state,
      TurnCallbacks? callbacks, CancellationToken ct)
  {
    state.HandoffResolved = true;
    Conversation.AddAssistantMessage(content);
    if (await ServingWindowAsync(state, ct).ConfigureAwait(false) is not { } window)
    {
      InjectSystemLine(HandoffPruneUnavailableText, callbacks);
      return null;
    }

    Result<PruneOutcome> pruned = ContextPruner.Apply(Conversation, window,
        ContextPressurePolicy.For(window).TargetPercent);
    if (pruned.IsSuccess)
    {
      _readLedger.Reset();
      _softReminderShown = false;
      NotifyPruned(callbacks, pruned.Value);
    }
    else
    {
      InjectSystemLine($"[Context prune failed: {pruned.Error.Code} {pruned.Error.Message}; continuing without pruning.]", callbacks);
    }

    return null;
  }

  /// <summary>The line a handoff turn's fallback prune states when the serving model's window
  ///     does not resolve: nothing could be planned, and the turn continues on the history it
  ///     already holds.</summary>
  public const string HandoffPruneUnavailableText =
      "[context: the middle of the conversation could not be pruned - the serving model has no"
      + " resolved context window. The work continues on the history already held.]";

  /// <summary>Ends the turn after a tool batch in which a launch completed the handoff:
  ///     the successor is started and the transcript states so in one line. Null (no launch
  ///     this turn) leaves the loop running exactly as before.</summary>
  private Result<string>? HandoffCompleted(TurnCallbacks? callbacks)
  {
    if (HandoffLedger.Current is not { IsHandoffTurn: true, Launched: { } launched })
    {
      return null;
    }

    InjectSystemLine(HandoffLaunchedText, callbacks);
    return Result.Success($"context handoff: the work continues in a new agent ({launched}).");
  }

  /// <summary>The System line a completed handoff appends: the successor exists and the work
  ///     continues in it.</summary>
  public const string HandoffLaunchedText = "[context handoff: the work continues in a new agent.]";

  /// <summary>Lands a COMPLETE answer: the assistant message first, then the mid-stream
  ///     safe point. Null continues the turn (a steer arrived); otherwise the answer is the
  ///     turn's terminal result.</summary>
  private Result<string>? CompleteAnswer(string content, IAgentInbox? inbox)
  {
    Conversation.AddAssistantMessage(content);
    return SteerArrivedMidStream(inbox) ? null : Result.Success(content);
  }

  /// <summary>THE MID-STREAM SAFE POINT (issue #253 B2): drains the inbox once, after the
  ///     final answer is in history, and reports whether a steering message arrived while
  ///     the model was streaming. True means the turn must continue - the model has not
  ///     seen the user's message yet, and ending here would defer it to a later turn that
  ///     a pure-text exchange never opens.
  ///     <para>The safe-point rule is unchanged and unbroken: this runs only where the
  ///     conversation holds a complete assistant message and no unanswered tool calls, so
  ///     the drained User message can never land between a tool call and its result.</para></summary>
  private bool SteerArrivedMidStream(IAgentInbox? inbox) => DrainInbox(inbox) > 0;

  /// <summary>Re-fires the context snapshot after a prune shrank the conversation:
  ///     utilization dropped, so the next threshold decision reads fresh state.</summary>
  private void ReportUsageFromMonitor(TurnCallbacks? callbacks)
  {
    if (_contextMonitor is { } monitor)
    {
      callbacks?.OnContextUpdate?.Invoke(new ContextSnapshot(monitor.Status, monitor.Breakdown));
    }
  }

  /// <summary>Forwards the provider-scored usage of a completed call to the context
  ///     monitor together with the request's composition (character sizes of its three
  ///     cost buckets). Monitor absent (legacy wiring) or usage unreported → no-op: the
  ///     loop's decisions never read usage directly, only the monitor's status.</summary>
  private void ReportUsage(ModelRequest request, ModelResponse response, TurnCallbacks? callbacks)
  {
    if (_contextMonitor is null || response.Usage is not { } usage)
    {
      return;
    }

    int systemPromptChars = request.SystemPrompt?.Length ?? 0;
    long toolChars = request.Tools is null ? 0 : request.Tools.Sum(ToolDefinitionChars);
    _contextMonitor.OnRequestUsage(usage,
        new ContextComposition(systemPromptChars, MessageChars(request.Messages), toolChars));
    callbacks?.OnContextUpdate?.Invoke(new ContextSnapshot(_contextMonitor.Status, _contextMonitor.Breakdown));
  }

  /// <summary>The message bucket of the UI character breakdown: the size of the request the
  ///     model is reading, so an image's payload counts only when that request carries it.
  ///     <para>WHAT IT COUNTS AFTER THE RESEND RULE (step 6): an inline image's base64 length when
  ///     <see cref="ImageResendPlan"/> says the current turn produced it, and NOTHING for an image
  ///     from an earlier turn or for a stored reference. Both of those reach the provider as a
  ///     short marker, so counting their payloads here would report megabytes the request does not
  ///     send - the same fiction the marker rule exists to remove, one bucket over.</para></summary>
  private static long MessageChars(IReadOnlyList<Message> messages)
  {
    long messageChars = 0;
    ImageResendPlan plan = ImageResendPlan.For(messages);
    for (int i = 0; i < messages.Count; i++)
    {
      Message message = messages[i];
      messageChars += message.Content.Length;
      if (message.ToolCalls is { Count: > 0 } calls)
      {
        messageChars += calls.Sum(call => call.Arguments.Length + call.Name.Length);
      }

      // Image base64 lengths join the message bucket of the UI character breakdown
      // only. Provider-scored token usage remains the sole decision input; the wire
      // serializes images through provider-specific parts, not this estimate. The bucket
      // sizes the bytes the REQUEST carries: a STORED reference holds only a path, and an
      // inline image the current turn did not produce is withheld from the request, so
      // neither adds its payload here. Both are still in memory in the transcript - this
      // number was never a memory reading.
      if (message.Parts is { Count: > 0 } parts)
      {
        foreach (MessagePart part in parts)
        {
          if (part is MessagePart.ImagePart image && plan.Sends(image, i))
          {
            messageChars += image.Base64Data.Length;
          }
        }
      }
    }

    return messageChars;
  }

  /// <summary>Advertised-contract size of one tool definition, in characters. A named
  ///     method rather than lambdas: implicit lambda parameter types here force the
  ///     compiler into 100+ bindings per call site (CS9236) while the explicit-typed
  ///     form trips the simplify-lambda style rule (IDE0350) — loops satisfy both.</summary>
  private static long ToolDefinitionChars(ToolDefinition tool)
  {
    long length = tool.Name.Length + tool.Description.Length;
    foreach (ToolParameter parameter in tool.Parameters)
    {
      length += parameter.Name.Length + parameter.Description.Length;
    }

    foreach (string required in tool.RequiredParameters)
    {
      length += required.Length;
    }

    return length;
  }

  /// <summary>Runs each requested tool call in order, appending its result to the
  ///     conversation and reporting the call and its summary to the observers.
  ///     Returns false when the repeat guard ended the turn (the call after a critical
  ///     error): the remaining calls of the batch get the synthetic
  ///     <see cref="InterruptedToolResult"/>, the final system line names why, and the
  ///     caller must stop the turn. The guard's Observe never sees the synthetic
  ///     results — they cannot extend or reset the streaks.</summary>
  private async Task<bool> ExecuteToolCallsAsync(IReadOnlyList<ToolCallRequest> calls,
      TurnCallbacks? callbacks, CancellationToken ct)
  {
    for (int i = 0; i < calls.Count; i++)
    {
      ToolCallRequest call = calls[i];
      LastTurnToolCalls++;
      callbacks?.OnToolCall?.Invoke(call.Name, call.Arguments, i + 1, calls.Count);
      GuardOutcome outcome = await RunOneCallAsync(call, ResolveTool(call.Name), callbacks, ct)
          .ConfigureAwait(false);
      if (outcome.EndTurn)
      {
        // The call after a critical error: the turn ends here. Remaining calls of the
        // batch get the synthetic interrupted result (protocol repair — the guard
        // never observes them, so they cannot extend or reset the streaks), a final
        // system line names why, and the caller fails the turn with RepeatGuardStop.
        EndBatchWithInterrupted(calls, i, callbacks);
        return false;
      }
    }

    return true;
  }

  /// <summary>One call's execution phase: execute, record the result, observe the
  ///     repeat guard, and report to the observers.</summary>
  private async Task<GuardOutcome> RunOneCallAsync(ToolCallRequest call, ITool? tool,
      TurnCallbacks? callbacks, CancellationToken ct)
  {
    ToolResult toolResult = ToolResultBudget.Apply(
        await ExecuteOneToolAsync(call, tool, ct).ConfigureAwait(false));
    Conversation.AddToolResult(call.Id, toolResult.Content, ToParts(toolResult.Images));
    ObserveShrinkSentinel(toolResult);

    // Call-identity normalization (issue #124): a tool declaring a semantic identity
    // (exec's program body) keys the guard on it; envelope fields the model free-varies
    // (title, timeoutSeconds) reset nothing. Non-declaring tools keep raw arguments.
    // The guard itself prepends the tool name to whatever key it receives. The tool
    // resolved above is reused — a second Find would make a granting registry audit
    // the same denial twice.
    string guardKey = tool is IToolCallIdentifiable identifiable
        && identifiable.CallIdentity(call.Arguments) is { } identity
            ? identity
            : call.Arguments;
    GuardOutcome outcome = _repeatGuard.Observe(call.Name, guardKey, toolResult.IsError, toolResult.Content);
    if (outcome.NudgeLine is { } guardLine)
    {
      InjectSystemLine(guardLine, callbacks);
    }

    if (BudgetNudgeLine(toolResult) is { } budgetLine)
    {
      InjectSystemLine(budgetLine, callbacks);
    }

    _heartbeat?.Beat(Id);
    PublishProgress(AgentPhase.Draining, "tool-result");
    string summary = SummarizeToolResult(toolResult);
    callbacks?.OnToolResult?.Invoke(call.Name, summary, toolResult.Content, toolResult.IsError,
        toolResult.Title is null ? null : toolResult);
    return outcome;
  }

  /// <summary>Appends one loop-voice System line to the conversation and reports it to
  ///     the host, so the transcript records what the model was told.</summary>
  private void InjectSystemLine(string line, TurnCallbacks? callbacks)
  {
    Conversation.AddSystemMessage(line);
    callbacks?.OnSystemMessage?.Invoke(line);
  }

  /// <summary>The over-provisioned nudge, or null when it must stay quiet. It speaks
  ///     only when a run finished inside a tenth of the budget it asked for, and only once
  ///     per turn: the elapsed line already states the numbers on every result, so this
  ///     line exists to say what they mean, not to repeat them.</summary>
  private string? BudgetNudgeLine(ToolResult toolResult)
  {
    if (_budgetNudgeShown || toolResult.Cost is not { IsOverProvisioned: true } cost)
    {
      return null;
    }

    _budgetNudgeShown = true;
    return OverProvisionedPrefix + "that run finished in " +
        cost.Elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) +
        "s of the " +
        cost.Budget.TotalSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture) +
        "s budget you set. Size the budget to the work you expect, and prefer the narrowest " +
        "command that answers the question over the whole-project or whole-suite equivalent.";
  }

  /// <summary>A context-shrinking tool result resets the pressure cycle and the
  ///     read ledger: history was replaced, so nothing held before is held now.</summary>
  private void ObserveShrinkSentinel(ToolResult toolResult)
  {
    if (!toolResult.Content.Contains(ContextShrinkSentinel, StringComparison.Ordinal))
    {
      return;
    }

    _shrankThisTurnObserved = true;
    _softReminderShown = false;  // a context shrink starts a new pressure cycle
    _readLedger.Reset();  // history was replaced: nothing held before is held now
  }

  /// <summary>Resolves the call's tool, binding the read ledger to ledger-bound tools
  ///     that carry none yet.</summary>
  private ITool? ResolveTool(string name)
  {
    ITool? tool = _tools.Find(name);
    if (tool is ILedgerBoundTool ledgerTool && !ledgerTool.HasLedger)
    {
      tool = ledgerTool.WithLedger(_readLedger);
    }

    return tool;
  }

  /// <summary>The unknown-tool refusal, naming the route to a tool that exists only
  ///     inside exec. A bare 'Unknown tool: read' costs a turn and teaches nothing: the
  ///     action is real, it is simply not a top-level tool, and the message says so.
  ///     </summary>
  private static string UnknownToolMessage(string name) => IsExecAction(name)
    ? $"Error [UnknownTool]: '{name}' is not a top-level tool; it is an exec action - call it as Tools.{name}(...) inside an exec program."
    : $"Error [UnknownTool]: Unknown tool: {name}.";

  /// <summary>True for a name the exec surface binds (read, write, edit, web_fetch, ...):
  ///     the caller reached for an action as though it were a top-level tool.</summary>
  private static bool IsExecAction(string name) => ExecActionNames.Contains(name);

  // The exec surface's action names: reaching for one as a top-level tool is the
  // mistake the message corrects.
  private static readonly HashSet<string> ExecActionNames =
  [
    "read", "write", "edit", "find_files", "web_fetch", "mcp", "lsp", "docx", "pdf", "pptx",
    "compose_image", "db_schema", "db_query", "sqlite_query", "skill_view", "skill_list", "skill_search",
    "skill_lint", "skill_registry", "skill_invoke", "experiment", "context_edit", "git_status",
    "working_diff", "git_commit", "worktree", "command_output", "openrouter_management", "cycle_check",
    "state", "plan", "chain", "telemetry", "computer", "agent",
  ];

  /// <summary>Executes one resolved tool call (or renders the unknown-tool refusal):
  ///     a registry that owns the grant policy explains the refusal in its own words
  ///     (R1.3: GrantViolation, distinguishable from typo); a plain registry renders
  ///     the standard UnknownTool line.</summary>
  private async Task<ToolResult> ExecuteOneToolAsync(ToolCallRequest call, ITool? tool, CancellationToken ct)
  {
    PublishProgress(AgentPhase.ToolExec, "tool:" + call.Name);
    _heartbeat?.Beat(Id);
    if (tool is null)
    {
      return new ToolResult((_tools as FilteredToolRegistry)?.ExplainsRefusal(call.Name)
          ?? UnknownToolMessage(call.Name), true);
    }

    // The serving model is ambient for the call and restored after it, so a tool that
    // attributes its work sees this turn's model and no other flow does.
    string? previous = AmbientServingModel.Current;
    AmbientServingModel.Current = _servingModelId;
    try
    {
      return await tool.ExecuteAsync(new RawToolInput(call.Name, call.Arguments), ct).ConfigureAwait(false);
    }
    finally
    {
      AmbientServingModel.Current = previous;
    }
  }

  /// <summary>The calls after the guard's stop get the synthetic interrupted result
  ///     (protocol repair — the guard never observes them, so they cannot extend or
  ///     reset the streaks), then a final system line names why.</summary>
  private void EndBatchWithInterrupted(IReadOnlyList<ToolCallRequest> calls, int stoppedAt, TurnCallbacks? callbacks)
  {
    for (int j = stoppedAt + 1; j < calls.Count; j++)
    {
      Conversation.AddToolResult(calls[j].Id, InterruptedToolResult);
    }

    string stopLine = RepeatGuardStopLine;
    Conversation.AddSystemMessage(stopLine);
    callbacks?.OnSystemMessage?.Invoke(stopLine);
  }


  /// <summary>Converts a tool result's images into conversation message parts; null
  ///     or empty stays null so text-only results keep the legacy message shape.</summary>
  private static IReadOnlyList<MessagePart>? ToParts(IReadOnlyList<ToolResultImage>? images)
      => images is { Count: > 0 }
          ? [.. images.Select(i => new MessagePart.ImagePart(i.MediaType, i.Base64Data))]
          : null;

  /// <summary>Surfaces the response's server-side tool calls as System lines — one per
  ///     call, verbatim contract "[&lt;tool&gt;] &lt;detail&gt;" (detail omitted when the wire
  ///     carried none), each result URL on its own line beneath (the wire's
  ///     action.sources). Server calls execute inside the provider's response and never
  ///     enter the message history; without this the user's transcript shows nothing.
  ///     The lines also land in the conversation so a resumed session sees them.
  ///     <para>An image-generation call's artifact is PERSISTED first: the bytes go to the
  ///     session's scratch store, the surfaced line NAMES the absolute path, and the image
  ///     rides the tool-result callback so the Desktop renders it. The path is what lets the
  ///     model pull the artifact on a later turn with read_image, and what lets a model that
  ///     wants it kept copy it into the workspace. A store failure is a TYPED error on the
  ///     line — the user must learn the artifact could not be saved, never see a silent
  ///     skip.</para></summary>
  private async Task SurfaceServerToolCallsAsync(ModelResponse response, TurnCallbacks? callbacks,
      CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(response);
    foreach (ServerToolCall call in response.ServerToolCalls)
    {
      if (call.Image is { } image)
      {
        await SurfaceImageAsync(call, image, callbacks, ct).ConfigureAwait(false);
        continue;
      }

      string line = RenderServerToolCall(call);
      Conversation.AddSystemMessage(line);
      callbacks?.OnSystemMessage?.Invoke(line);
    }
  }

  /// <summary>Persists one produced image and surfaces its line. The ABSOLUTE path is the
  ///     image's identity in the transcript: the model reaches the bytes with read_image on a
  ///     later turn, and a model that wants the image kept copies it into the workspace. The
  ///     bytes also ride the tool-result callback so the transcript renders the picture. A
  ///     failed save renders the typed error on the same line, so the transcript records WHY
  ///     the image is missing.</summary>
  private async Task SurfaceImageAsync(ServerToolCall call, ServerToolCallImage image,
      TurnCallbacks? callbacks, CancellationToken ct)
  {
    if (_images is null)
    {
      string bare = RenderServerToolCall(call);
      Conversation.AddSystemMessage(bare);
      callbacks?.OnSystemMessage?.Invoke(bare);
      return;
    }

    Result<StoredImage> saved = await _images
        .PersistBase64Async(image.MediaType, image.Base64Data, ct).ConfigureAwait(false);
    string line = saved.IsSuccess
        ? $"[{call.Tool}] {saved.Value.Path}"
        : $"[{call.Tool}] Error [{saved.Error.Code}]: {saved.Error.Message}";
    Conversation.AddSystemMessage(line);
    callbacks?.OnSystemMessage?.Invoke(line);
    if (saved.IsSuccess)
    {
      callbacks?.OnToolResult?.Invoke(call.Tool, saved.Value.Path, saved.Value.Path, false,
          new ToolResult($"saved to {saved.Value.Path}", false, call.Tool,
              [new ToolResultImage(image.MediaType, image.Base64Data)]));
    }
  }

  /// <summary>One surfaced line: "[&lt;tool&gt;] &lt;detail&gt;" plus one line per result URL.
  ///     Newlines only when sources exist, so the legacy single-line contract is
  ///     byte-identical when the wire carried none.</summary>
  private static string RenderServerToolCall(ServerToolCall call)
  {
    string header = call.Detail is { } detail ? $"[{call.Tool}] {detail}" : $"[{call.Tool}]";
    return call.Sources.Count == 0
        ? header
        : header + "\n" + string.Join("\n", call.Sources);
  }

  /// <summary>Guard-style early returns: a failed result truncates its content to the
  /// first 77 characters plus an ellipsis; success summarizes as "ok".</summary>
  private static string SummarizeToolResult(ToolResult toolResult)
  {
    if (!toolResult.IsError)
    {
      return "ok";
    }

    string content = toolResult.Content;
    return content.Length > 80 ? content[..77] + "…" : content;
  }

  /// <summary>ONE logical provider call: the request is sent, and a TRANSIENT failure retries
  ///     the SAME request after the policy's wait, up to <see cref="TurnRetryPolicy.MaxAttempts"/>
  ///     attempts and <see cref="TurnRetryPolicy.TotalBudget"/> of total waiting per turn. Text
  ///     the failed attempt streamed is withdrawn before the retry notice and the wait, so an
  ///     observer ends up showing the successful answer once.
  ///     <para>NOTHING IS REWOUND IN THE CONVERSATION: a failed attempt appended no assistant
  ///     message, so every attempt carries a byte-identical request. Body must build
  ///     <paramref name="request"/> once, outside the retried call.</para>
  ///     <para>A code that is not transient returns its failure untouched, to be handled exactly
  ///     as it was. A cancellation during the wait surfaces as the turn's cancellation, never as
  ///     a turn fault.</para></summary>
  private async Task<Result<ModelResponse>> SendWithTransientRetryAsync(ModelRequest request,
      TurnCallbacks? callbacks, TurnState state, CancellationToken ct)
  {
    if (EnterFirstAttempt(state, callbacks) is { } refused)
    {
      return refused;
    }

    Func<TimeSpan, CancellationToken, Task> wait = _turnRetryDelay ?? TurnRetryPolicy.SleepAsync;
    while (true)
    {
      state.RetryAttempts++;
      Result<ModelResponse> result = await StreamOnceAsync(request, callbacks, state, ct)
          .ConfigureAwait(false);
      if (result.IsSuccess)
      {
        state.RetryAttempts = 0;
        state.RetrySlept = TimeSpan.Zero;
        return result;
      }

      DomainError failure = result.Error;
      if (IsDroppedByWalk(state, failure))
      {
        if (AdvanceWalk(state, callbacks, failure) is { } spent)
        {
          return spent;
        }

        continue;
      }

      TimeSpan retryDelay = TurnRetryPolicy.ComputeDelay(state.RetryAttempts, Jitter());
      if (!ShouldRetry(failure, state, retryDelay))
      {
        state.RetryAttempts = 0;
        state.RetrySlept = TimeSpan.Zero;
        return result;
      }

      Result<ModelResponse>? cancelled = await WaitForRetryAsync(wait, retryDelay, state, callbacks,
          failure, ct).ConfigureAwait(false);
      if (cancelled is { } stop)
      {
        return stop;
      }
    }
  }

  /// <summary>Withdraws the failed attempt's text, states the retry notice, and waits the
  ///     policy's delay. Null means the wait completed and the request may be sent again; a
  ///     Result is the turn's cancellation, which ends it.
  ///     <para>THE NOTICE NAMES THE ATTEMPT ABOUT TO BE MADE, so it is computed from the
  ///     attempts already spent rather than from the wait's position.</para></summary>
  private async Task<Result<ModelResponse>?> WaitForRetryAsync(
      Func<TimeSpan, CancellationToken, Task> wait, TimeSpan delay, TurnState state,
      TurnCallbacks? callbacks, DomainError failure, CancellationToken ct)
  {
    WithdrawStreamedText(callbacks, state);
    callbacks?.OnStreamRetrying?.Invoke(state.RetryAttempts + 1, delay, failure.Message);
    Result<ModelResponse>? cancelled = await WaitAsync(wait, delay, ct).ConfigureAwait(false);
    if (cancelled is not null)
    {
      return cancelled;
    }

    state.RetrySlept += delay;
    return null;
  }


  /// <summary>Enters the walk's first entry before the attempt runs, so the provider and config
  ///     the request uses are that entry's. Null means an attempt may proceed; a Result is the
  ///     failure that ends the turn before any request is sent.
  ///     <para>UNWIRED, THIS DOES NOTHING: the agent's own provider sends, which is the
  ///     single-model shape every caller that names one model keeps.</para></summary>
  private Result<ModelResponse>? EnterFirstAttempt(TurnState state, TurnCallbacks? callbacks)
  {
    if (state.Walk is null || state.AttemptProvider is not null)
    {
      return null;
    }

    Result<ModelWalkAttempt> entered = EnterNextAttempt(state, callbacks);
    return entered.IsSuccess ? null : Result.Failure<ModelResponse>(entered.Error);
  }

  /// <summary>True when this attempt's failure makes the model unusable for the rest of the
  ///     turn, so the walk advances instead of the request being retried.
  ///     <para>A DROP VERDICT IS CHECKED BEFORE THE TRANSIENT TEST, so an entry's single attempt
  ///     is never spent on a failure the retry policy recovers from: a transient code is not a
  ///     drop verdict, so it falls through to the retry path on the SAME model.</para></summary>
  private static bool IsDroppedByWalk(TurnState state, DomainError failure) =>
      state.Walk is not null && TurnRetryPolicy.IsDropVerdict(failure.Code);

  /// <summary>True when the same request is worth sending again: it failed with a transient
  ///     code and the policy still allows another attempt within its bounds.</summary>
  private static bool ShouldRetry(DomainError failure, TurnState state, TimeSpan delay) =>
      TurnRetryPolicy.IsTransient(failure.Code)
      && TurnRetryPolicy.AllowsRetry(state.RetryAttempts, state.RetrySlept, delay);

  /// <summary>One attempt's provider call, with both delta observers counting what the attempt
  ///     streamed so the rewind decision can be made from the count.</summary>
  private Task<Result<ModelResponse>> StreamOnceAsync(ModelRequest request, TurnCallbacks? callbacks,
      TurnState state, CancellationToken ct)
  {
    state.StreamedDeltas = 0;
    Action<string>? contentDelta =
        WrapStreamStamp(CountDeltas(callbacks?.OnContentDelta, state), "content");
    Action<string>? reasoningDelta =
        WrapStreamStamp(CountDeltas(callbacks?.OnReasoningDelta, state), "reasoning");
    // The attempt's own provider and config when a walk entered an entry; the agent's own
    // otherwise, which is the single-model shape every unwired caller keeps.
    return (state.AttemptProvider ?? _provider).SendStreamingAsync(
        state.AttemptConfig ?? Config, request, contentDelta, reasoningDelta, ct);
  }

  /// <summary>Enters the walk's next entry, resolving the provider that entry's vendor names and
  ///     binding the attempt's config to that entry's model.
  ///     <para>AN ENTRY THAT CANNOT BE RESOLVED IS RECORDED AND WALKED PAST, with its reason
  ///     stated: a session whose credential was cleared serves its other vendor instead of
  ///     failing whole, and the entry that could not be served is named rather than skipped
  ///     silently.</para>
  ///     <para>THE SPENT STATE ENDS THE TURN: the failure names every model attempted and the
  ///     reason each gave, and it is only reachable after the last entry was consumed.</para>
  ///     </summary>
  private Result<ModelWalkAttempt> EnterNextAttempt(TurnState state, TurnCallbacks? callbacks)
  {
    ModelWalk walk = state.Walk!;
    while (true)
    {
      ModelWalkStep step = walk.Next(Config, _modelWalk!.Resolver);
      if (step.Spent)
      {
        return Result.Failure<ModelWalkAttempt>(step.Refusal!);
      }

      if (step.Refusal is { } refusal)
      {
        walk.Drop(refusal);
        ReportDrop(walk, refusal, callbacks);
        continue;
      }

      ModelWalkAttempt attempt = step.Attempt!;
      state.AttemptProvider = attempt.Provider;
      state.AttemptConfig = ModelWalk.ConfigFor(Config, attempt.ModelId);
      state.AttemptVendor = attempt.Vendor;
      return Result.Success(attempt);
    }
  }

  /// <summary>States one dropped model in the transcript and to the turn's observers, naming the
  ///     model, its vendor, and the reason it gave.
  ///     <para>THE TRANSCRIPT LINE IS THE RECORD and the callback is the live surface: a host
  ///     that owns its own list reads the callback, and a resumed session reads the line.</para>
  ///     </summary>
  /// <summary>Records the drop the attempt just returned and enters the next entry. Null means
  ///     the walk advanced; a Result means the list is spent and that failure ends the turn.
  ///     <para>THE WALK IS NOT ADVANCED FOR A TRANSIENT CODE, because the caller only reaches
  ///     here for a drop verdict: a transient fault is retried on the same model by the retry
  ///     policy, and advancing would spend an entry the turn had already recovered.</para>
  ///     </summary>
  private Result<ModelResponse>? AdvanceWalk(TurnState state, TurnCallbacks? callbacks,
      DomainError error)
  {
    ModelWalk walk = state.Walk!;
    walk.Drop(error);
    ReportDrop(walk, error, callbacks);
    state.RetryAttempts = 0;
    state.RetrySlept = TimeSpan.Zero;
    WithdrawStreamedText(callbacks, state);
    Result<ModelWalkAttempt> entered = EnterNextAttempt(state, callbacks);
    return entered.IsSuccess ? null : Result.Failure<ModelResponse>(entered.Error);
  }

  private void ReportDrop(ModelWalk walk, DomainError error, TurnCallbacks? callbacks)
  {
    string model = walk.CurrentModelId ?? string.Empty;
    string vendor = ModelVendors.DisplayName(walk.CurrentVendor ?? "unknown");
    string line = $"[model walk] {model} ({vendor}) could not serve this turn "
        + $"[{error.Code}]: {error.Message}";
    Conversation.AddSystemMessage(line);
    callbacks?.OnSystemMessage?.Invoke(line);
    callbacks?.OnModelDropped?.Invoke(model, walk.CurrentVendor, error.Code, error.Message);
  }

  /// <summary>Withdraws the text a failed attempt streamed: the retry carries the same request,
  ///     so a prefix left in place would be followed by the retry's own text and the answer would
  ///     read twice. A no-op when the attempt streamed nothing.</summary>
  private static void WithdrawStreamedText(TurnCallbacks? callbacks, TurnState state)
  {
    if (state.StreamedDeltas == 0)
    {
      return;
    }

    callbacks?.OnStreamRewind?.Invoke();
    state.StreamedDeltas = 0;
  }

  /// <summary>Waits out one retry delay. A cancelled wait IS the turn's cancellation: the
  ///     conversation's unanswered calls are repaired and the caller stops, never a turn fault.
  ///     Null means the wait completed.</summary>
  private async Task<Result<ModelResponse>?> WaitAsync(
      Func<TimeSpan, CancellationToken, Task> wait, TimeSpan delay, CancellationToken ct)
  {
    try
    {
      await wait(delay, ct).ConfigureAwait(false);
      return null;
    }
    catch (OperationCanceledException)
    {
      RepairInterruptedToolCalls();
      return Result.Failure<ModelResponse>(
          new DomainError(TurnCancelledCode, RuntimeErrors.TurnCancelled));
    }
  }

  /// <summary>A jitter draw in [0, 1): the factor a wait is scaled by, 1x to 2x.</summary>
  [SuppressMessage("Security", "CA5394:Do not use insecure randomness",
      Justification = "The draw only decides how long a retry wait takes; it guards nothing.")]
  private static double Jitter() => Random.Shared.NextDouble();

  private static Action<string>? CountDeltas(Action<string>? turnCallback, TurnState state)
      => turnCallback is { } forward
          ? text =>
          {
            state.StreamedDeltas++;
            forward(text);
          }
  : null;

  /// <summary>Composes the stream-fragment callback: the stamp fires first (liveness),
  ///     then the turn callback if present. Neither present means null — the provider
  ///     receives no callback at all, byte-identical to legacy.</summary>
  private Action<string>? WrapStreamStamp(Action<string>? turnCallback, string kind)
  {
    return (turnCallback, _onStreamActivity) switch
    {
      ({ } forward, { } stamp) => text =>
      {
        stamp(kind);
        forward(text);
      }
      ,
      ({ } onlyForward, _) => onlyForward,
      (_, { } onlyStamp) => text => onlyStamp(kind),
      _ => null,
    };
  }
  /// <summary>Drains every queued steering message into the conversation as User messages,
  /// preserving queue order, and returns how many it consumed. Safe points only: turn
  /// entry, iteration boundaries, and the MID-STREAM point after a response that carried
  /// no tool calls (issue #253 B2).
  ///     <para>The drain names the ids it consumed (issue #92): that fact is what turns a
  ///     sender's "enqueued" into "received", so the loop takes the messages WITH their
  ///     identities rather than only their text.</para>
  ///     <para>The COUNT is what the mid-stream safe point decides on: a non-zero return
  ///     means the user's message is now in the conversation and the turn must NOT finish,
  ///     because finishing would leave it unanswered until a later turn that a pure-text
  ///     exchange may never reach.</para></summary>
  private int DrainInbox(IAgentInbox? inbox)
  {
    if (inbox is null)
    {
      return 0;
    }

    List<Guid> drained = [];
    while (inbox.TryTake(out string? steered, out Guid messageId))
    {
      Conversation.AddUserMessage(steered);
      drained.Add(messageId);
    }

    if (drained.Count > 0)
    {
      // W4.4: the push signal a host's unread badge clears on — mailbox lifecycle,
      // never run progress (the supervisor feed's pinned no-beat class).
      _events?.Publish(new MailboxDrainedEvent(Id, DateTimeOffset.UtcNow, drained));
    }

    return drained.Count;
  }

  /// <summary>Closes the protocol gap an interruption can open: the trailing assistant
  /// message may hold tool calls whose results were never appended. Each unanswered call
  /// gets <see cref="InterruptedToolResult"/> so no later request carries dangling calls.</summary>
  private void RepairInterruptedToolCalls()
  {
    IReadOnlyList<Message> messages = Conversation.Messages;
    for (int i = messages.Count - 1; i >= 0; i--)
    {
      Message message = messages[i];
      if (message.Role is not Role.Assistant || message.ToolCalls is not { Count: > 0 } calls)
      {
        continue;
      }

      HashSet<string?> answered = [.. messages.Skip(i + 1)
          .Where(m => m.Role is Role.Tool && m.ToolCallId is not null)
          .Select(m => m.ToolCallId)];
      foreach (ToolCall? call in calls.Where(c => !answered.Contains(c.Id)))
      {
        Conversation.AddToolResult(call.Id, InterruptedToolResult);
      }

      return; // only the trailing batch can be incomplete
    }
  }
}
