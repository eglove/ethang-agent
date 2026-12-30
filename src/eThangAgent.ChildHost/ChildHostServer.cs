using System.Collections.Concurrent;
using System.Text.Json;
using eThangAgent.Agent.Application;
using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Transport.ACL;

namespace eThangAgent.ChildHost;

/// <summary>The host's serve loop: receives envelopes, runs children through the real
///     spawner stack built from a headless session composition, streams events/settlements
///     back, acks app-sent frames (declared at-least-once, FR-X3), and enforces the host's
///     own concurrency ceiling (FR-X5). ONE connection, then the process exits (issue #274):
///     the app contains the host in a kill-on-close Job Object, so the host dies with the app
///     and there is no later app to re-attach. A dropped connection means the only client
///     this host will ever have is gone.</summary>
public sealed class ChildHostServer(string settingsPath, string databasePath)
{
  /// <summary>The error code a turn reads when one of its own frames is too large for the
  ///     seam. Distinct from <c>RootTurnFault</c>: this names a payload the turn produced, not a
  ///     fault it suffered.</summary>
  public const string RootTurnPayloadTooLargeCode = "RootTurnPayloadTooLarge";

  private volatile NamedPipeChildTransport? _transport;
  private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _active = [];

  // Subtree resolution (task 1, scoped stop): each active child's parent link, read
  // from the record the start command loaded. Interrupt dispatch walks these edges
  // deepest-first so a subtree-root interrupt cancels only that session's descendants.

  // Enactment (fix round 1): each active child's own container runtime — the owner of
  // the run's REAL cancellation token. The server's _active CTSs are only waiter tokens
  // for WhenSettledAsync; cancelling them never touches the run itself.
  private readonly ConcurrentDictionary<Guid, IAgentRuntime> _runtimes = [];

  /// <summary>Live ROOT turns by turn id. A root turn has no record id, so the child
  ///     registries cannot address it — without this an interrupt envelope could only
  ///     abandon the app's local wait while the host kept executing the stopped turn.</summary>
  private readonly ConcurrentDictionary<string, CancellationTokenSource> _rootTurns = [];

  /// <summary>The ROOT container's steering inbox, resolved lazily from the root runner's
  ///     own services (issue #253). A root turn has no record id, so the child delivery
  ///     registry cannot address it either — and the APP container's inbox is a different
  ///     object in a different process that drains nothing. Delivering through this box is
  ///     what makes a mid-turn steer reach the model, and what arms the sticky user wake on
  ///     the hub the root's waits subscribe to.</summary>
  private IAgentInbox? _rootInbox;

  /// <summary>Set once the root inbox has been resolved (or definitively found absent), so
  ///     the resolve runs once per host rather than per envelope. Guarded by the same lock
  ///     the root-runner latch uses: both answer 'is the root runner up yet'.</summary>
  private bool _rootInboxResolved;

  // Agent-event forwarding (issue #245): one subscription lease per running agent, over
  // the AGENT CONTAINER's own event stream. The agent's events publish into that
  // container's stream; without a forwarder they never leave the host process and the
  // app's cell view sees nothing. The lease dies with the run's finally block.
  private readonly ConcurrentDictionary<Guid, IDisposable> _eventLeases = [];

  // The ROOT runner (spec D6): the conversation's own agent runs in this process. Built
  // ONCE, lazily, from the host's own container - the root transcript sink seeds its
  // persisted baseline at construction, so a per-turn runner would re-seed mid-conversation
  // and re-append messages the store already holds. Null when the shipped settings name no
  // root session: a host with no bound session must not guess which conversation a turn
  // belongs to, and answers with a typed settle instead.
  private RootRunHost? _rootHost;
  // SINGLE-FLIGHT (fix round 2, finding 2): a plain bool read-then-write let two cold turns
  // race, and the loser observed 'built' while the field was still null - answering a FALSE
  // 'not bound to a root session' for a host that IS bound. The task is the latch: both
  // callers await the same build.
  private readonly Lock _rootHostGate = new();
  private Task<RootRunHost?>? _rootHostBuild;
  // WHY the host has no root runner, when it has none. The refusal a turn receives
  // must name the REAL cause: the previous build swallowed the exception that broke
  // the container and answered "not bound to a root session" for every turn, which
  // sent the reader hunting a wiring bug that was not there (the actual cause was a
  // locked database the host's own migration pass had caused).
  private string? _rootHostFailure;
  private long _sequence;

  /// <summary>Per-agent mailbox resolvers (issue #330): the leaf executor of the container that
  ///     started each run, asked for that agent's own box. Keyed by record id and removed with
  ///     the run, so a steer to a settled agent resolves nothing and is answered NotRunning.
  ///     </summary>
  private readonly ConcurrentDictionary<Guid, Func<AgentId, IAgentInbox?>> _leafInboxes = [];

  /// <summary>The container that owns each running agent, so the steer acceptance fact is
  ///     published on the stream the app already subscribes (issue #330).</summary>
  private readonly ConcurrentDictionary<Guid, IServiceProvider> _leafServices = [];

  /// <summary>The ids the host currently runs — the exact live set the app's orphan
  ///     repair consumes (FR-L8). Sent on every (re)connect and after each mutation.</summary>
  public IReadOnlyCollection<Guid> LiveIds() => [.. _active.Keys];

  /// <summary>Serves the app connection. On entry the host declares its live set, so the
  ///     app's orphan repair learns exactly which Running records this host still owns.
  ///     Returns when the connection drops; the entry point then exits the process (issue
  ///     #274 — containment, not re-attach).</summary>
  public async Task ServeAsync()
  {
    // The caller attaches the transport BEFORE calling ServeAsync; hold it locally so
    // the serve loop reads one consistent connection even if a new one attaches later.
    NamedPipeChildTransport transport = _transport
        ?? throw new InvalidOperationException("AttachTransport must be called before ServeAsync.");
    await SendLiveSetAsync().ConfigureAwait(false);
    while (true)
    {
      TransportEnvelope envelope;
      try
      {
        envelope = await transport.ReceiveAsync().ConfigureAwait(false);
      }
      catch (TransportClosedException)
      {
        return; // app gone: the process exits behind us (issue #274)
      }

      // Named decision (CA1031): a failed ACK write IS the disconnect (broken pipe) —
      // return so the entry point exits the process.
#pragma warning disable CA1031 // Do not catch general exception types
      try
      {
        if (envelope.ShouldAcknowledge)
        {
          await transport.SendAsync(new TransportEnvelope("ack", "\"" + envelope.Sequence + "\"", envelope.Sequence)).ConfigureAwait(false);
        }
      }
      catch
      {
        return;
      }
#pragma warning restore CA1031

      // ISOLATION (fix round 1, finding 1): no single envelope may end the serve loop.
      // The handlers below each guard their own faults, but this boundary is the last
      // line: an unexpected fault costs the ENVELOPE, never the host and its children.
#pragma warning disable CA1031 // Do not catch general exception types
      try
      {
        await DispatchEnvelopeAsync(envelope).ConfigureAwait(false);
      }
      catch (TransportClosedException)
      {
        return; // the app went away: the process exits behind us
      }
      catch (Exception)
      {
        // Named decision (CA1031): see the isolation note above.
      }
#pragma warning restore CA1031 // Do not catch general exception types
    }
  }

  /// <summary>Routes one envelope to its handler. Split out of the serve loop so the loop
  ///     itself can wrap the whole dispatch in one isolation boundary.</summary>
  private async Task DispatchEnvelopeAsync(TransportEnvelope envelope)
  {
    switch (envelope.Kind)
    {
      case "start":
        await HandleStartAsync(envelope).ConfigureAwait(false);
        break;
      case "root-steer":
        // Synchronous on purpose: the handler only enqueues into the root inbox (no I/O,
        // no model call), so it must not leave the serve loop. The DRAIN happens in the
        // root turn's own loop at its next safe point.
        HandleRootSteer(envelope);
        break;
      case "agent-steer":
        // Awaiting is the point (issue #330): the handler delivers into the agent's mailbox
        // and ANSWERS with the outcome, and the answer is what the app renders when the
        // steer could not land. It does no model work - only a mailbox enqueue and two
        // wire writes - so it stays on the serve loop rather than racing a second thread.
        await HandleAgentSteerAsync(envelope).ConfigureAwait(false);
        break;
      case "interrupt":
        HandleInterrupt(envelope);
        break;
      case "resume":
        // OFF the serve loop: a resumed run is a full model run, exactly like a start.
        _ = Task.Run(() => HandleResumeAsync(envelope));
        break;
      case "session-response":
        // Synchronous on purpose (issue #234): the handler only completes a pending
        // request's TaskCompletionSource — no I/O, no reason to leave the serve loop.
        HandleSessionResponse(envelope);
        break;
      case "plan-mode":
        // Awaited so a plan-mode change lands before the next envelope (the approval turn
        // that follows an exit) is dispatched.
        await HandlePlanModeAsync(envelope).ConfigureAwait(false);
        break;
      case "root-turn":
        // OFF the serve loop (fix round 1, finding 4): a turn can run for minutes, and
        // awaiting it here stopped the host processing ANY other envelope - start,
        // deliver, interrupt, or the next turn - for its whole duration. Children already
        // run this way (HandleStartAsync fires Task.Run and returns).
        _ = Task.Run(() => HandleRootTurnAsync(envelope));
        break;
      default:
        break; // unknown kinds ignored forward-compatibly
    }
  }

  private async Task HandleStartAsync(TransportEnvelope envelope)
  {
    StartCommand command = JsonSerializer.Deserialize<StartCommand>(envelope.Json)
        ?? throw new InvalidOperationException("null start command.");
    if (_active.Count >= command.MaxConcurrent)
    {
      // Host-boundary budget enforcement (FR-X5): refuse rather than oversubscribe.
      await SendAsync("error", JsonSerializer.Serialize(new HostError(command.RecordId, "ConcurrencyCapReached",
          "the child host is at its concurrency ceiling."))).ConfigureAwait(false);
      return;
    }

    CancellationTokenSource cts = new();
    _active[command.RecordId] = cts;
    _ = Task.Run(() => RunChildAsync(command, cts));
    // Named decision (CA1031): a failed live-set broadcast IS the disconnect; the entry
    // point exits the process behind us. The child was already registered and runs.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      await SendLiveSetAsync().ConfigureAwait(false);
    }
    catch
    {
      // Swallowed deliberately: see the named decision above.
    }
#pragma warning restore CA1031
  }

  private async Task RunChildAsync(StartCommand command, CancellationTokenSource cts)
  {
    try
    {
      SessionHost host = SessionHost.Create(settingsPath, databasePath);
      Result<AgentRecord> loaded = await host.Store.GetAsync(new AgentId(command.RecordId), CancellationToken.None).ConfigureAwait(false);
      if (!loaded.IsSuccess)
      {
        await SendAsync("error", JsonSerializer.Serialize(new HostError(command.RecordId, "NotFound",
            "record not found in the shared database."))).ConfigureAwait(false);
        return;
      }

      // Subtree resolution: record the parent edge while the record is in hand, so
      // interrupt dispatch walks THIS child's ancestry without a store round-trip.
      // Enactment: the child's own container runtime owns the run's REAL cancellation
      // token — scoped interrupts must enact through it, not through the bookkeeping
      // CTS (whose cancellation only ends the settle WAIT, never the run).
      _runtimes[command.RecordId] = host.LocalRunner;
      // Steering (issue #330): the run's own container is where its mailbox and its event
      // stream live, so the steer path resolves them from here. Registered BEFORE the run
      // is dispatched, for the same reason the event forwarder is.
      AttachAgentContainer(command.RecordId, host);

      // Agent-event forwarding (issue #245): the app's cell view subscribes the
      // APP container's event stream, and this agent publishes into ITS OWN container's
      // stream — a different object in a different process. The forwarder republishes
      // every event as an agent-event envelope, so the cell view, badge, and wake adapters
      // observe remote agents exactly like in-process ones. SUBSCRIBED BEFORE THE RUN
      // IS DISPATCHED: the run's first act is to publish its started event, and a
      // forwarder attached after the dispatch races it and loses.
      AttachEventForwarder(host, loaded.Value.Id.Value);

      // Route through the host's LEAF EXECUTOR (issue #305 D1), not through host.Runtime: that
      // seam LAUNCHES a host per agent, so using it here would launch a host for the agent this
      // host already is — infinite recursion by construction. LocalRunner is the same runner
      // every agent uses, so there is still one mechanism; the difference is only that this host
      // is already the process for this agent. Children gain the host-side supervisors, budget
      // ceilings, and mailbox lifecycle exactly as before. Start returns immediately (FR-L1).
      Result<AgentId> started = await host.LocalRunner.Start(loaded.Value, CancellationToken.None).ConfigureAwait(false);
      if (!started.IsSuccess)
      {
        await SendAsync("error", JsonSerializer.Serialize(new HostError(command.RecordId, started.Error.Code,
            started.Error.Message))).ConfigureAwait(false);
        return;
      }

      // Host-side idle detection (handoff item 2): the host runs the watchdog over the
      // child run — facts from the child container's event stream, policy enacted
      // through the host's own runtime. The app never guesses from absent beats.
      if (BuildAgentWatchdog(host, loaded.Value.Id) is { } watchdog)
      {
        watchdog.Start();
      }

      Result<AgentRunOutcome> outcome = await host.LocalRunner.WhenSettledAsync(loaded.Value.Id, cts.Token).ConfigureAwait(false);
      if (outcome.IsSuccess)
      {
        await SendAsync("settle", JsonSerializer.Serialize(new SettleNotice(command.RecordId,
            outcome.Value.Status.ToString(), outcome.Value.Reason?.ToString(), outcome.Value.Report))).ConfigureAwait(false);
      }
    }
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
    {
      // Named decision (CA1031): the host is an isolation boundary — ANY child fault becomes
      // a well-formed error envelope to the app, never a host crash.
      await SendAsync("error", JsonSerializer.Serialize(new HostError(command.RecordId, "HostFault", ex.Message))).ConfigureAwait(false);
    }
#pragma warning restore CA1031 // Do not catch general exception types
    finally
    {
      if (_eventLeases.TryRemove(command.RecordId, out IDisposable? lease))
      {
        lease.Dispose();
      }

      _ = _active.TryRemove(command.RecordId, out _);
      _ = _runtimes.TryRemove(command.RecordId, out _);
      // The run is over, so its box is closed: a steer that raced this must resolve nothing
      // and be answered NotRunning rather than delivering into a mailbox nothing drains.
      _ = _leafInboxes.TryRemove(command.RecordId, out _);
      _ = _leafServices.TryRemove(command.RecordId, out _);
      await SendLiveSetAsync().ConfigureAwait(false);
    }
  }

  /// <summary>Subscribes the agent-event forwarder (issue #245) to the CHILD CONTAINER's
  ///     own event stream: every event the child publishes is serialized into a
  ///     <see cref="AgentEventEnvelope"/> and sent as a <c>agent-event</c> envelope, so
  ///     the app-side runtime can republish it onto the session's stream. The lease is
  ///     registered for the child's finally block to dispose. Best-effort: a container
  ///     without an event stream (a test rig) skips silently — the child still runs, only
  ///     the app's realtime view is absent. A failed subscribe never fails the run.
  ///     <para>The events are METADATA-ONLY by the AgentEvent family's own contract (D5):
  ///     ids, timestamps, enums, counts, short labels — never message or report content —
  ///     so the wire carries nothing the transcript does not already hold.</para></summary>
  private void AttachEventForwarder(SessionHost host, Guid recordId)
  {
    if (host.Services.GetService(typeof(IAgentEvents)) is not IAgentEvents events)
    {
      return;
    }

    // The envelope's child id comes from the EVENT itself (AgentEventEnvelope.From), so
    // the forwarder needs no per-child state — one subscriber shape serves every child.
    AgentEventForwarder forwarder = new(SendAgentEventAsync);
    IDisposable lease = events.Subscribe(forwarder);
    _eventLeases[recordId] = lease;
  }

  /// <summary>Puts one forwarded child event on the wire. Fire-and-forget by contract:
  ///   the event stream's publisher is the child's own loop (a synchronous callback that
  ///   must never await a pipe write), so a failed or backpressured write drops the
  ///   event — the app's panel is a realtime VIEW, not a durable record (the transcript
  ///   store is), and a dropped progress beat costs nothing. The fault is contained
  ///   here: the stream's other subscribers must never see it.</summary>
  private async Task SendAgentEventAsync(AgentEventEnvelope envelope)
  {
    _ = Interlocked.Increment(ref _forwardedEvents);
#pragma warning disable CA1031 // Named decision: a failed wire send must never reach the child loop.
    try
    {
      await SendAsync("agent-event", JsonSerializer.Serialize(envelope)).ConfigureAwait(false);
    }
    catch
    {
      // Swallowed deliberately: see the named decision above.
    }
#pragma warning restore CA1031 // Do not catch general exception types
  }

  /// <summary>How many forwarded agent-event envelopes this host has handed to the wire.
  ///     An OBSERVATION seam for tests: a rig with no app attached drops every write by
  ///     contract, so 'was the forwarder subscribed at all' is otherwise unobservable.</summary>
  private long _forwardedEvents;

  /// <summary>The forwarded-envelope count (test observation seam).</summary>
  public long ForwardedEventCount => Interlocked.Read(ref _forwardedEvents);

  /// <summary>The forwarder itself: translates one child event into its wire envelope.
  ///   A fault in serialization is contained (the stream's fault boundary) — a lost
  ///   event degrades the realtime view, never the run.</summary>
  private sealed class AgentEventForwarder(Func<AgentEventEnvelope, Task> send) : IAgentEventSubscriber
  {
    public void OnEvent(AgentEvent evt)
    {
      // Named decision (CA1031): presentation containment — the child loop's other
      // subscribers (the host watchdog's SupervisorFeed among them) must never see a
      // wire fault.
#pragma warning disable CA1031 // Do not catch general exception types
      try
      {
        _ = send(AgentEventEnvelope.From(evt));
      }
      catch
      {
        // Swallowed deliberately: see the named decision above.
      }
#pragma warning restore CA1031 // Do not catch general exception types
    }
  }

  /// <summary>Builds the host watchdog for one child run from the child container's
  ///     own seams — the same WatchdogServices shape the app's DesktopHost builds per
  ///     session, here rooted at the child id so the registry path supervises it.
  ///     Best-effort: a container missing a seam yields no watchdog (the child still
  ///     runs; only idle detection is absent), never a failed start.</summary>
  private static HostAgentWatchdog? BuildAgentWatchdog(SessionHost host, AgentId agentId)
  {
    if (host.Services.GetService(typeof(IAgentHeartbeat)) is not IAgentHeartbeat heartbeat
        || host.Services.GetService(typeof(IWatchdogEventStore)) is not IWatchdogEventStore audit)
    {
      return null;
    }

    // W1.2: the operator's SubAgent:Watchdog section governs the host watchdog —
    // exactly those values, or WatchdogOptions.Default when the app shipped none.
    WatchdogOptions options = host.EffectiveWatchdogOptions;
    IAgentEvents? stream = host.Services.GetService(typeof(IAgentEvents)) as IAgentEvents;
    AgentSupervisorRegistry? supervisors = host.Services.GetService(typeof(AgentSupervisorRegistry)) as AgentSupervisorRegistry;
    // THE LEAF EXECUTOR, NOT THE ORCHESTRATION SEAM (issue #330 review F3). The watchdog
    // supervises the one agent THIS host runs, and every act it takes - interrupt the idle run,
    // start the wrap-up retry - must land on the runtime that owns that run's cancellation token
    // and settle source. That is LocalRunner. The orchestration seam launches a NEW host process
    // per agent, so enacting through it would interrupt nothing and retry into a second process
    // nobody is watching. The two were the same object only because of the registration fault
    // this issue fixed, which is why the distinction had never had to be stated.
    WatchdogServices services = new(host.Store, host.LocalRunner, heartbeat, audit,
        WatchdogPolicyFactory.FromOptions(options),
        options, TimeProvider.System, stream, supervisors);
    return new HostAgentWatchdog(agentId, services);
  }

  /// <summary>Handles one root turn (spec D6): the app forwards the user's input and the
  ///     host answers with that turn's event stream. The runner that EXECUTES the turn is
  ///     <see cref="RootRunHost"/>, built once with the host's container; a host with no bound
  ///     root session answers every ADDRESSABLE turn with a typed settle failure rather than
  ///     silence.
  /// <para>An UNADDRESSABLE turn — one whose id cannot be recovered from the payload — is
  /// dropped here with no reply, because there is no id to address a settle to. This method
  /// therefore does NOT by itself guarantee the caller settles; that guarantee belongs to
  /// the app side, where <c>RemoteAgentRuntime.SendRootTurnAsync</c> bounds every turn by
  /// its root-turn budget and fails <c>TurnUnaddressable</c> when no settle arrives. The
  /// two halves together mean no caller hangs. A malformed request is a peer fault, never a
  /// host crash.</para></summary>
  private async Task HandleRootTurnAsync(TransportEnvelope envelope)
  {
    (string TurnId, long Generation) = ReadTurnIdentityLeniently(envelope.Json);
    if (TurnId.Length == 0)
    {
      return; // unaddressable: a request carrying no turn id cannot be settled
    }

    RootRunHost? rootHost = await ResolveRootHostAsync().ConfigureAwait(false);
    if (rootHost is null)
    {
      // No root session is bound to this host (the settings named none): answer with a
      // typed settle rather than silence. The generation is echoed verbatim - it is the
      // app's per-turn identity, and a settle that does not carry it back is dropped by
      // the client as stale (ruling 2).
      _ = await SettleRootTurnWithAsync(TurnId,
          "Error [RootTurnUnavailable]: this conversation host is not bound to a root session"
          + (_rootHostFailure is null ? "." : " (" + _rootHostFailure + ")"),
          Generation).ConfigureAwait(false);
      return;
    }

    RootTurnRequest request;
    try
    {
      request = RootTurnProtocol.ParseRequest(envelope.Json);
    }
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
    {
      // Named decision (CA1031): a malformed payload is a PEER fault. The turn id was
      // recoverable, so the turn is answered with a typed settle; letting the parse fault
      // escape would end ServeAsync and take the host - and every running child - with it.
      _ = await SettleRootTurnWithAsync(TurnId, "Error [InvalidRootTurn]: " + ex.Message,
          Generation).ConfigureAwait(false);
      return;
    }
#pragma warning restore CA1031 // Do not catch general exception types

    // The ROOT turn's own cancellation source, registered so an interrupt envelope can
    // reach it. Without this a stop only abandoned the app's local wait: the host kept
    // executing the turn, kept growing the conversation, and persisted a turn the user had
    // stopped. Keyed by turn id, since a root turn has no record id.
    using CancellationTokenSource turnCts = new();
    _rootTurns[request.TurnId] = turnCts;
    try
    {
      TurnSendFailure refusal = new();
      _ = await rootHost
          .RunTurnAsync(request, evt => EmitRootTurnEvent(evt, refusal), turnCts.Token)
          .ConfigureAwait(false);
      // The settled event already carried the outcome to the app; the Result is returned
      // for the caller's own logging and is deliberately not turned into a second envelope.
    }
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
    {
      // Named decision (CA1031): the same isolation boundary the child path honors. A turn
      // that faults settles with the fault instead of escaping into the serve loop.
      _ = await SettleRootTurnWithAsync(TurnId,
          "Error [RootTurnFault]: " + HostFault.Describe(ex), Generation).ConfigureAwait(false);
    }
#pragma warning restore CA1031 // Do not catch general exception types
    finally
    {
      _ = _rootTurns.TryRemove(request.TurnId, out _);
    }
  }

  /// <summary>Resolves the ROOT runner once, from the host's own container (spec D6).
  ///     Lazy rather than eager: a host that only ever runs children must not pay for a
  ///     session container it never uses, and a container that cannot be built must not
  ///     stop children from running. A build failure is reported the same way a missing
  ///     binding is — a typed settle on the turn that needed it — never a host crash.</summary>
  private async Task<RootRunHost?> ResolveRootHostAsync()
  {
    Task<RootRunHost?> build;
    lock (_rootHostGate)
    {
      _rootHostBuild ??= BuildRootHostAsync();
      build = _rootHostBuild;
    }

    return await build.ConfigureAwait(false);
  }

  /// <summary>The one build attempt. A container that cannot be built leaves root turns
  ///     unserved (a typed settle answers them) and never takes the child-serving path down
  ///     with it.</summary>
  private Task<RootRunHost?> BuildRootHostAsync()
  {
    try
    {
      _rootHost = SessionHost.Create(settingsPath, databasePath).RootRun;
      _rootHostFailure = _rootHost is null
          ? "the host settings named no root session id."
          : null;

      // The ROOT container's event forwarder attaches HERE, the moment the runner
      // exists (issue #8 follow-up). It used to attach only from ResolveRootInbox,
      // which runs on the first root-steer envelope - so a host that was never
      // steered forwarded NOTHING, and every workflow-change fact the root loop published
      // died in this process. The app's Workflows view then had only its poller, and the
      // user saw a stale list until they switched workbench views (2026-10-25).
      if (_rootHost is { } runner)
      {
        AttachRootEventForwarder(runner);
      }
    }
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
    {
      // Named decision (CA1031): the host is an isolation boundary - a container that
      // cannot be built must never take the child-serving path down with it. The
      // REASON is kept, though: the turn that needs this runner answers with it, so
      // the user reads what actually broke instead of a generic refusal.
      _rootHost = null;
      _rootHostFailure = HostFault.Describe(ex);
    }
#pragma warning restore CA1031 // Do not catch general exception types

    return Task.FromResult(_rootHost);
  }

  /// <summary>Reads the turn IDENTITY (id + generation) from a root-turn payload WITHOUT the
  ///     codec's strictness, so a malformed request can still be answered instead of leaving
  ///     its caller waiting. The generation defaults to 0 when absent; an empty turn id means
  ///     the request is unaddressable.</summary>
  private static (string TurnId, long Generation) ReadTurnIdentityLeniently(string json)
  {
    try
    {
      using JsonDocument document = JsonDocument.Parse(json);
      if (document.RootElement.ValueKind != JsonValueKind.Object
          || !document.RootElement.TryGetProperty("TurnId", out JsonElement turnId)
          || turnId.ValueKind != JsonValueKind.String)
      {
        return (string.Empty, 0);
      }

      long generation = document.RootElement.TryGetProperty("Generation", out JsonElement gen)
          && gen.ValueKind == JsonValueKind.Number
          && gen.TryGetInt64(out long parsed)
              ? parsed
              : 0;
      return (turnId.GetString() ?? string.Empty, generation);
    }
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception)
    {
      // Named decision (CA1031): undecodable input is a peer fault, not a host crash.
      return (string.Empty, 0);
    }
#pragma warning restore CA1031 // Do not catch general exception types
  }

  /// <summary>The turn's outcome as one settled event, or null when the event could not be
  ///     put on the wire for its own size.
  ///     <para>AN ANSWERED OVERSIZE IS THE OUTCOME ITSELF: the event that could not travel is
  ///     reported as <c>Error [RootTurnPayloadTooLarge]:</c>, so a turn whose wiring produced
  ///     an unsendable payload reads as that named refusal instead of a host fault. If the
  ///     replacement does not travel either, there is nothing left to answer with and the
  ///     caller logs it.</para></summary>
  private async Task<DomainError?> SettleRootTurnWithAsync(string turnId, string payload,
      long generation)
  {
    DomainError? refusal = await SendRootTurnEventAsync(
        new RootTurnEvent(turnId, "settled", payload, generation)).ConfigureAwait(false);
    return refusal is { } tooLarge
        && string.Equals(tooLarge.Code, RootTurnPayloadTooLargeCode, StringComparison.Ordinal)
            ? await SendRootTurnEventAsync(new RootTurnEvent(turnId, "settled",
                "Error [" + tooLarge.Code + "]: " + tooLarge.Message, generation)).ConfigureAwait(false)
            : refusal;
  }

  /// <summary>Completes one pending session-request with the app's answer (issue #234).
  ///     The envelope carries the new session's id, or the typed refusal the app
  ///     answered with. Unknown requestIds are ignored by the channel (a late or
  ///     duplicate response for an already-completed request); a response that names
  ///     NEITHER a session id NOR an error is a malformed peer message and is answered
  ///     as a SessionResponseMalformed failure rather than left pending.
  ///     Synchronous like HandleDeliver: it completes a TCS and returns.</summary>
  private void HandleSessionResponse(TransportEnvelope envelope)
  {
    SessionResponseCommand? command;
    try
    {
      command = JsonSerializer.Deserialize<SessionResponseCommand>(envelope.Json);
    }
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception)
    {
      // Named decision (CA1031): an undecodable response is a PEER fault; there is no
      // requestId to answer, so it is dropped — the requesting tool's own budget and
      // the turn's teardown bound the wait, never this handler.
      return;
    }
#pragma warning restore CA1031
    if (command is null || string.IsNullOrWhiteSpace(command.RequestId))
    {
      return; // unaddressable: no requestId means no pending request to complete
    }

    Result<string> outcome = (command.SessionId, command.ErrorCode) switch
    {
      ({ Length: > 0 } sessionId, _) => Result.Success(sessionId),
      (_, { Length: > 0 } errorCode) => Result.Failure<string>(new DomainError(errorCode,
          command.ErrorMessage ?? "the app refused the session launch.")),
      _ => Result.Failure<string>(new DomainError("SessionResponseMalformed",
          "the app's session-response named neither a session id nor an error.")),
    };
    _ = ResolveRootHostAsync().ContinueWith(resolved =>
    {
      // The resolution is awaited here rather than blocking the serve loop: the runner
      // may still be building on a cold host. A null runner (no root session bound, or
      // the build failed) is a silent drop — there is no requester to answer.
      if (resolved.Result is { } rootHost)
      {
        rootHost.CompleteSessionRequest(command.RequestId, outcome);
      }
    }, CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
  }

  /// <summary>Applies one app-sent plan-mode change to the ROOT container's own session
  ///     flag and persists it on the root-agent row. A payload that names no state is dropped
  ///     as a peer fault; a host with no bound root session has nothing to change.</summary>
  private async Task HandlePlanModeAsync(TransportEnvelope envelope)
  {
    PlanModeCommand? command;
    try
    {
      command = JsonSerializer.Deserialize<PlanModeCommand>(envelope.Json);
    }
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception)
    {
      // Named decision (CA1031): an undecodable envelope is a peer fault, not a host crash.
      return;
    }
#pragma warning restore CA1031 // Do not catch general exception types

    if (command?.Enabled is not { } enabled)
    {
      return;
    }

    RootRunHost? rootHost = await ResolveRootHostAsync().ConfigureAwait(false);
    if (rootHost?.Services.GetService(typeof(PlanModeState)) is not PlanModeState state)
    {
      return;
    }

    if (enabled)
    {
      state.Enter();
    }
    else
    {
      state.Exit();
    }

    if (rootHost.Services.GetService(typeof(IAgentStore)) is IAgentStore store)
    {
      _ = await store.SetPlanModeAsync(rootHost.RootId, enabled, CancellationToken.None).ConfigureAwait(false);
    }
  }

  /// <summary>Delivers one steering message into the ROOT container's inbox (issue #253).
  ///     <para>WHY THIS EXISTS: every conversation runs its turn in a host process (spec
  ///     D6), so the app's own container runs no agent work. The app's steering inbox was
  ///     therefore a mailbox nothing drains — a message typed during a turn was queued in
  ///     the wrong process and never reached the model. This is the root counterpart of the
  ///     agent deliver path.</para>
  ///     <para>An unknown turn id is a silent drop, matching the child path's pinned
  ///     contract: the wire is the at-least-once replay, and a message addressed to a turn
  ///     that already ended is stale by definition. A refused post (full or closed
  ///     mailbox) is likewise dropped here — the app-side post is the one that reports a
  ///     refusal to the human.</para></summary>
  private void HandleRootSteer(TransportEnvelope envelope)
  {
    RootSteerCommand? command = JsonSerializer.Deserialize<RootSteerCommand>(envelope.Json);
    if (command is null || string.IsNullOrWhiteSpace(command.TurnId))
    {
      return;
    }

    DeliverToRootTurn(command.TurnId, command.Text, command.Sender, command.MessageId);
  }

  /// <summary>Delivers one steering message to a LIVE root turn's inbox, or drops it when
  ///     the turn is not live here. Public so the wire tests can drive the production
  ///     delivery path without a full provider stack.</summary>
  public void DeliverToRootTurn(string turnId, string text, string sender, Guid messageId = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(turnId);
    ArgumentException.ThrowIfNullOrWhiteSpace(text);
    if (!_rootTurns.ContainsKey(turnId))
    {
      return; // not a live turn: a stale replay, dropped like the child path's
    }

    if (ResolveRootInbox() is not { } inbox)
    {
      return; // this host has no root conversation bound: nothing to steer
    }

    // The identity travels with the message (issue #92, and issue #253 B3): the app pinned
    // its echo under this id, and the loop's drain fact names it back - that name is what
    // releases the pin. Minting a fresh id here would leave the echo pinned forever, so a
    // message that ARRIVED with an identity is delivered under exactly that identity
    // (issue #319 D1). Only a legacy publisher's frame - no id at all - gets one minted,
    // which keeps delivery working while leaving that message unaddressable.
    if (inbox is IAgentMailbox mailbox)
    {
      Guid id = messageId == Guid.Empty ? Guid.NewGuid() : messageId;
      Result<bool> accepted = mailbox.Deliver(new PendingMessage(text, DateTimeOffset.UtcNow, sender, id));
      PublishRootSteerDelivered(accepted, id);
      return;
    }

    // The inbox is not addressable, so this path CANNOT carry the sender's identity: the
    // legacy post mints its own, the drain fact names that one, and the app's pinned echo
    // is never released. Reached only by a container that wired a non-addressable
    // decorator; the production root inbox is a BoundedAgentMailbox, which implements
    // IAgentMailbox (issue #319 D2).
    Result<bool> legacy = inbox.TryPost(text);
    PublishRootSteerDelivered(legacy, Guid.Empty);
  }

  /// <summary>Publishes the ROOT STEER ACCEPTANCE fact (issue #316 D6) on the root container's
  ///     own stream, which the root forwarder already carries to the app.
  ///     <para>WHY THIS EXISTS AT ALL: <c>MessageDeliveredEvent</c> was the only thing that
  ///     ever raised a tab's unread badge, and both of its publishers were the agent-to-agent
  ///     paths this issue deletes (the in-process child delivery and cross-container routing).
  ///     This path calls the mailbox directly and published nothing, so once the messaging
  ///     surface was gone the badge would have had NO increment source - a working affordance
  ///     removed by tidying up machinery around it, which is exactly what D6 refuses.</para>
  ///     <para>THE HUMAN IS NOW THE ONLY SENDER, so the count means what a person expects it
  ///     to mean: steering messages this session sent that the agent has not read yet.</para>
  ///     <para>PUBLISHED ON ACCEPTANCE, NEVER ON SEND (the issue's explicit contract): a
  ///     refused post (full or closed box) increments nothing, the same rule the transcript
  ///     echo already follows. The id is carried so the drain fact can name the same message
  ///     back and clear the count - the #92 handshake, unchanged.</para></summary>
  private void PublishRootSteerDelivered(Result<bool> accepted, Guid messageId)
  {
    if (!accepted.IsSuccess || _rootHost is not { } runner)
    {
      return; // refused posts raise nothing; a host with no bound session has no stream
    }

    if (runner.Services.GetService(typeof(IAgentEvents)) is not IAgentEvents events)
    {
      return;
    }

    // The owner id is the container's OWN root session id - the same value the badge
    // subscribes with - never a guess: publishing under any other id would raise a count
    // nothing could ever clear. An unfilled identity means the container has no bound
    // session yet, and a host in that state serves no turn to steer anyway.
    if (runner.Services.GetService(typeof(RootSessionIdentity)) is not RootSessionIdentity identity
        || identity.Id is not { } owner)
    {
      return;
    }

    events.Publish(new MessageDeliveredEvent(owner, DateTimeOffset.UtcNow, "root-steer",
        System.Text.Encoding.UTF8.GetByteCount("steer"), messageId));
  }

  /// <summary>Subscribes the agent-event forwarder to the ROOT container's event stream
  ///     (issue #253 B3), so the root loop's mailbox lifecycle facts - above all the DRAIN
  ///     naming which steering messages it consumed - reach the app. The app's pinned
  ///     steering echo is released by exactly that name; without the forwarder the echo
  ///     would stay pinned forever, because the drain happens in this process.
  ///     <para>Idempotent per runner: the lease is kept and disposed with the server. A
  ///     container with no event stream (a test rig) skips silently.</para></summary>
  private void AttachRootEventForwarder(RootRunHost runner)
  {
    if (runner.Services.GetService(typeof(IAgentEvents)) is not IAgentEvents events)
    {
      return;
    }

    AgentEventForwarder forwarder = new(SendAgentEventAsync);
    _rootEventLease ??= events.Subscribe(forwarder);
  }

  /// <summary>The ROOT container's event-forwarder lease (issue #253 B3): one per host,
  ///     attached with the root runner.</summary>
  private IDisposable? _rootEventLease;

  /// <summary>The ROOT container's steering inbox, resolved once from the runner's own
  ///     services. Null when this host serves no root conversation (a child-only host) or
  ///     the container has no inbox registered — both are ordinary, not faults.</summary>
  private IAgentInbox? ResolveRootInbox()
  {
    lock (_rootHostGate)
    {
      if (_rootInboxResolved)
      {
        return _rootInbox;
      }
    }

    // The runner is built lazily on the first turn; resolving here would race that build,
    // so the resolve is retried until it succeeds. A host with no bound session answers
    // null forever, which is the honest 'nothing to steer'.
    if (_rootHost is not { } runner)
    {
      return null;
    }

    // The root container's event stream is the only place its drain fact is published
    // (issue #253 B3), so the forwarder attaches the moment the runner exists.
    AttachRootEventForwarder(runner);
    IAgentInbox? resolved = runner.Services.GetService(typeof(IAgentInbox)) as IAgentInbox;
    lock (_rootHostGate)
    {
      _rootInbox = resolved;
      _rootInboxResolved = resolved is not null;
    }

    return resolved;
  }

  /// <summary>Delivers one steering message to an AGENT running in this host (issue #330).
  ///     <para>THE AGENT ID IS THE ADDRESS. A launched host serves exactly ONE agent, so the id
  ///     is already the whole of the address - which is why this path needs no turn identity,
  ///     unlike <see cref="DeliverToRootTurn"/>. A chain step runs as a child run and never
  ///     populates the root-turn registry, so a steer addressed at its turn id found no live
  ///     turn and was dropped; there was no turn id to find in the first place.</para>
  ///     <para>DELIVERY GOES THROUGH THE AGENT'S OWN MAILBOX, the same
  ///     <see cref="IAgentMailbox.Deliver"/> the root case uses, resolved from the leaf
  ///     executor that started the run - the box its loop actually drains at its next safe
  ///     point.</para>
  ///     <para>EVERY STEER IS ANSWERED, and the answer is the point of the path: the human typed
  ///     the message, so a mailbox that refuses (full, or the run already settled) must say so
  ///     in a typed code the app renders. A silent drop is indistinguishable from a slow agent.
  ///     The acceptance fact is published on the same condition - on acceptance, never on
  ///     send - so the tab's unread badge counts exactly what the agent has not read yet.
  ///     </para></summary>
  private async Task HandleAgentSteerAsync(TransportEnvelope envelope)
  {
    AgentSteerCommand? command;
    try
    {
      command = JsonSerializer.Deserialize<AgentSteerCommand>(envelope.Json);
    }
#pragma warning disable CA1031 // Named decision: a malformed payload is a PEER fault, never a host crash.
    catch (Exception)
#pragma warning restore CA1031 // Do not catch general exception types
    {
      return; // unaddressable: a request carrying no agent id cannot be answered
    }

    if (command is null || command.AgentId == Guid.Empty)
    {
      return; // unaddressable, the same contract the root steer honors
    }

    AgentId agentId = new(command.AgentId);
    Guid messageId = command.MessageId == Guid.Empty ? Guid.NewGuid() : command.MessageId;
    // The box comes from the CHILD CONTAINER's leaf executor, which is the one that started
    // the run and therefore owns the mailbox the run's loop drains. A null box means this host
    // runs no such agent ITSELF - which is not the same as the agent having no mailbox: this
    // host may have LAUNCHED it into a host of its own, and that child's connection is the only
    // one that reaches it (issue #330 review F3).
    IAgentInbox? inbox = _leafInboxes.TryGetValue(command.AgentId, out Func<AgentId, IAgentInbox?>? resolve)
        ? resolve(agentId)
        : null;
    if (inbox is not IAgentMailbox mailbox)
    {
      // FORWARD BEFORE REFUSING. Under the chain model an agent started by a step runs in a
      // nested host this one launched, so the app's steer arrives HERE and the mailbox lives
      // there. The orchestration seam holds that child's wire runtime, so it is asked first; a
      // typed refusal from it is the honest answer, and it is what the app renders.
      Result<bool> forwarded = await ForwardSteerToLaunchedAgentAsync(agentId, command.Text, messageId)
          .ConfigureAwait(false);
      await SendAsync("agent-steer-ack", JsonSerializer.Serialize(forwarded.IsSuccess
          ? new AgentSteerAck(command.AgentId)
          : new AgentSteerAck(command.AgentId, forwarded.Error.Code, forwarded.Error.Message)))
          .ConfigureAwait(false);
      return;
    }

    Result<bool> accepted = mailbox.Deliver(new PendingMessage(command.Text, DateTimeOffset.UtcNow,
        command.Sender, messageId));
    PublishAgentSteerDelivered(command.AgentId, accepted, messageId);
    await SendAsync("agent-steer-ack", JsonSerializer.Serialize(accepted.IsSuccess
        ? new AgentSteerAck(command.AgentId)
        : new AgentSteerAck(command.AgentId, accepted.Error.Code, accepted.Error.Message)))
        .ConfigureAwait(false);
  }

  /// <summary>Asks this host's orchestration seam to deliver a steer to an agent it LAUNCHED into
  ///     a host of its own (issue #330 review F3).
  ///     <para>WHY THE ORCHESTRATION SEAM: it holds one wire runtime per agent it launched, each
  ///     attached to that agent's own host, so it is the only object in this process that can
  ///     reach a nested host's mailbox. A host that answered NotRunning instead would be telling
  ///     the app the agent has no mailbox, which is false.</para>
  ///     <para>THE FALLBACK IS A TYPED REFUSAL, never silence: a container that wired no
  ///     orchestration seam (a test rig) and an agent it never launched both answer NotRunning,
  ///     which is exactly what the app's cell renders.</para></summary>
  /// <param name="agentId">The agent to steer.</param>
  /// <param name="text">The message text.</param>
  /// <param name="messageId">The identity the app pinned its echo under.</param>
  /// <returns>The nested host's answer, or the typed refusal.</returns>
  private async Task<Result<bool>> ForwardSteerToLaunchedAgentAsync(AgentId agentId, string text,
      Guid messageId)
  {
    Result<IAgentRuntime> orchestration = await ResolveOrchestrationRuntimeAsync().ConfigureAwait(false);
    if (orchestration.IsSuccess)
    {
      Result<bool> forwarded = await orchestration.Value.SteerAgentAsync(agentId, text, messageId)
          .ConfigureAwait(false);
      if (forwarded.IsSuccess || forwarded.Error.Code != RuntimeErrors.SteeringUnavailable)
      {
        return forwarded;
      }
    }

    // THE ROOT CONTAINER IS THE ONE THAT LAUNCHED IT. A host's orchestration seam launches the
    // agent into a host of its own, and the ROOT conversation's container is the object holding
    // that child's connection - a container built here would hold none, so asking it would report
    // no route for an agent that is running. The root runner already resolves its container, so
    // this costs no build.
    RootRunHost? rootHost = await ResolveRootHostAsync().ConfigureAwait(false);
    if (rootHost?.Services.GetService(typeof(IAgentRuntime)) is IAgentRuntime owner)
    {
      Result<bool> owned = await owner.SteerAgentAsync(agentId, text, messageId).ConfigureAwait(false);
      if (owned.IsSuccess || owned.Error.Code != RuntimeErrors.SteeringUnavailable)
      {
        return owned;
      }
    }

    return Result.Failure<bool>(new DomainError(MailboxErrors.NotRunning,
        "the agent has no live run in its host, so there is no mailbox to steer."));
  }

  /// <summary>This host's own container, built on demand, so the orchestration seam it registers
  ///     can be asked which agents it launched. A container that cannot be built is a named
  ///     failure the steer answers with, never an escaping fault on the serve loop.</summary>
  /// <returns>The container, or the reason it could not be built.</returns>
  private Task<Result<IAgentRuntime>> ResolveOrchestrationRuntimeAsync()
  {
    lock (_rootHostGate)
    {
      _orchestrationBuild ??= BuildOrchestrationRuntimeAsync();
      return _orchestrationBuild;
    }
  }

  /// <summary>The one build attempt for <see cref="ResolveOrchestrationRuntimeAsync"/>.</summary>
  /// <returns>The orchestration seam, or the typed reason it is unavailable.</returns>
  private Task<Result<IAgentRuntime>> BuildOrchestrationRuntimeAsync()
  {
    try
    {
      return Task.FromResult(Result.Success(SessionHost.Create(settingsPath, databasePath).Runtime));
    }
#pragma warning disable CA1031 // Named decision: a container fault is a typed refusal, not a host crash.
    catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
    {
      return Task.FromResult(Result.Failure<IAgentRuntime>(new DomainError("HostUnavailable",
          "this host could not resolve its orchestration runtime: " + HostFault.Describe(ex))));
    }
  }

  /// <summary>The lazily built orchestration-seam result (issue #330). Shared so one steer does not
  ///     rebuild the container, and so a build failure is reported once rather than per envelope.
  ///     </summary>
  private Task<Result<IAgentRuntime>>? _orchestrationBuild;

  /// <summary>Publishes the AGENT STEER ACCEPTANCE fact (issue #330) on the container that owns
  ///     the agent, which the forwarder already carries to the app.
  ///     <para>THE SAME RULE AS THE ROOT PATH: published on ACCEPTANCE, never on send, so a
  ///     refused post increments nothing. The owner id is the AGENT's own id, because that is
  ///     what a cell's badge subscribes with - publishing under the root session's id would
  ///     raise a count on the tab while the message belongs to one cell in it.</para>
  ///     <para>THE DRAIN FACT NAMES THE SAME ID, which is what clears the count and releases
  ///     the app's pinned echo: the agent loop publishes <see cref="MailboxDrainedEvent"/> at
  ///     its own safe points, already forwarded on this stream.</para></summary>
  private void PublishAgentSteerDelivered(Guid agentId, Result<bool> accepted, Guid messageId)
  {
    if (!accepted.IsSuccess
        || !_leafServices.TryGetValue(agentId, out IServiceProvider? services)
        || services.GetService(typeof(IAgentEvents)) is not IAgentEvents events)
    {
      return; // refused posts raise nothing; no stream means nothing to publish on
    }

    events.Publish(new MessageDeliveredEvent(new AgentId(agentId), DateTimeOffset.UtcNow,
        "agent-steer", System.Text.Encoding.UTF8.GetByteCount("steer"), messageId));
  }

  /// <summary>Records the container that owns one agent run, so the steer path can resolve that
  ///     agent's own mailbox and event stream. Registered when the run starts and removed with
  ///     the run, so a steer to a settled agent finds nothing and answers
  ///     <c>AgentNotRunning</c> instead of delivering into a closed box.</summary>
  private void AttachAgentContainer(Guid recordId, SessionHost host)
      => AttachAgentSteering(recordId, host.LocalRunner.InboxFor, host.Services);

  /// <summary>Registers a live agent run's mailbox resolver and container the way
  ///     <see cref="RunChildAsync"/> does, so the wire tests can drive the production steer
  ///     delivery path without a full provider stack — the same seam shape
  ///     <see cref="AttachActiveChild"/> and <see cref="AttachRootRun"/> provide for their own
  ///     paths.</summary>
  /// <param name="recordId">The agent's id, which is the steer address.</param>
  /// <param name="inboxFor">Resolves that agent's own mailbox.</param>
  /// <param name="services">The container whose event stream carries the acceptance fact.</param>
  public void AttachAgentSteering(Guid recordId, Func<AgentId, IAgentInbox?> inboxFor, IServiceProvider services)
  {
    ArgumentNullException.ThrowIfNull(inboxFor);
    ArgumentNullException.ThrowIfNull(services);
    _leafInboxes[recordId] = inboxFor;
    _leafServices[recordId] = services;
  }

  /// <summary>Registers a live child run the way RunChildAsync does (a cancellable CTS
  ///     in the active set) together with the record's parent link and the CHILD
  ///     CONTAINER's runtime — the runtime whose internal CTS is the run's ACTUAL
  ///     cancellation token, so interrupt dispatch can enact through it. Tests may attach
  ///     rigs the same way they attach delivery registries.</summary>
  public void AttachActiveChild(Guid recordId, CancellationTokenSource cts, IAgentRuntime runtime)
  {
    _active[recordId] = cts;
    _runtimes[recordId] = runtime;
  }

  /// <summary>Registers the ROOT runner the server dispatches 'root-turn' envelopes to:
  ///     tests drive the real dispatch path over a real pipe with a scripted runner, without
  ///     building a full provider stack. Production resolves its runner from the host's own
  ///     container (<see cref="ResolveRootHostAsync"/>).</summary>
  public void AttachRootRun(RootRunHost runner)
  {
    ArgumentNullException.ThrowIfNull(runner);
    lock (_rootHostGate)
    {
      _rootHost = runner;
      // A runner attached here answers every turn, so the "no root runner" reason
      // (and any earlier one) no longer applies.
      _rootHostFailure = null;
      // Pre-completing the build task is the latch: every later resolve shares it and no
      // caller can observe a half-built state.
      _rootHostBuild = Task.FromResult<RootRunHost?>(runner);
    }

    // The same rule the production build honors: the forwarder attaches when the runner
    // EXISTS, never on the first steer. A rig that skipped this would prove the plan-change
    // forwarding works only for a host somebody happened to steer.
    AttachRootEventForwarder(runner);
  }

  /// <summary>Observation seam for tests: the runner resolution the dispatch path uses, so a
  ///     concurrency test can drive the LATCH directly. Production reaches it through
  ///     <see cref="HandleRootTurnAsync"/>; the seam exists because building a real provider
  ///     stack costs seconds and the property under test is the latch, not the container.</summary>
  public Task<RootRunHost?> ResolveRootHostForTest() => ResolveRootHostAsync();

  /// <summary>Registers a live ROOT turn's cancellation source the way
  ///     <see cref="HandleRootTurnAsync"/> does, so a test can exercise the scoped
  ///     root-turn interrupt over a real pipe without running a whole agent turn.</summary>
  public void RegisterRootTurn(string turnId, CancellationTokenSource cts)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(turnId);
    ArgumentNullException.ThrowIfNull(cts);
    _rootTurns[turnId] = cts;
  }

  /// <summary>Observation seam for tests: the cancellation token of one active child's
  ///     run, or null when the host runs no such child.</summary>
  public CancellationToken? ActiveToken(Guid recordId)
      => _active.TryGetValue(recordId, out CancellationTokenSource? cts) ? cts.Token : null;

  /// <summary>Interrupt dispatch. A NULL record id is the legacy blanket cancel: every
  ///     active CTS in the host. A NON-NULL id is a SUBTREE-ROOT interrupt (task 1,
  ///     scoped stop): interrupt that id and every ACTIVE descendant through the child
  ///     containers' OWN runtimes — the run's real cancellation token lives there; the
  ///     server's bookkeeping CTSs are waiter tokens only and are deliberately left
  ///     alone so the real Interrupted outcome reaches the app as a settle envelope.
  ///     Deepest-first so parents observe children settling before their own teardown
  ///     (the in-process runtime's InterruptSubtree contract). The walk covers only ids
  ///     the host actively runs, so another session's children — whose ancestry never
  ///     reaches this root — are untouched.</summary>
  private void HandleInterrupt(TransportEnvelope envelope)
  {
    InterruptCommand? command = JsonSerializer.Deserialize<InterruptCommand>(envelope.Json);

    // A SUPPLIED TurnId MAKES THIS INTERRUPT SCOPED, and it must RETURN here. A root turn
    // has no record id, so a root-turn stop arrives with RecordId null - which is exactly
    // the shape the blanket branch below treats as 'cancel everything'. Falling through
    // would cancel every child run in the host, INCLUDING OTHER SESSIONS' CHILDREN, which
    // contradicts this method's own contract and the FR-C6 scoped-teardown rule. The stop
    // button sends the subtree interrupt and this root-turn interrupt as TWO envelopes, so
    // each one does exactly its own job.
    if (command!.TurnId is { Length: > 0 } turnId)
    {
      if (_rootTurns.TryGetValue(turnId, out CancellationTokenSource? turnCts))
      {
        turnCts.Cancel();
      }

      return;
    }

    if (command.RecordId is { } root)
    {
      // ONE AGENT, ONE RUN (issue #334): the stop names the agent it stops. The descendant
      // walk it used to perform followed the parent-child link, and there is no link, so the
      // target set is exactly the named id when this host is running it.
      List<Guid> targets = [.. _active.Keys.Where(activeId => activeId == root)];
      foreach (Guid id in targets)
      {
        // Enactment: cancel the run's REAL token through the child container's own
        // runtime — the bookkeeping CTS only ends the settle WAIT, so cancelling it
        // alone would leave the run executing (the fix-round-1 finding). It is
        // deliberately NOT cancelled here: a cancelled waiter token makes
        // WhenSettledAsync return a bare Cancelled failure and the run's real
        // Interrupted outcome would never be forwarded to the app as a settle
        // envelope. The run settles itself, completing the wait naturally.
        if (_runtimes.TryGetValue(id, out IAgentRuntime? runtime))
        {
          runtime.Interrupt(new AgentId(id));
        }
      }
    }
    else
    {
      foreach (CancellationTokenSource cts in _active.Values)
      {
        cts.Cancel();
      }
    }
  }

  /// <summary>Enacts a resume-after-settle (issue #305). The run goes through the SAME leaf
  ///     executor a start uses, so the resumed agent keeps its persisted transcript, anchor, and
  ///     grants and increments its attempt count — resume means resume, never restart. Its settle
  ///     is forwarded on the same envelope a start's settle uses, so the app awaits it identically.
  ///     <para>A resume for an id this host does not own answers a typed error rather than
  ///     starting anything: the app resolves ownership before sending, and a host that guessed
  ///     would run an agent nobody is watching.</para></summary>
  private async Task HandleResumeAsync(TransportEnvelope envelope)
  {
    ResumeCommand? command = JsonSerializer.Deserialize<ResumeCommand>(envelope.Json);
    if (command is null)
    {
      return;
    }

    Guid recordId = command.RecordId;
    CancellationTokenSource cts = new();
    _active[recordId] = cts;
    try
    {
      SessionHost host = SessionHost.Create(settingsPath, databasePath);
      Result<AgentRecord> loaded = await host.Store.GetAsync(new AgentId(recordId), CancellationToken.None).ConfigureAwait(false);
      if (!loaded.IsSuccess)
      {
        await SendAsync("error", JsonSerializer.Serialize(new HostError(recordId, "NotFound",
            "record not found in the shared database."))).ConfigureAwait(false);
        return;
      }

      _runtimes[recordId] = host.LocalRunner;
      AttachAgentContainer(recordId, host);

      Result<AgentId> resumed = await host.LocalRunner.Resume(new AgentId(recordId), command.Message, CancellationToken.None).ConfigureAwait(false);
      if (!resumed.IsSuccess)
      {
        await SendAsync("error", JsonSerializer.Serialize(new HostError(recordId, resumed.Error.Code,
            resumed.Error.Message))).ConfigureAwait(false);
        return;
      }

      if (BuildAgentWatchdog(host, loaded.Value.Id) is { } watchdog)
      {
        watchdog.Start();
      }

      AttachEventForwarder(host, recordId);
      Result<AgentRunOutcome> outcome = await host.LocalRunner.WhenSettledAsync(new AgentId(recordId), cts.Token).ConfigureAwait(false);
      if (outcome.IsSuccess)
      {
        await SendAsync("settle", JsonSerializer.Serialize(new SettleNotice(recordId,
            outcome.Value.Status.ToString(), outcome.Value.Reason?.ToString(), outcome.Value.Report))).ConfigureAwait(false);
      }
    }
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
    {
      // Named decision (CA1031): the host is an isolation boundary — any fault becomes a
      // well-formed error envelope, never a host crash.
      await SendAsync("error", JsonSerializer.Serialize(new HostError(recordId, "HostFault", ex.Message))).ConfigureAwait(false);
    }
#pragma warning restore CA1031 // Do not catch general exception types
    finally
    {
      if (_eventLeases.TryRemove(recordId, out IDisposable? lease))
      {
        lease.Dispose();
      }

      _ = _active.TryRemove(recordId, out _);
      _ = _runtimes.TryRemove(recordId, out _);
      _ = _leafInboxes.TryRemove(recordId, out _);
      _ = _leafServices.TryRemove(recordId, out _);
      await SendLiveSetAsync().ConfigureAwait(false);
    }
  }

  /// <summary>Declares the host's live child set to the app (R3.2's exact orphan
  ///     resolution input). Called on connect and after every start/settle mutation.</summary>
  private async Task SendLiveSetAsync()
      => await SendAsync("declare", JsonSerializer.Serialize(new DeclareCommand([.. LiveIds()]))).ConfigureAwait(false);

  /// <summary>Re-attach (R3.1): swaps in the app's NEW connection so settles for
  ///     children that kept running during the app's absence reach it again.
  ///     Single-connection by design; the old transport is closed first.</summary>
  public void AttachTransport(NamedPipeChildTransport fresh)
  {
    NamedPipeChildTransport? stale = Interlocked.Exchange(ref _transport, fresh);
    if (stale is not null)
    {
      _ = Task.Run(async () => await stale.DisposeAsync().ConfigureAwait(false));
    }
  }

  /// <summary>Sends one envelope to the app. A send on a connection that has gone away is
  ///     NOT a fault (issue #274): the host now serves exactly one connection and exits when
  ///     it drops, so a write racing that drop is the ordinary end of service. Unguarded, it
  ///     escaped the entry point as an unhandled exception and the process died on a crash
  ///     path instead of exiting cleanly - and an unobserved fault here would also fail a
  ///     child's settle for a reason the child had nothing to do with.</summary>
  private async Task SendAsync(string kind, string json)
      => _ = await SendMeasuredAsync(kind, json).ConfigureAwait(false);

  /// <summary>Sends one envelope, MEASURING it first. A frame larger than the seam admits is
  ///     refused here, before any byte reaches the wire: a partial frame would desynchronize the
  ///     peer's stream, and that connection is what every later turn needs. The failure comes
  ///     back for a caller that can answer it; a send on a gone connection is logged and returns
  ///     null, because no answer could travel.</summary>
  private Task<DomainError?> SendMeasuredAsync(string kind, string json)
  {
    TransportEnvelope envelope = new(kind, json, Interlocked.Increment(ref _sequence));
    int frameBytes = TransportFraming.MeasureBytes(envelope);
    return frameBytes > TransportFraming.MaxFrameBytes
        ? Task.FromResult<DomainError?>(PayloadTooLarge(frameBytes))
        : WriteAsync(envelope);
  }

  /// <summary>The write itself.
  ///     <para>THE WRITE IS UNBOUNDED. <see cref="SendAsync"/> passes NO cancellation token:
  ///     a peer that stops reading blocks this call indefinitely, and because a root-turn event
  ///     is awaited inline from the delta callback it stalls the provider's stream read and the
  ///     turn with it. Bounding it needs a token threaded through the whole transport write
  ///     path, which is a transport-level change, not a host-side one.</para></summary>
  private async Task<DomainError?> WriteAsync(TransportEnvelope envelope)
  {
    NamedPipeChildTransport? transport = _transport;
    if (transport is null)
    {
      return null; // no app attached: the connection this host serves is gone
    }

#pragma warning disable CA1031 // Named decision: a dropped connection is the end of service, not a fault.
    try
    {
      await transport.SendAsync(envelope).ConfigureAwait(false);
    }
    catch (Exception ex) when (ex is IOException or ObjectDisposedException or TransportClosedException)
    {
      Console.Error.WriteLine("send-on-closed-connection: " + ex.Message);
    }
#pragma warning restore CA1031
    return null;
  }

  /// <summary>The answer a turn reads when one of its own frames is too large for the seam. The
  ///     frame was never written, so the connection and the session survive it.</summary>
  private static DomainError PayloadTooLarge(int frameBytes)
      => new(RootTurnPayloadTooLargeCode,
          "the " + frameBytes + "-byte frame this turn produced exceeds the "
          + TransportFraming.MaxFrameBytes + "-byte seam limit; it was not sent, and the "
          + "connection is intact.");

  /// <summary>Sends one root-turn event and returns the failure the caller can ANSWER.</summary>
  private Task<DomainError?> SendRootTurnEventAsync(RootTurnEvent evt)
      => SendMeasuredAsync("root-turn-event", RootTurnProtocol.SerializeEvent(evt));

  /// <summary>Puts one event of a live turn on the wire, holding the turn's answer to whichever
  ///     frame its own size made unsendable.
  ///     <para>A MID-TURN REFUSAL BECOMES THE TURN'S OUTCOME. The successful answer could not
  ///     travel either (it is the same turn, the same payload shape), so the settle the app reads
  ///     is the refusal that names the frame and the limit. The turn keeps running to its end,
  ///     and the host keeps its gate, its settle loop and every later turn.</para></summary>
  private void EmitRootTurnEvent(RootTurnEvent evt, TurnSendFailure refusal)
  {
    if (string.Equals(evt.Kind, "settled", StringComparison.Ordinal)
        && refusal.Current is { } latched)
    {
      evt = evt with { Payload = "Error [" + latched.Code + "]: " + latched.Message };
    }

    if (SendRootTurnEventAsync(evt).GetAwaiter().GetResult() is { } failed)
    {
      refusal.Record(failed);
    }
  }

  /// <summary>The one unsendable-by-size frame a turn produced, latched so the turn's answer can
  ///     become that refusal. Written from the turn's own thread and the heartbeat's.</summary>
  private sealed class TurnSendFailure
  {
    private DomainError? _refusal;

    public DomainError? Current => Volatile.Read(ref _refusal);

    public void Record(DomainError refusal)
        => _ = Interlocked.CompareExchange(ref _refusal, refusal, null);
  }
}

public sealed record HostError(Guid RecordId, string Code, string Message);
