using System.Text;
using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using eThangAgent.ToolDomain.Mcp;

namespace eThangAgent.AgentDomain;

/// <summary>Terminal outcome of a child agent run: completion with its report, or failure with its reason.</summary>
public sealed record AgentRunOutcome(
    AgentId AgentId,
    AgentStatus Status,
    AgentFailureReason? Reason,
    string Report,
    string ModelUsed);

/// <summary>Run-loop runner implementing <see cref="IAgentRunner"/>: executes a persisted
///     agent's conversation loop to completion and persists its terminal state and transcript.
///     Model resolution and the initial Running save happen before the persisted record is
///     handed here.</summary>
public sealed class AgentRunLoop(AgentRunServices services, SessionModelPreferences? preferences = null,
    IContextWindowSource? windowSource = null, IModelProviderResolver? resolver = null)
    : IAgentRunner
{

  /// <summary>Child completion budget; matches the composition root's current root-agent settings.</summary>
  public const int ChildMaxTokens = 32 * 1024;
  public const float ChildTemperature = 0.7f;

  /// <summary>Window carried when no window source is wired (legacy wiring, tests): the
  ///     child runs unaccounted. Composition always wires a source, so production children
  ///     always carry a real catalog window. A positive sentinel, not zero — ModelConfig
  ///     validation rejects non-positive windows — and utilization against it computes ~0,
  ///     so even an accidentally attached monitor never trips a prune.</summary>
  public const int ChildLegacyWindowFallback = int.MaxValue;

  /// <summary>Prefix of the wrap-up prompt a resumed run receives instead of its original
  ///     task prompt: identifies watchdog restarts in the transcript.</summary>
  public const string WrapUpNudgeSentinel = "[watchdog] You showed no activity for";

  /// <summary>The child model's vision capability, resolved from the catalog of the vendor that
  ///     serves it. A missing resolver, a failed read, or a vendor with no catalog resolves
  ///     false — capability is never guessed (legacy wiring keeps byte-identical false, like the
  ///     legacy window sentinel).</summary>
  private async Task<bool> AcceptsImagesAsync(string modelId, string? vendorId, CancellationToken ct)
  {
    if (_resolver is null)
    {
      return false;
    }

    foreach (string vendor in vendorId is { Length: > 0 } named ? [named] : ModelVendors.All)
    {
      Result<IModelCatalog> catalog = _resolver.Catalog(vendor);
      if (!catalog.IsSuccess)
      {
        continue;
      }

      Result<IReadOnlyList<ModelProviderEntry>> entries =
          await catalog.Value.GetAsync(ct).ConfigureAwait(false);
      if (entries.IsSuccess && entries.Value.Any(e => e.ModelId == modelId && e.SupportsVision))
      {
        return true;
      }
    }

    return false;
  }

  private readonly IModelProviderFactory _factory = services.Factory ?? throw new ArgumentNullException(nameof(services), "Factory must not be null.");
  private readonly IAgentStore _store = services.Store ?? throw new ArgumentNullException(nameof(services), "Store must not be null.");
  private readonly IAgentEventLog? _eventLog = services.EventLog;
  private readonly IUsagePriceSource? _usagePrices = services.UsagePrices;
  private readonly string? _workspaceId = services.WorkspaceId;
  private readonly IToolRegistry _tools = services.Tools ?? throw new ArgumentNullException(nameof(services), "Tools must not be null.");
  private readonly ISystemPromptProvider _systemPrompt = services.SystemPrompt ?? throw new ArgumentNullException(nameof(services), "SystemPrompt must not be null.");
  private readonly SessionModelPreferences? _preferences = preferences;
  private readonly IContextWindowSource? _windowSource = windowSource;

  // The vendor-keyed provider resolution a child's model walk uses. Null (legacy wiring,
  // tests) leaves the child on the single provider its factory built.
  private readonly IModelProviderResolver? _resolver = resolver;
  private readonly IAgentHeartbeat? _heartbeat = services.Heartbeat;
  private readonly Func<string?, IImageStore?>? _imagesFor = services.ImagesFor;
  private readonly Func<AgentId, AgentSupervisor?>? _supervisorFor = services.SupervisorFor;
  private readonly IAgentEvents? _events = services.Events;
  private readonly Func<IReadOnlyList<Microsoft.Agents.AI.AIContextProvider>>? _contextProviders =
      services.ContextProviders;

  private static readonly AsyncLocal<AgentRecord?> RunningChildCurrent = new();

  /// <summary>The record whose loop is currently executing on this async flow, if any.
  ///     Ambient scopes resolve from here rather than from the composition root's static
  ///     root record; compositions wire the ambient context as
  ///     <c>() => AgentRunLoop.RunningChild ?? rootRecord</c>.</summary>
  public static AgentRecord? RunningChild => RunningChildCurrent.Value;

  /// <summary>Test seam: lifts the running-child ambient for the scope of the returned
  ///     token and restores the previous value on dispose - the exact set/restore the
  ///     spawner performs around a real child run. Production never calls this.
  ///     Composition tests use it to drive the per-execution surface resolver without a
  ///     live child loop.</summary>
  internal static IDisposable PushRunningChildForTests(AgentRecord child)
  {
    AgentRecord? previous = RunningChildCurrent.Value;
    RunningChildCurrent.Value = child;
    return new AmbientRestore(previous);
  }

  private sealed class AmbientRestore(AgentRecord? previous) : IDisposable
  {
    public void Dispose() => RunningChildCurrent.Value = previous;
  }

  /// <summary>Runs the child's conversation loop under its timeout budget and persists the terminal
  ///     outcome — Completed with the final report, or Failed with its reason — plus the child
  ///     transcript delta. It never saves the initial Running row; that is the spawn command's job.
  ///     A failing terminal write is an infrastructure fault and throws. Resume contract: an
  ///     existing persisted transcript hydrates the conversation and the run receives the
  ///     agent.resume carrier when the contract stamps one, else the watchdog wrap-up nudge,
  ///     instead of the original task prompt; only messages this run adds are appended back
  ///     (never duplicating the seed).</summary>
  public async Task<AgentRunOutcome> RunAsync(AgentRecord child, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(child);
    return await RunGuardedAsync(child, ct).ConfigureAwait(false);
  }

  /// <summary>Provider-binding invariant (issue #124, 2026-10-15 incident): under
  ///     production wiring a begin-run whose record carries the unbound marker fails
  ///     LOUDLY — a well-formed Failed(ProviderError) outcome plus an audit row —
  ///     instead of looping on tools with zero model calls while every projection
  ///     reports it alive. Legacy wiring (ProviderRequired=false) keeps
  ///     byte-identical behavior. Returns the failed outcome, or null to proceed.</summary>
  private async Task<AgentRunOutcome?> UnboundProviderOutcomeAsync(AgentRecord child)
  {
    if (!services.ProviderRequired
        || (child.Provider is not null && child.Provider != AgentRecord.UnboundProvider))
    {
      return null;
    }

    _ = services.Audit?.AppendAsync(new WatchdogEvent(Guid.NewGuid(), child.Id,
        WatchdogEventKind.SpawnInvariantViolation,
        "spawn refused: begin-run without a provider binding (unbound child row)", 0, null,
        DateTimeOffset.UtcNow), CancellationToken.None);

    AgentRecord terminal = child with
    {
      Status = AgentStatus.Failed,
      FailureReason = AgentFailureReason.ProviderError,
      CompletedAt = DateTimeOffset.UtcNow,
      FinalReport = FailureDetail(AgentFailureReason.ProviderError)
          + " (spawn invariant: the child record carried no provider binding; the run never started).",
    };
    await PersistTerminalAsync(terminal, CancellationToken.None).ConfigureAwait(false);
    PublishSettled(child.Id, AgentStatus.Failed, AgentFailureReason.ProviderError, 0);
    return new AgentRunOutcome(child.Id, AgentStatus.Failed, AgentFailureReason.ProviderError,
        terminal.FinalReport ?? string.Empty, child.ModelUsed);
  }

  /// <summary>Children inherit the session's runtime preferences (the effort picker,
  ///     the sampling knobs, and the committed PROVIDER, overlaid below): the effort choice
  ///     and the provider are properties of the conversation, not of the root agent. A wired
  ///     window source must know the child's model — accounting cannot run blind. With no
  ///     source wired (legacy wiring, tests) the config carries the unbounded legacy sentinel
  ///     and the child simply runs without accounting. Returns the config and the resolved
  ///     window (the accountant's budget).
  ///     <para>THE ROUTING VARIANT IS INHERITED, NOT RE-DECIDED. It is a property of the
  ///     conversation rather than of the root agent, so the session's tradeoff applies to the
  ///     whole tree — applied to the CHILD'S OWN model, not the root's: the overlay writes the
  ///     suffix onto whatever model this config names. A child that silently routed
  ///     differently from its parent would make the session's cost, cache ratio, and
  ///     reliability describe a mixture nobody chose.</para>
  ///     <para>The window lookup takes the BASE model (the catalog key), never the variant:
  ///     the catalog knows <c>alpha/model</c> while the wire carries <c>alpha/model:nitro</c>,
  ///     and looking up the wire id would find nothing and fail every child of a nitro
  ///     session.</para>
  ///     </summary>
  private async Task<(ModelConfig Config, int Window)> ChildConfigAsync(AgentRecord child, CancellationToken ct)
  {
    string baseModel = ModelVariants.BaseOf(child.ModelUsed);
    int? window = _windowSource is null
        ? ChildLegacyWindowFallback
        : await _windowSource.WindowForAsync(baseModel, child.Provider, ct).ConfigureAwait(false)
          ?? throw new InvalidOperationException(
              $"Child model '{baseModel}' has no catalog context window (catalog unavailable or model unknown); the child run cannot proceed. "
              + "This is a composition wiring fault: every spawnable model must have a catalog-known window.");
    ModelConfig config = ModelPreferencesOverlay.Apply(ModelConfig.Create(
        baseModel, ChildMaxTokens, ChildTemperature, window.Value, _preferences?.ReasoningEffort,
        acceptsImageInput: await AcceptsImagesAsync(baseModel, child.Provider, ct).ConfigureAwait(false)).Value!,
        _preferences);
    return (config, window.Value);
  }

  /// <summary>Resume hydration: a persisted transcript means this run restarts a
  ///     previously interrupted (typically watchdog-retried) child. Mirrors the
  ///     root-session resume hydration in AgentSessionFactory. seed.Count is the
  ///     persistence baseline: failure paths persist only what this run adds beyond
  ///     it. Prompt precedence: an agent.resume carrier (one-shot, stamped by the
  ///     runtime) beats the watchdog wrap-up nudge, which beats the original task
  ///     prompt. The carrier is consumed HERE (read) and cleared by the RUNTIME at
  ///     terminal persist — this run must not mutate the record's contract
  ///     mid-flight.</summary>
  private async Task<(Conversation Conversation, string Prompt)> ResumeStateAsync(AgentRecord child, CancellationToken ct)
  {
    Result<IReadOnlyList<Message>> persisted = await _store.GetTranscriptAsync(child.Id, ct).ConfigureAwait(false);
    IReadOnlyList<Message> seed = persisted.IsSuccess ? persisted.Value : [];
    bool resuming = seed.Count > 0;
    Conversation conversation = new(resuming ? seed : null);
    string? resumeMessage = child.Contract is { } resumeJson
        ? SpawnContract.Decode(resumeJson).ResumeMessage
        : null;
    string prompt = resumeMessage ?? (resuming
        ? WrapUpNudgeSentinel
            + " your run was restarted by the watchdog after an idle timeout. Continue from where you stopped and wrap up now with your final report."
        : child.TaskPrompt);
    return (conversation, prompt);
  }

  /// <summary>Run-path registry topology (R1 + worktree ladder, T7): the wraps
  ///     compose inner-first — the anchored view is applied BEFORE the grant filter,
  ///     so the registry the Agent carries is Filtered(Anchored(session)). The
  ///     outermost wrap must be the filter: the loop resolves refusal explanations
  ///     through the concrete FilteredToolRegistry (the structured GrantViolation
  ///     contract, R1.3), and Find flows the grant policy down onto the anchored
  ///     view, so a granted tool still resolves re-rooted at the anchor. Returns the
  ///     wrapped registry and the anchor (null when the contract has none).</summary>
  private Task<(IToolRegistry Tools, string? Anchor)> RunToolsAsync(AgentRecord child, CancellationToken ct)
  {
    IToolRegistry tools = _tools;
    string? anchor = null;
    if (child.Contract is { } runContractJson)
    {
      // Decode once: the same contract feeds both the anchor and the grant filter.
      SpawnContract runContract = SpawnContract.Decode(runContractJson);
      anchor = runContract.WorkspaceRoot;

      // Anchoring wraps first (innermost): an anchored contract runs against a view
      // of the registry re-rooted at the anchor. An already-anchored registry (a
      // resumed/retried run) is never wrapped again (no-double-wrap discipline); a
      // null anchor touches nothing (zero behavior delta).
      if (anchor is not null && tools is not AnchoredToolRegistry)
      {
        tools = new AnchoredToolRegistry(tools, anchor);
      }

      // Grants wrap second (outermost): a contract carrying a resolved effective set
      // runs against the FILTERED view of the anchored registry; grants absent means
      // the (possibly anchored) registry passes through unchanged. The double-wrap
      // check still guards: at this point tools is the session registry or its
      // anchored view — never already-filtered — so the wrap always proceeds; the
      // check only catches a registry handed in already filtered.
      if (runContract.DecodedEffectiveTools is { } effective
          && tools is not FilteredToolRegistry) // never double-wrap (a resumed/retried run)
      {
        IWatchdogEventStore? audit = services.Audit;
        tools = new FilteredToolRegistry(tools, effective,
            onDenial: name => _ = GrantAuditAsync(audit!, child.Id, "tool '" + name + "' denied at dispatch", ct));
      }
    }

    return Task.FromResult((tools, anchor));
  }

  /// <summary>The child's own accountant (two children must never share totals); its
  ///     OWN persisted id rides every request (OpenRouter sticky sessions): one
  ///     sticky session per child conversation — the child host inherits the same
  ///     stamping through this same spawner in remote mode. Incremental transcript
  ///     persistence: every conversation mutation lands in the store at the safe
  ///     point it happens (the sink always persists with CancellationToken.None), so
  ///     an interrupt or crash leaves the run's history persisted up to that point
  ///     instead of destroying it.</summary>
  private Agent BuildAgent(AgentRecord child, ModelConfig config, Conversation conversation,
      IToolRegistry tools, int window, AgentTranscriptStore transcriptSink) =>
      new(_factory.Create(config), conversation, config, tools,
          new AgentOptions
          {
            SystemPrompt = _systemPrompt,
            ContextProviders = _contextProviders?.Invoke(),
            Id = child.Id,
            ContextMonitor = new ContextAccountant(window),
            WindowSource = _windowSource,
            Heartbeat = _heartbeat,
            Events = _events,
            TranscriptSink = transcriptSink,
            SessionId = child.Id.ToString(),
            // A CHILD WALKS THE SAME LIST ITS SESSION DOES. The list travels on the run's
            // preferences, so a child of a session whose head is throttled falls through to the
            // same backups the session would, with each entry resolved to its own vendor's
            // transport. Null wiring (legacy, tests) keeps the single-provider path unchanged.
            ModelWalk = _resolver is null || _preferences?.Entries is not { Count: > 0 }
                ? null
                : new ModelWalkSource(_preferences, child.Provider, _resolver),
            // Resolve the supervisor ONCE per run (not per fragment): streams emit hundreds
            // of fragments per second; a per-fragment registry lookup would take two locks
            // per fragment on the hot path.
            OnStreamActivity = ResolveStreamStamp(child.Id),
            // A child's images land in its OWN session folder, so two runs never overwrite
            // each other's images.
            Images = _imagesFor?.Invoke(child.Id.ToString()),

            // The reasoning trace is recorded under the RUN's own id (issue #263): an
            // agent's thinking is evidence about that agent's run, never another's.
            EventLog = _eventLog,
            // Usage rows carry the run's own agent id (already the loop's identity) and the
            // session's prices + workspace (issue #23): an agent is a session, so its spend
            // is the rows carrying its own id.
            UsagePrices = _usagePrices,
            WorkspaceId = _workspaceId,
          });

  /// <summary>Runs the agent under its ambient scopes — the running-agent slot, the
  ///     anchor scope, and the MCP grant scope — each saved/restored exactly as the
  ///     previous run left them, so a nested run chains correctly.
  ///     The ambient SETS sit inside the try on purpose: an anchored contract with NO
  ///     scope wired is strictly a composition wiring fault — the ArgumentNullException
  ///     thrown there maps through the catch(Exception) boundary to
  ///     Failed(ProviderError), a well-formed terminal outcome, never a crash of the
  ///     calling agent. Named decision (CA1031): a run is an isolation boundary — ANY
  ///     fault here must become a well-formed terminal outcome, not a crash of the
  ///     calling agent.</summary>
  private async Task<(string? Report, AgentFailureReason? Failure)> RunScopedAsync(
      AgentRecord child, Agent agent, string prompt, string? anchor, CancellationToken ct)
  {
    string? report = null;
    AgentFailureReason? failureReason = null;
    AgentRecord? previousChild = RunningChildCurrent.Value;
    RunningChildCurrent.Value = child;
    // The anchor scope mirrors RunningChildCurrent's save/restore exactly: the
    // previous value may be null and is restored in the finally, so a nested
    // grandchild run chains correctly (its restore puts the parent's anchor back).
    string? previousAnchor = null;
    // The MCP grant scope (issue #108) rides the same save/restore pattern: a child
    // whose contract carries a resolved effective set runs with that set ambient —
    // the mcp dispatch tool re-checks resolved ids against it. Null contract set =
    // full-reach default; the previous value (a nested grandchild's parent scope)
    // is restored in the finally.
    IMcpGrantScope? previousGrants = null;
    try
    {
      previousAnchor = services.AnchorScope?.Current;
      if (anchor is not null)
      {
        services.AnchorScope!.Current = anchor;
      }

      previousGrants = AmbientMcpGrantScope.Current;
      if (child.Contract is { } grantScopeJson
          && SpawnContract.Decode(grantScopeJson).DecodedEffectiveTools is { } grantEntries)
      {
        AmbientMcpGrantScope.Current = new McpGrantScope(grantEntries);
      }

      // The child drains its runtime-owned mailbox at safe points (FR-C2): the runtime
      // hands it over here; human steering lands as User messages between iterations,
      // never between a tool call and its results.
      IAgentInbox? inbox = services.InboxFor?.Invoke(child.Id);
      Result<string> run = await agent.SendMessage(prompt,
          inbox: inbox, ct: ct).ConfigureAwait(false);
      if (run.IsSuccess)
      {
        report = run.Value;
      }
      else
      {
        failureReason = ClassifyRunFailure(ct);
      }
    }
    catch (OperationCanceledException)
    {
      // Only the caller's token can cancel a run now (FR-L4): an explicit interrupt.
      failureReason = AgentFailureReason.Interrupted;
    }
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception)
    {
      // Provider/loop infrastructure failure: surfaced as Failed(ProviderError) in the
      // outcome so callers persist/retrieve a well-formed error, never a crash.
      failureReason = AgentFailureReason.ProviderError;
    }
#pragma warning restore CA1031
    finally
    {
      if (anchor is not null && services.AnchorScope is { } anchorScope)
      {
        anchorScope.Current = previousAnchor;
      }

      AmbientMcpGrantScope.Current = previousGrants;
      RunningChildCurrent.Value = previousChild;
      _heartbeat?.Forget(child.Id);
    }

    return (report, failureReason);
  }

  /// <summary>The failed-run terminal: incremental persistence already landed every
  ///     safe-point message; the terminal block only flushes stragglers (pending
  ///     queue) and persists the terminal row. All of it runs with
  ///     CancellationToken.None: the run is already over, and its record plus
  ///     transcript must survive the caller's interrupt that ended it.</summary>
  private async Task<AgentRunOutcome> FailedOutcomeAsync(AgentRecord child, AgentTranscriptStore transcriptSink,
      AgentFailureReason failureReason)
  {
    await TerminalPersistAsync(child with
    {
      Status = AgentStatus.Failed,
      FailureReason = failureReason,
      CompletedAt = DateTimeOffset.UtcNow,
    }, transcriptSink).ConfigureAwait(false);
    PublishSettled(child.Id, AgentStatus.Failed, failureReason, 0);
    return new AgentRunOutcome(child.Id, AgentStatus.Failed, failureReason,
        FailureDetail(failureReason), child.ModelUsed);
  }

  /// <summary>Structured results (step 10, approved D3): one bounded repair round; a
  ///     second validation failure is Failed(InvalidResult) - invalid results never
  ///     reach the parent as success. Returns the (possibly repaired) report, or the
  ///     Failed(InvalidResult) outcome when the repair round also failed.</summary>
  private async Task<(string Report, AgentRunOutcome? Failed)> SchemaRepairAsync(
      AgentRecord child, Agent agent, string finalReport, CancellationToken ct)
  {
    if (child.Contract is not { } contractJson)
    {
      return (finalReport, null);
    }

    SpawnContract contract = SpawnContract.Decode(contractJson);
    if (contract.ResultSchema is not { } schema)
    {
      return (finalReport, null);
    }

    SchemaValidation validation = ResultSchemaValidator.Validate(schema, finalReport);
    if (validation.IsValid)
    {
      return (finalReport, null);
    }

    string repairPrompt = "[schema] Your final report did not match the required schema: "
        + validation.Error + " Re-issue your final report now, conforming exactly.";
    Result<string> repair = await agent.SendMessage(repairPrompt, ct: ct).ConfigureAwait(false);
    if (!repair.IsSuccess)
    {
      return (finalReport, null);
    }

    string repairedReport = repair.Value;
    SchemaValidation secondPass = ResultSchemaValidator.Validate(schema, repairedReport);
    if (secondPass.IsValid)
    {
      _ = await _store.AppendMessageAsync(child.Id, agent.Conversation.Messages[^1], CancellationToken.None).ConfigureAwait(false);
      return (repairedReport, null);
    }

    await PersistTerminalAsync(child with
    {
      Status = AgentStatus.Failed,
      FailureReason = AgentFailureReason.InvalidResult,
      CompletedAt = DateTimeOffset.UtcNow,
      FinalReport = "Error [InvalidResult]: " + secondPass.Error,
    }, CancellationToken.None).ConfigureAwait(false);
    PublishSettled(child.Id, AgentStatus.Failed, AgentFailureReason.InvalidResult,
        Encoding.UTF8.GetByteCount(finalReport));
    return (finalReport, new AgentRunOutcome(child.Id, AgentStatus.Failed, AgentFailureReason.InvalidResult,
        "Error [InvalidResult]: " + secondPass.Error, child.ModelUsed));
  }

  /// <summary>Workspace-cleanliness check (grand-plan BUG 3): fresh implementers left
  ///     scratch files behind twice; the report contract catches it at source. A
  ///     completed run's report gains an annotation listing untracked files the
  ///     workspace still holds. Best effort: a failed check (not a git repo, git
  ///     missing) never blocks the run.</summary>
  private async Task<string> AnnotateCleanlinessAsync(AgentRecord child, string finalReport, CancellationToken ct)
  {
    if (services.Cleanliness is not { } cleanliness || child.Contract is not { } reportContractJson)
    {
      return finalReport;
    }

    string? reportAnchor = SpawnContract.Decode(reportContractJson).WorkspaceRoot;
    if (reportAnchor is null)
    {
      return finalReport;
    }

    Result<IReadOnlyList<string>> untracked = await cleanliness.UntrackedFilesAsync(reportAnchor, ct).ConfigureAwait(false);
    if (!untracked.IsSuccess || untracked.Value.Count == 0)
    {
      return finalReport;
    }

    const int MaxListed = 10;
    List<string> listed = [.. untracked.Value.Take(MaxListed)];
    int more = untracked.Value.Count - listed.Count;
    string suffix = more > 0 ? $" … (+{more} more)" : string.Empty;
    return finalReport + "\n[agent] workspace check: " + untracked.Value.Count
        + " untracked file(s) left behind: " + string.Join(", ", listed) + suffix
        + " — remove scratch files (or commit intended changes).";
  }

  /// <summary>The completed-run terminal: persist the Completed row with the final
  ///     report and publish the settled event.</summary>
  private async Task<AgentRunOutcome> CompletedOutcomeAsync(AgentRecord child, string finalReport)
  {
    await PersistTerminalAsync(child with
    {
      Status = AgentStatus.Completed,
      CompletedAt = DateTimeOffset.UtcNow,
      FinalReport = finalReport,
    }, CancellationToken.None).ConfigureAwait(false);

    PublishSettled(child.Id, AgentStatus.Completed, null, Encoding.UTF8.GetByteCount(finalReport));
    return new AgentRunOutcome(child.Id, AgentStatus.Completed, null, finalReport,
        child.ModelUsed);
  }

  /// <summary>Phase-orchestrated begin-run: every phase lives in its own helper with
  ///     its original commentary.</summary>
  private async Task<AgentRunOutcome> RunGuardedAsync(AgentRecord child, CancellationToken ct)
  {
    if (await UnboundProviderOutcomeAsync(child).ConfigureAwait(false) is { } unbound)
    {
      return unbound;
    }

    (ModelConfig config, int window) = await ChildConfigAsync(child, ct).ConfigureAwait(false);
    (Conversation conversation, string prompt) = await ResumeStateAsync(child, ct).ConfigureAwait(false);
    (IToolRegistry tools, string? anchor) = await RunToolsAsync(child, ct).ConfigureAwait(false);

    // Each child gets its own accountant: two children must never share totals.
    AgentTranscriptStore transcriptSink = new(_store, child.Id);
    try
    {
      return await RunFromSinkAsync(child,
          new RunSetup(config, window, conversation, tools, anchor, prompt), transcriptSink, ct)
          .ConfigureAwait(false);
    }
    finally
    {
      // Drains any pending queue (a no-op after the terminal flush) — the sink is
      // IAsyncDisposable and its lifetime is this begin-run's.
      await transcriptSink.DisposeAsync().ConfigureAwait(false);
    }
  }

  /// <summary>Everything the run phases need, resolved before the sink exists.</summary>
  private sealed record RunSetup(
      ModelConfig Config, int Window, Conversation Conversation, IToolRegistry Tools,
      string? Anchor, string Prompt);

  /// <summary>Run phases after the transcript sink exists.</summary>
  private async Task<AgentRunOutcome> RunFromSinkAsync(AgentRecord child, RunSetup setup,
      AgentTranscriptStore transcriptSink, CancellationToken ct)
  {
    Agent agent = BuildAgent(child, setup.Config, setup.Conversation, setup.Tools, setup.Window,
        transcriptSink);
    PublishStarted(child);

    (string? report, AgentFailureReason? failureReason) =
        await RunScopedAsync(child, agent, setup.Prompt, setup.Anchor, ct).ConfigureAwait(false);
    if (failureReason is not null)
    {
      return await FailedOutcomeAsync(child, transcriptSink, failureReason.Value).ConfigureAwait(false);
    }

    string finalReport = report!;
    await CoordinatorPersistAsync(agent, transcriptSink).ConfigureAwait(false);
    (finalReport, AgentRunOutcome? failed) = await SchemaRepairAsync(child, agent, finalReport, ct).ConfigureAwait(false);
    if (failed is not null)
    {
      return failed;
    }

    finalReport = await AnnotateCleanlinessAsync(child, finalReport, ct).ConfigureAwait(false);
    return await CompletedOutcomeAsync(child, finalReport).ConfigureAwait(false);
  }

  /// <summary>Post-run transcript coordination: a context-shrunk turn replaces the
  ///     whole transcript (never appends a sliced delta — the sink's ReplaceAsync also
  ///     resets its flushed baseline); otherwise the incremental persistence landed
  ///     every safe-point message and only stragglers are flushed.</summary>
  private static async Task CoordinatorPersistAsync(Agent agent, AgentTranscriptStore transcriptSink)
  {
    if (agent.ShrankThisTurn)
    {
      await transcriptSink.ReplaceAsync(agent.Conversation.Messages).ConfigureAwait(false);
    }
    else
    {
      await transcriptSink.FlushAsync().ConfigureAwait(false);
    }
  }

  /// <summary>Terminal persistence for a settled run: flush the transcript sink's
  ///     pending messages, then persist the terminal row. Everything runs with
  ///     CancellationToken.None — the run is already over; the caller's interrupt that
  ///     ended it must not also destroy its record. A persistence fault throws a
  ///     dedicated exception the runtime maps honestly (never 'A task was canceled.'), so
  ///     a broken store surfaces as Failed(ProviderError) with a truthful report.</summary>
  private async Task TerminalPersistAsync(AgentRecord terminal,
      AgentTranscriptStore transcriptSink)
  {
    try
    {
      await transcriptSink.FlushAsync().ConfigureAwait(false);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      throw new TranscriptPersistException(ex.Message);
    }

    await PersistTerminalAsync(terminal, CancellationToken.None).ConfigureAwait(false);
  }

  /// <summary>Best-effort grant audit (R1.4): every enforcement decision lands as a
  ///     GrantViolation watchdog-event row — a record of decisions, never a state
  ///     source (P2). A failing write never blocks the run.</summary>
  private static async Task GrantAuditAsync(IWatchdogEventStore audit, AgentId id, string detail, CancellationToken ct)
  {
    // Named decision (CA1031): audit is best-effort by contract — a failed event
    // write must never take down the child run it observes. The task is discarded
    // fire-and-forget style; nothing awaits or observes its fault.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      _ = await audit.AppendAsync(new WatchdogEvent(Guid.NewGuid(), id,
          WatchdogEventKind.GrantViolation, detail, 0, null, DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
    }
    catch
    {
      // Swallowed deliberately: see the named decision above.
    }
#pragma warning restore CA1031
  }

  /// <summary>Emits AgentStartedEvent when a stream is wired; no-op otherwise (legacy wiring).</summary>
  private void PublishStarted(AgentRecord child)
      => _events?.Publish(new AgentStartedEvent(
          child.Id, DateTimeOffset.UtcNow, child.ModelUsed, child.Attempts));

  /// <summary>Emits AgentSettledEvent; ReportBytes is a size hint only, never content (D5).</summary>
  private void PublishSettled(AgentId id, AgentStatus status, AgentFailureReason? reason, int reportBytes)
      => _events?.Publish(new AgentSettledEvent(id, DateTimeOffset.UtcNow, status, reason, reportBytes));
  private async Task PersistTerminalAsync(AgentRecord terminal, CancellationToken ct)
  {
    Result<string> update = await _store.UpdateAsync(terminal, ct).ConfigureAwait(false);
    if (!update.IsSuccess)
    {
      // THE FAILURE IS NAMED ON STDERR BEFORE IT THROWS (issue #341). The throw is correct - the
      // runtime turns it into a well-formed Failed(ProviderError) outcome - but the message it
      // carries is generic, and this is the write that decides whether a finished run's row ever
      // stops reading Running. A storage fault here is otherwise indistinguishable from a run
      // that is still working, so the failing agent id and the store's own code are stated where
      // a stuck row can be explained.
      await Console.Error.WriteLineAsync(
          $"[agent] terminal persist failed for {terminal.Id} (status={terminal.Status}): "
          + $"[{update.Error.Code}] {update.Error.Message}", CancellationToken.None).ConfigureAwait(false);
      throw new InvalidOperationException(
          $"failed to persist terminal state for agent '{terminal.Id}': " +
          $"[{update.Error.Code}] {update.Error.Message}");
    }
  }

  /// <summary>Guard-style early returns: the caller's token firing is an explicit user
  /// interrupt, this run's own timeout budget expiring is a timeout, anything else is a
  /// provider failure.</summary>
  /// <summary>The caller's token firing is an explicit interrupt (FR-L4: wall-clock is
  ///     never a cancellation source); anything else reaching here is a provider fault.</summary>
  private static AgentFailureReason ClassifyRunFailure(CancellationToken callerToken)
      => callerToken.IsCancellationRequested
          ? AgentFailureReason.Interrupted
          : AgentFailureReason.ProviderError;
  private static string FailureDetail(AgentFailureReason reason) => reason switch
  {
    AgentFailureReason.Timeout => "child agent timed out before completing.",
    AgentFailureReason.MaxIterations => "child agent hit the tool-iteration limit without a final report.",
    AgentFailureReason.Interrupted => "child agent was interrupted by the user before completing.",
    AgentFailureReason.ProviderError => "child agent's model provider failed.",
    AgentFailureReason.Hung => "child agent was terminated by the watchdog after idle detection and a wrap-up retry.",
    AgentFailureReason.BudgetExhausted => "child agent reached a budget hard ceiling and was terminated.",
    AgentFailureReason.InvalidResult => "child agent's final report failed schema validation after a repair round.",
    // Unnamed enum values cannot occur.
    _ => "child agent's model provider failed.",
  };
  /// <summary>Resolves the child's supervisor ONCE per run and returns the stamping
  ///     callback for AgentOptions.OnStreamActivity. Null wiring (legacy) returns null:
  ///     byte-identical behavior. The supervisor is registered by the runtime at Start
  ///     BEFORE the child's loop begins, so the lookup here is a single lock.
  ///     A null resolution (registry race) degrades to no stamping for that run —
  ///     the watchdog's idle detection still covers it.</summary>
  private Action<string>? ResolveStreamStamp(AgentId agentId)
  {
    if (_supervisorFor is null)
    {
      return null;
    }

    AgentSupervisor? supervisor = _supervisorFor(agentId);
    return supervisor is null ? null : kind => supervisor.OnStreamActivity(kind);
  }
}
