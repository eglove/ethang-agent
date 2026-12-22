using eThangAgent.ModelDomain;
using eThangAgent.ToolDomain;
using Microsoft.Agents.AI;

namespace eThangAgent.AgentDomain;

/// <summary>Optional construction knobs for <see cref="Agent"/>. Absent members behave
/// exactly as the former absent parameters did: no system-prompt provider, a freshly
/// generated id, and the default auto-continuation cap.</summary>
public sealed record AgentOptions
{
  public ISystemPromptProvider? SystemPrompt { get; init; }

  /// <summary>Identity of the agent. Null generates a fresh one; a persisted agent supplies its stored id.</summary>
  public AgentId? Id { get; init; }

  public int MaxAutoContinuations { get; init; } = Agent.DefaultMaxAutoContinuations;

  /// <summary>Receives per-provider-call usage for context accounting. Null (legacy
  ///     wiring) means the loop runs without accounting: no reports, no updates.</summary>
  public IContextMonitor? ContextMonitor { get; init; }

  /// <summary>Receives liveness beats at loop safe points (iteration top, tool-call
  ///     boundaries). Null (legacy wiring) means the loop never beats: byte-identical
  ///     legacy behavior.</summary>
  public IAgentHeartbeat? Heartbeat { get; init; }

  /// <summary>Event stream the loop publishes progress to at the same safe points.
  ///     Null (legacy wiring) publishes nothing: byte-identical legacy behavior.</summary>
  public IAgentEvents? Events { get; init; }

  /// <summary>Incremental transcript persistence for child runs: every conversation
  ///     mutation flows here at the safe point it happens, so an interrupt or crash
  ///     leaves the run's history persisted. Null (legacy wiring) persists nothing
  ///     during the run: byte-identical legacy behavior.</summary>
  public IAgentTranscriptStore? TranscriptSink { get; init; }

  /// <summary>Invoked with "content" or "reasoning" on every provider stream fragment
  ///     (the stream-stall liveness signal). May fire on arbitrary threads; observers
  ///     must be thread-safe and fast. Null (legacy wiring) stamps nothing:
  ///     byte-identical legacy behavior.</summary>
  public Action<string>? OnStreamActivity { get; init; }
  /// <summary>Durable session identity stamped onto every provider request this loop
  ///     builds (OpenRouter sticky sessions / prompt caching). Null (legacy wiring)
  ///     leaves the request's id unset: byte-identical legacy behavior.</summary>
  public string? SessionId { get; init; }

  /// <summary>The session's one image store, where a produced image is persisted whether a
  ///     server-side tool emitted it or a screenshot captured it. The loop saves the bytes and
  ///     names the ABSOLUTE path in the surfaced line, so the model can read_image it on a
  ///     later turn and the user can open it. Null (legacy wiring, tests) surfaces the call
  ///     without persisting anything.</summary>
  public IImageStore? Images { get; init; }

  /// <summary>Append-only event log the loop records per-call usage rows to (issue #270).
  ///     The TELEMETRY channel, never the context channel — no request builder reads it back.
  ///     Null (legacy wiring) records nothing: byte-identical legacy behavior.</summary>
  public IAgentEventLog? EventLog { get; init; }

  /// <summary>Resolves the per-token prices stamped onto each usage row at write time
  ///     (issue #23). Price is stamped when the call happens because the catalog keeps no
  ///     price history - a call not priced then is unpriced forever. Null (legacy wiring)
  ///     stamps null prices: the row still records its tokens, and cost reads as null
  ///     rather than being fabricated.</summary>
  public IUsagePriceSource? UsagePrices { get; init; }

  /// <summary>The wait a retried transient provider failure takes. Null waits through
  ///     <see cref="TurnRetryPolicy.SleepAsync"/>; a test substitutes a completed task so
  ///     no clock time passes.</summary>
  public Func<TimeSpan, CancellationToken, Task>? TurnRetryDelay { get; init; }

  /// <summary>The workspace this run's usage rows belong to (issue #23). One database
  ///     file serves many workspaces, so a row without it cannot be attributed to the
  ///     work that caused it. Null (legacy wiring) records no workspace: byte-identical
  ///     legacy behavior.</summary>
  public string? WorkspaceId { get; init; }

  /// <summary>Resolves the SERVING model's context window, which is what the pressure
  ///     policy and the prune are planned against: a model walk can serve an attempt on a
  ///     backup whose window differs from the configured model's. Null (legacy wiring) reads
  ///     the configured model's own window instead, and a model that resolves none gets no
  ///     pressure decision at all.</summary>
  public IContextWindowSource? WindowSource { get; init; }

  /// <summary>The session's ordered model list and the vendor-keyed resolution a turn walks.
  ///     Null (legacy wiring, and every caller that names one model) means the turn sends the
  ///     agent's own provider and config exactly as before: byte-identical legacy behavior.
  ///     <para>WHEN WIRED, ONE ATTEMPT NAMES ONE MODEL. The turn resolves a provider per entry
  ///     from the vendor that entry names, so a list spanning two vendors is served by each
  ///     vendor's own transport within one turn.</para></summary>
  public ModelWalkSource? ModelWalk { get; init; }

  /// <summary>Context providers the runtime asks for the turn's instructions and tools. Null or
  ///     empty means the turn asks none, so its request carries exactly the harness prompt and
  ///     the advertised tool surface and nothing else.
  ///     <para>A PROVIDER'S TOOLS ARE NOT THE TURN'S TOOL SURFACE. The runtime advertises what a
  ///     provider contributes alongside the turn's own tools, and the turn's invoker passes a
  ///     provider's function straight through, because the harness's registry never holds it.
  ///     </para></summary>
  public IReadOnlyList<AIContextProvider>? ContextProviders { get; init; }

  /// <summary>The session's trifecta gate: untrusted content, private data and the outbound
  ///     channel, tracked across the session's turns. Null (legacy wiring, tests) builds a
  ///     fresh gate for the agent, which still refuses on the same rule within one turn.
  ///     </summary>
  public TrifectaGate? Trifecta { get; init; }
}
