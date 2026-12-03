using eThangAgent.ModelDomain;
using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain;

/// <summary>Collaborator services a <see cref="AgentRunLoop"/> runs an agent with:
///     the provider factory, transcript persistence, the tool registry, the
///     system-prompt provider, and the run budgets. One value per session; keeps
///     the runner's constructor parameter-light (S107) without loosening any
///     null-guard — each member is validated where it is bound to a field.</summary>
/// <param name="Factory">Creates the run's model provider from its resolved config.</param>
/// <param name="Store">Persists terminal states and transcript deltas.</param>
/// <param name="Tools">The session tool registry runs execute against (wrapped per run).</param>
/// <param name="SystemPrompt">Builds the system prompt every run turn carries.</param>
/// <param name="Options">Run budgets and defaults (default model, concurrency).</param>
/// <param name="Heartbeat">Optional liveness beats; null in legacy wiring (tests).</param>
/// <param name="Events">Optional agent event stream; null in legacy wiring (tests).</param>
/// <param name="Audit">Optional watchdog audit store for grant denials; null disables audit.</param>
/// <param name="InboxFor">Optional per-child mailbox resolver for mid-run steering; null
///     disables steering.</param>
/// <param name="AnchorScope">Ambient workspace anchor the spawner lifts around an
///     anchored child's run (worktree ladder, T7): the exec engine's workspace
///     delegate reads it ahead of the session workspace. Null wiring plus an
///     anchored contract is an infrastructure misconfiguration — the spawner fails
///     such a run loudly rather than anchoring silently nowhere; unanchored runs
///     never touch it.</param>
/// <param name="SupervisorFor">Resolves the RUNNING child's supervisor for stream-activity
///     stamping (the stream-stall liveness fact). Null disables stamping: byte-identical
///     legacy behavior.</param>
/// <param name="Cleanliness">Optional workspace-cleanliness reader for the child-report
///     contract: a completed run's report gains an annotation listing untracked files
///     left behind. Null disables the check (legacy wiring, tests).</param>
/// <param name="ImagesFor">Resolves the image store for a child's run: the child's own
///     session folder under the temp directory. Null disables image persistence for children
///     (legacy wiring, tests).</param>
/// <param name="ProviderRequired">Production wiring (true): a begin-run whose record
///     carries the UnboundProvider marker fails LOUDLY as Failed(ProviderError) with an
///     audit row instead of looping on tools with zero model calls (issue #124,
///     2026-10-15 incident). Legacy test wiring (false, the default) stays
///     byte-identical.</param>
/// <param name="EventLog">Append-only event log a child records its usage rows to
///     (issue #270) — the same telemetry channel the root uses, keyed by the child's own
///     id. Null disables child telemetry (legacy wiring, tests): byte-identical behavior.</param>
/// <param name="UsagePrices">Resolves the prices stamped onto each child usage row at
///     write time (issue #23). Null (legacy wiring) stamps null prices: the row records
///     its tokens and cost reads as null rather than being fabricated.</param>
/// <param name="WorkspaceId">The workspace a child's usage rows belong to (issue #23).
///     Null (legacy wiring) records no workspace.</param>
/// <param name="ContextProviders">Context providers the runtime asks for a child turn's
///     instructions and tools, so a child sees the same skills its session does. Null
///     (legacy wiring, tests) asks none.</param>
public sealed record AgentRunServices(
    IModelProviderFactory Factory,
    IAgentStore Store,
    IToolRegistry Tools,
    ISystemPromptProvider SystemPrompt,
    AgentRunOptions Options,
    IAgentHeartbeat? Heartbeat = null,
    IAgentEvents? Events = null,
    IWatchdogEventStore? Audit = null,
    Func<AgentId, IAgentInbox?>? InboxFor = null,
    IWorkspaceAnchorScope? AnchorScope = null,
    IWorkspaceCleanlinessCheck? Cleanliness = null,
    Func<AgentId, AgentSupervisor?>? SupervisorFor = null,
    Func<string?, IImageStore?>? ImagesFor = null, bool ProviderRequired = false,
    IAgentEventLog? EventLog = null,
    IUsagePriceSource? UsagePrices = null,
    string? WorkspaceId = null,
    Func<IReadOnlyList<Microsoft.Agents.AI.AIContextProvider>>? ContextProviders = null);

