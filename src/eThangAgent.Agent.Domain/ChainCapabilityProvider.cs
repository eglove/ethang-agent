using System.Globalization;
using System.Text.Json;
using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain;

/// <summary>The git seam a chain creation asks whether the workspace is a repository, makes a
///     group member's checkout through, and the directory it asks both of. The facts travel
///     together because none of them answers anything alone.</summary>
/// <param name="Worktrees">The worktree operations; listing succeeds only inside a
///     repository.</param>
/// <param name="Root">The workspace directory.</param>
/// <param name="Provisioner">Creates a group member's checkout, or null when the host wired
///     none - a group member then cannot start and the refusal says so.</param>
public sealed record ChainWorkspaceGit(IGitWorktreeAccess Worktrees, string Root,
    IWorktreeProvisioner? Provisioner = null);

/// <summary>The model-facing door over the chain record (issue #313 D6): one action,
///     <c>create</c>, which converts a plan into a chain and starts step 1.
///     <para>WHY HERE AND NOT ON THE PLAN PROVIDER (D6): putting it on the Plan provider
///     would make the Plan Domain reference the Agent Domain, and the chain record is
///     Agent-domain surface anyway. A plan stays a plan; converting it is an Agent-domain
///     act that READS a plan.</para>
///     <para>THE TRANSITION IS EXPLICIT, NEVER IMPLICIT (D1): a plan can exist indefinitely
///     without becoming a chain - a design artifact someone is still arguing about - so
///     something must state 'execute this'. This action is that statement.</para>
///     <para>IT REFUSES RATHER THAN GUESSING (D4). Every refusal is a typed code naming what
///     to fix: a plan with no executable steps, a position the plan does not have, two roles
///     for one step, an unreadable plan, a session that is itself a chain step (D9). A chain
///     that cannot run is never created.</para>
///     <para>THE CREATING SESSION IS NOT THE OWNER (D5). Creation claims step 1 for a
///     session that does not exist yet, starts it through
///     <see cref="IChainStartPort"/>, and reassigns the claim to the real id. The creating
///     session may close the moment it returns.</para></summary>
/// <param name="chains">The chain application service.</param>
/// <param name="plans">Reads the plan a chain would execute.</param>
/// <param name="start">Starts step 1's session.</param>
/// <param name="sessionId">The creating session's id, resolved LAZILY: the composition
///     passes the session's persisted root id, and a child's create must stamp the owning
///     ROOT session rather than the child (the Plan provider's precedent).</param>
/// <param name="clock">The clock the claim window is measured against.</param>
/// <param name="hooks">The optional collaborators, or null when the host wired none of them.
///     A record rather than more parameters: each is null-able and absent for a different
///     reason, and a container with no shell wires none of them.</param>
public sealed class ChainCapabilityProvider(ChainService chains, IChainPlanSource plans,
    IChainStartPort start, Func<string?> sessionId, TimeProvider clock,
    ChainProviderHooks? hooks = null)
    : ICapabilityProvider
{
  public const string ProviderId = "chain";

  /// <summary>The action ids this provider exposes, without constructing it - the grant
  ///     surface reads these at composition time, where resolving the provider itself would
  ///     re-enter its singleton.
  ///     <para>THE ACTION IS <c>start</c>, NOT <c>create</c>. Capability action names are
  ///     GLOBALLY unique (the registry dispatches by bare name), the Plan provider already
  ///     owns <c>create</c>, and the collision is a startup failure rather than a shadowing.
  ///     <c>start</c> is also the truer name: the action does not merely write a record, it
  ///     converts a plan into a chain AND starts step 1.</para></summary>
  public static readonly string[] ActionNames =
      ["start", "resume-parked", "repair", "abandon", "judge", "refine"];

  private const string IdParam = "id";
  private const string PlanIdParam = "planId";
  private const string StepsParam = "steps";
  private const string ReasonParam = "reason";
  private const string PositionParam = "position";
  private const string RoleParam = "role";
  private const string GroupParam = "group";
  private const string ImplementRole = "implement";
  private const string RefineRole = "refine";
  private const string ReviewRole = "review";
  private const string VerdictParam = "verdict";
  private const string FindingsParam = "findings";
  private const string TextParam = "text";
  private const string CitationParam = "citation";
  private const string PassVerdict = "pass";
  private const string FailVerdict = "fail";

  private static readonly HashSet<string> StepAllowed =
      [with(StringComparer.Ordinal), PositionParam, RoleParam, GroupParam];

  private readonly ChainService _chains = chains ?? throw new ArgumentNullException(nameof(chains));
  private readonly IChainPlanSource _plans = plans ?? throw new ArgumentNullException(nameof(plans));
  private readonly IChainStartPort _start = start ?? throw new ArgumentNullException(nameof(start));
  private readonly Func<string?> _sessionId = sessionId ?? throw new ArgumentNullException(nameof(sessionId));
  private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
  private readonly ChainWorkspaceGit? _workspaceGit = hooks?.WorkspaceGit;
  private readonly ChainRecoveryActions? _recovery = hooks?.Recovery;
  private readonly ChainReviewService? _reviews = hooks?.Reviews;
  private readonly ChainVerdictActions? _verdicts = hooks?.Verdicts;
  private readonly ChainRefineActions? _refinements = hooks?.Refinements;

  public string Id => ProviderId;

  public IReadOnlyList<ActionDescriptor> Actions { get; } =
  [
      new("start", "Convert a plan into a chain and start its first step.",
            """
            Converts an existing plan into a chain the HARNESS executes: it claims step 1, starts a session for it seeded with the rendered brief, and returns. No session decides when the next step begins - completing a step is what advances the chain.
            A plan does NOT become a chain on its own. This action is the explicit statement 'execute this', so a plan can stay a design artifact indefinitely.
            'steps' names which plan steps execute and in what role. Only steps you name become chain steps, so design and informational steps are simply left out. Roles are exactly implement | refine | review; a step that names none is an implementer step. A role decides what a step's session is asked to do, never which model it runs on: every step's session runs on the model the workspace has selected.
            A REFINE step makes the plan executable: it reads the plan, resolves what is ambiguous, and sharpens each remaining step until it states what must be observably true. It advances into implementation and returns no verdict.
            A REVIEW step judges work that was already built: it records pass or fail with cited findings through chain.judge, and the harness acts on that verdict - a pass starts what follows, a fail reopens the judged step for a fix session seeded with the findings, and a step sent back three times parks the chain. A review step cannot fix what it reviews.
            'group' marks a step as a member of a parallel group: every member of one group starts at the same moment and runs in its own git worktree, and nothing after the group starts until every member has settled. A group needs at least two members, may not contain a refine step, and must be followed immediately by a step with no group - that next step is the RECONCILER, which merges the members' branches into the workspace checkout. The workspace must be a git repository to declare a group (ChainGroupNeedsRepository). Refusals: ChainGroupTooSmall, ChainGroupRefineMember, ChainGroupReconcilerMissing, ChainReconcilerNotAdjacent, ChainGroupNeedsRepository.
            Validation is total and refuses before anything is created: a plan with no executable step (ChainNoExecutableSteps), a position the plan does not have (ChainStepMissing), a position the plan already records Done or Skipped (ChainStepAlreadyDone), nothing left to execute (ChainNothingToExecute), one position declared with two roles (ChainStepRoleConflict), an unreadable plan (ChainPlanUnreadable).
            A SESSION EXECUTING A CHAIN STEP MAY START ANOTHER CHAIN over positions AFTER the one it holds, which is how one step hands the rest of the work on. It is refused only when the new chain would take a position it already holds or an earlier one (ChainStepCannotCreateChain), because one session cannot own two cursors over the same step.
            Output contract:
            [chain] created #<id> from plan #<planId> v<version>: <n> step(s), step 1 started as session <sessionId>
            The creating session may close immediately; the chain is unaffected.
            """,
            [
                new ActionParameter(PlanIdParam, ActionParameterTypes.IntegerType, "Required. The plan to execute, >= 1."),
                new ActionParameter(StepsParam, "Array", "Optional. The steps to execute: [{ 'position' (required, >= 1), 'role' (optional: implement|refine|review, default implement), 'group' (optional parallel group id, >= 1) }]. Omit to execute every plan step that is NOT already Done or Skipped, as an implementer step. A settled position is never re-executed: naming one is refused with ChainStepAlreadyDone, and omitting 'steps' on a plan with nothing left is refused with ChainNothingToExecute."),
            ],
            [PlanIdParam]),
      // THE ACTION IS 'resume-parked', NOT 'resume'. Capability action names are GLOBALLY
      // unique (the registry dispatches by bare name), and agent.resume already owns 'resume' -
      // the collision is a startup failure rather than a shadowing. The name is also the truer
      // one: this resumes a CHAIN that is parked, not a session.
      new("resume-parked", "Resume a parked chain: un-park it, re-arm the step that stopped it, and start what it can.",
            """
            A PARKED CHAIN DOES NOT MOVE ON ITS OWN. It is waiting for a human, and until this action existed the only thing a human could do was open the stopped session and steer it - which does nothing for a chain parked because a step's attempt budget was spent, or because an act on the universal floor was refused. Those chains stayed parked forever.
            This action is the exit. It un-parks the chain, puts the step the park named back to Pending with a fresh attempt budget, clears any invalidation markers, and starts a new session for the first available step. The new session gets the same brief a chain step always gets, and the chain then advances exactly as it always does - completing that step moves the cursor.
            A resumed step gets a FRESH session rather than a resumed one: the step's previous session failed, or never started, or its transcript is not what the work should continue from. Everything the chain learned is still on the record and in the plan.
            Output contract:
            [chain] resumed #<id>: re-armed step <position>, started step <position> as session <sessionId>
            Either half may be absent: 're-armed nothing (the park named no step)' when the chain parked without a position, and 'started nothing (no step was available)' when nothing could begin.
            Errors: InvalidActionInput (bad params), ChainNotFound, ChainNotParked (the chain is not parked, so there is nothing to resume), and whatever the launch refused (TabClosed, BriefUnsupported, SessionLaunchFailed) - in which case the chain is un-parked with the step available, and calling this again retries the launch.
            """,
            [new ActionParameter(IdParam, ActionParameterTypes.IntegerType, "Required. The chain to resume, >= 1.")],
            [IdParam]),
       // THE EXIT A STUCK CHAIN OTHERWISE DOES NOT HAVE. Abandoned is terminal and ungated in the
       // domain, and until this action existed nothing could reach it: resume-parked refuses a
       // chain that is Running, and no session can complete a step it does not hold - so a chain
       // whose claim was stranded was unrecoverable by any surface.
       // THE EXIT FOR A CHAIN THAT IS RUNNING AND GOING NOWHERE. resume-parked refuses it (it is
       // not parked) and no session can complete a step it does not hold, so without this the only
       // move was abandon - which throws the work away. Reading the record and working out what
       // happened is exactly the investigation a chain should not require.
       new("repair", "Repair a chain that cannot move on its own: start what is available, complete a finished chain, or park a blocked one.",
             """
             A RUNNING CHAIN IS SUPPOSED TO MOVE BY ITSELF: a session completes a step and the harness starts the next one. When no session holds the step the cursor would start, nothing will ever complete it, and the chain sits Running forever - indistinguishable from one that is working.
             This action reads the chain record and does the one thing it needs:
             - a step is available to start: claim it and start a session, exactly as the advance would
             - every step is Done or Skipped but the chain still says Running: mark it Completed, because the work finished and the last write did not land
             - the chain is blocked on a step that is Failed or Parked: park the chain, naming every step that cannot settle by itself. A parked chain is something chain.resume-parked and chain.abandon can both act on.
             It REFUSES a chain that does not need repairing, by name: ChainNotRunning when the chain is Parked, Completed or Abandoned, and ChainAlreadyMoving when a live session holds a step (its completion is what advances the chain, and a second session would duplicate the work).
             Output contract:
             [chain] repaired #<id>: started step <position> as session <sessionId>
             [chain] repaired #<id>: marked it Completed (every step had settled)
             [chain] repaired #<id>: parked at step <position> - <reason>
             Errors: InvalidActionInput (bad params), ChainNotFound, ChainNotRunning, ChainAlreadyMoving, RepairUnsupported (this host cannot start a session), and whatever the launch refused.
             """,
             [new ActionParameter(IdParam, ActionParameterTypes.IntegerType, "Required. The chain to repair, >= 1.")],
             [IdParam]),
       new("abandon", "Drop a chain: mark it Abandoned with the reason, and stop executing it.",
             """
             Drops the chain. Abandoned is terminal and FREEZES the record: no step can be claimed, settled, or reopened afterwards, and the chain no longer advances.
             This is the honest exit for work that is being dropped rather than finished, and it is the only move available to a chain that cannot advance and is not parked - resume-parked refuses a Running chain, and a step held by a session that does not exist cannot be completed by anyone.
             The reason is REQUIRED and is recorded on the chain, because a chain marked Abandoned with no explanation cannot be told apart from a defect by the next reader.
             Refused on a chain that is already terminal: Completed and Abandoned are both finished, and a chain cannot stop twice - moving it would erase the fact that the work landed.
             Output contract:
             [chain] abandoned #<id>: <reason>
             Errors: InvalidActionInput (bad params), ChainNotFound, and InvalidTransition when the chain is already terminal (the message names which).
             """,
             [
                 new ActionParameter(IdParam, ActionParameterTypes.IntegerType, "Required. The chain to abandon, >= 1."),
                 new ActionParameter(ReasonParam, ActionParameterTypes.StringType, "Required. Why the work is being dropped; recorded on the chain."),
             ],
             [IdParam, ReasonParam]),
      new("judge", "Record an implementation review's verdict on the work this step judges.",
            """
            A review step's verdict IS the work, and recording it MOVES THE CHAIN. This action settles your review step and enacts the verdict in one call, so there is nothing else to do afterwards: do not mark your own step done, and do not start the next step yourself.
            verdict is exactly pass | fail. A pass advances the chain past this review step. A fail reopens the STEP THIS REVIEW JUDGES - the nearest preceding completed step - for a fix session seeded with your findings, so the work is redone rather than patched over. A step sent back three times parks the chain for a human: a disagreement that has survived three rounds is not going to be settled by a fourth.
            findings is an array of { 'text' (what is wrong), 'citation' (a requirement id, file path, test name, or step position) }. Every finding needs a citation - a finding with none is refused, because the fix session has to know where to look. A pass may carry no findings; a fail must carry at least one.
            RECORDING TWICE IS HARMLESS: a second verdict on a step that already settled reports that and moves nothing.
            Output contract:
            [chain] recorded <pass|fail> review for chain #<id> (<n> finding(s)) - <what happened next>
            Errors: InvalidActionInput (bad params), ReviewUnsupported (this host has no review store), ChainReviewNotAReviewStep (this session holds no review step, so its verdict moves no chain), UncitedFinding, ChainNotFound, StorageUnavailable.
            """,
            [
                new ActionParameter(VerdictParam, ActionParameterTypes.StringType, "Required. Exactly pass|fail."),
                new ActionParameter(FindingsParam, "Array", "Required. Findings: [{ 'text' (non-empty), 'citation' (non-empty: a requirement id, file path, test name, or step position) }]. An empty array is legal for a pass and refused for a fail."),
            ],
            [VerdictParam, FindingsParam]),
            new("refine", "Complete a refine step: settle it and let the harness start what follows.",
                  """
                  A REFINE STEP COMPLETES WITH THIS ACTION, not by marking a plan step done. Your plan position carries implementation work that a later step will do, so a Done written there would claim work nobody did - the harness refuses that write and this action is what to use instead.
                  Call it once you believe the plan is executable: every remaining step states what must be observably true when it is done. The action settles your refine step and moves the cursor in one call, so there is nothing else to do afterwards: do not mark a plan step done, and do not start the next step yourself.
                  COMPLETING TWICE IS HARMLESS: a second call on a step that already settled reports that and moves nothing.
                  If the plan cannot be made ready - a requirement contradicts another, or the goal is unachievable as stated - say so in the transcript and stop instead of calling this. The chain parks rather than guessing, and a parked chain is something a human can act on.
                  Output contract:
                  [chain] completed refine for chain #<id>: step <position> settled, and <what happened next>
                  The second half is one of: 'step <n> started as session <sessionId>', 'the chain is complete', or 'nothing was available to start' with the reason.
                  Errors: InvalidActionInput (bad params), RefineUnsupported (this host cannot complete a refine step), ChainRefineNotARefineStep (this session holds no refine step, so the call moves no chain), ChainNotFound.
                  """,
                  [new ActionParameter(IdParam, ActionParameterTypes.IntegerType, "Required. The chain whose refine step you hold, >= 1.")],
                  [IdParam]),
  ];

  public async Task<CapabilityInvocationResult> InvokeAsync(string actionName, string jsonArguments,
      CancellationToken ct = default)
  {
    try
    {
      return actionName switch
      {
        "start" => await CreateAsync(jsonArguments, ct).ConfigureAwait(false),
        "resume-parked" => await ResumeAsync(jsonArguments).ConfigureAwait(false),
        "repair" => await RepairAsync(jsonArguments).ConfigureAwait(false),
        "abandon" => await AbandonAsync(jsonArguments).ConfigureAwait(false),
        "judge" => await JudgeAsync(jsonArguments, ct).ConfigureAwait(false),
        "refine" => await RefineAsync(jsonArguments, ct).ConfigureAwait(false),
        _ => CapabilityInvocationResult.Fail($"Error [UnknownAction]: Unknown action: {actionName}."),
      };
    }
    catch (ChainInputException ex)
    {
      return CapabilityInvocationResult.Fail($"Error [InvalidActionInput]: {ex.Message}");
    }
  }

  /// <summary>Resumes a parked chain through the host's own path: this provider knows the
  ///     record, but only the shell can start a session, so the work is delegated rather than
  ///     re-derived here.
  ///     <para>A PROVIDER WITH NO RESUME PATH REFUSES BY NAME. Reporting 'resumed' while
  ///     starting nothing would leave the chain Running with an available step and no session -
  ///     indistinguishable from the stuck state the action exists to remove.</para></summary>
  private async Task<CapabilityInvocationResult> ResumeAsync(string json)
  {
    Dictionary<string, JsonElement> args = ParseArgs(json, Allowed(IdParam));
    int id = ReqChainId(args);
    return _recovery?.Resume is null
        ? Gutter(new DomainError("ResumeUnsupported",
            "this host cannot start a chain step's session, so the chain was NOT resumed."))
        : await _recovery.Resume(id).ConfigureAwait(false);
  }

  /// <summary>Repairs a chain that cannot move on its own, through the host's own path.
  ///     <para>A PROVIDER WITH NO REPAIR PATH REFUSES BY NAME, exactly as the resume does:
  ///     reporting 'repaired' while starting nothing would leave the chain in the state the
  ///     action exists to remove.</para></summary>
  /// <param name="json">The action's arguments.</param>
  private async Task<CapabilityInvocationResult> RepairAsync(string json)
  {
    Dictionary<string, JsonElement> args = ParseArgs(json, Allowed(IdParam));
    int id = ReqChainId(args);
    return _recovery?.Repair is null
        ? Gutter(new DomainError("RepairUnsupported",
            "this host cannot start a chain step's session, so the chain was NOT repaired."))
        : await _recovery.Repair(id).ConfigureAwait(false);
  }

  /// <summary>Drops the chain (see the action's own contract).</summary>
  /// <param name="json">The action's arguments.</param>
  private async Task<CapabilityInvocationResult> AbandonAsync(string json)
  {
    Dictionary<string, JsonElement> args = ParseArgs(json, Allowed(IdParam, ReasonParam));
    int id = ReqChainId(args);
    string reason = ReqText(args, ReasonParam);
    Result<Chain> abandoned = await _chains
        .AbandonAsync(id, reason, ChainActor.User, _clock.GetUtcNow()).ConfigureAwait(false);
    return abandoned.IsSuccess
      ? CapabilityInvocationResult.Ok(string.Create(CultureInfo.InvariantCulture,
          $"[chain] abandoned #{id}: {reason}"))
      : Gutter(abandoned.Error);
  }

  /// <summary>Records a review step's verdict on the work it judges (see the action's own
  ///     contract).
  ///     <para>A PROVIDER WITH NO REVIEW STORE REFUSES BY NAME: reporting 'recorded' while
  ///     keeping nothing would let the reviewer mark its step done and the chain advance on a
  ///     verdict nobody stored.</para></summary>
  /// <param name="json">The action's arguments.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<CapabilityInvocationResult> JudgeAsync(string json, CancellationToken ct)
  {
    Dictionary<string, JsonElement> args = ParseArgs(json,
        Allowed(VerdictParam, FindingsParam));
    ChainReviewVerdict verdict = ReqVerdict(args);
    List<ChainReviewFinding> findings = ReqFindings(args);
    string? session = _sessionId();
    if (_reviews is null || session is null)
    {
      return Gutter(new DomainError("ReviewUnsupported",
          "this host cannot record a review, so no verdict was stored and the step is still open."));
    }

    Result<Chain> recorded = await _reviews
        .RecordAsync(session, new ChainReviewRecord(verdict, findings), _clock.GetUtcNow(), ct)
        .ConfigureAwait(false);
    return recorded.IsSuccess
      ? await EnactVerdictAsync(recorded.Value.Id, session, ct).ConfigureAwait(false)
      : Gutter(recorded.Error);
  }

  /// <summary>Settles the review step and enacts the verdict just recorded.
  ///     <para>A HOST WITH NO ENACTMENT PATH REFUSES BY NAME. Reporting 'recorded' while moving
  ///     nothing would leave the chain exactly where the verdict found it, and the reviewer - told
  ///     its verdict landed - would have no reason to look again.</para></summary>
  /// <param name="chainId">The chain the verdict was recorded on.</param>
  /// <param name="sessionId">The reviewing session.</param>
  /// <param name="ct">Cancellation.</param>
  private Task<CapabilityInvocationResult> EnactVerdictAsync(int chainId, string sessionId,
      CancellationToken ct) =>
      _verdicts is null
          ? Task.FromResult(Gutter(new DomainError("ReviewUnsupported",
              "this host cannot act on a recorded verdict, so the review step was NOT settled and "
              + "the chain did not move. Mark the step done to let the cursor read the verdict.")))
          : _verdicts.Enact(chainId, sessionId, ct);

  /// <summary>Completes the refine step this session holds (see the action's own contract).
  ///     <para>A PROVIDER WITH NO REFINE PATH REFUSES BY NAME: reporting 'completed' while
  ///     settling nothing would leave the step Running and the chain stopped, and the refiner -
  ///     told its work landed - would have no reason to look again.</para></summary>
  /// <param name="json">The action's arguments.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<CapabilityInvocationResult> RefineAsync(string json, CancellationToken ct)
  {
    Dictionary<string, JsonElement> args = ParseArgs(json, Allowed(IdParam));
    int id = ReqChainId(args);
    string? session = _sessionId();
    return _refinements is null || session is null
        ? Gutter(new DomainError("RefineUnsupported",
            "this host cannot complete a refine step, so the step is still open and the chain did not move."))
        : await _refinements.Complete(id, session, ct).ConfigureAwait(false);
  }

  private async Task<CapabilityInvocationResult> CreateAsync(string json, CancellationToken ct)
  {
    Dictionary<string, JsonElement> args = ParseArgs(json, Allowed(PlanIdParam, StepsParam));
    int planId = ReqPlanId(args);
    string? creating = _sessionId();
    Result<ChainPlanFacts> plan = await _plans.GetPlanAsync(planId, ct).ConfigureAwait(false);
    if (!plan.IsSuccess)
    {
      return Gutter(new DomainError(ChainCreationCode.PlanUnreadable,
          $"plan #{planId} could not be read, so nothing was validated against it: {plan.Error.Message} "
          + "Re-read it with plan.show and try again."));
    }

    bool isRepository = await WorkspaceIsRepositoryAsync(ct).ConfigureAwait(false);
    Result<IReadOnlyList<ChainStepSeed>> steps = OptSteps(args, plan.Value, isRepository);
    if (!steps.IsSuccess)
    {
      return Gutter(steps.Error);
    }

    // THE NESTED-CHAIN CHECK RUNS AFTER THE STEPS ARE KNOWN, because what is refused is a chain
    // that would take a position this session already holds - not a chain as such.
    return await NestedChainRefusalAsync(creating, steps.Value, ct).ConfigureAwait(false) is { } nested
        ? nested
        : await CreateAndStartAsync(plan.Value, steps.Value, creating, ct).ConfigureAwait(false);
  }

  /// <summary>D9's enforcement: a session executing a chain step may not start a chain.
  ///     <para>THE CHECK READS THE CHAIN RECORD, not a flag: the record already answers
  ///     'which step is this session executing', so a second source of that answer would be
  ///     a second thing that can disagree. A session in no chain passes straight through,
  ///     which is what keeps the ordinary way a plan is worked intact.</para>
  ///     <para>A chain-store fault REFUSES rather than permits: letting the creation through
  ///     on an unreadable record would nest a chain nobody can see.</para></summary>
  private async Task<CapabilityInvocationResult?> NestedChainRefusalAsync(string? sessionId,
      IReadOnlyList<ChainStepSeed> steps, CancellationToken ct)
  {
    if (sessionId is null)
    {
      return null;
    }

    Result<Chain?> found = await _chains.FindBySessionAsync(sessionId, ct).ConfigureAwait(false);
    return !found.IsSuccess
        ? Gutter(new DomainError(ChainCreationCode.NestedChain,
            $"the chain record could not be read, so this session's standing is unknown: {found.Error.Message}"))
        : AlreadyExecutingRefusal(found.Value, sessionId, steps);
  }

  /// <summary>The refusal for a session that IS executing a chain step, or null for one that
  ///     is not. Extracted so the read's two failure shapes stay separate statements rather
  ///     than a nested conditional.
  ///     <para>A CHAIN STEP MAY START A CHAIN OVER POSITIONS PAST ITS OWN. The rule this replaces
  ///     refused every chain from a chain step, which made the one shape a batch pipeline needs -
  ///     read the real work count, then hand the rest of it to a chain - impossible to express
  ///     without launching a sibling agent to make the call on the step's behalf. That workaround
  ///     was the harness refusing a legitimate act and the skill routing around it.</para>
  ///     <para>WHAT IS STILL REFUSED IS THE ACT THAT WOULD GIVE ONE SESSION TWO CURSORS: a chain
  ///     whose steps include the step this session is executing, or any position before it. The
  ///     ownership gate resolves 'which step is this session executing' to exactly one, so a
  ///     second chain over that position would have two sessions claiming one step.</para></summary>
  /// <param name="chain">The chain the session holds, or null.</param>
  /// <param name="sessionId">The creating session.</param>
  /// <param name="steps">The steps the new chain would execute.</param>
  private static CapabilityInvocationResult? AlreadyExecutingRefusal(Chain? chain, string sessionId,
      IReadOnlyList<ChainStepSeed> steps)
  {
    if (chain is null)
    {
      return null;
    }

    int held = chain.Steps
        .FirstOrDefault(step => string.Equals(step.SessionId, sessionId, StringComparison.Ordinal))
        ?.Position ?? 0;
    return steps.Any(step => step.Position <= held)
        ? Gutter(new DomainError(ChainCreationCode.AlreadyExecuting,
            $"this session is executing step {held} of chain #{chain.Id}, and a new chain may not "
            + $"include position {steps.Min(step => step.Position)}: one session cannot hold two cursors "
            + "over the same step. Declare only positions after "
            + $"{held}, which is the work this step is handing on."))
        : null;
  }

  /// <summary>Creates the record, then claims and starts step 1.
  ///     <para>ORDER IS LOAD-BEARING (the #301 advance's rule, applied at creation): the
  ///     claim happens BEFORE the launch so the step is unavailable to any other claimant
  ///     during the launch window, and it is REASSIGNED to the real id afterwards, which
  ///     spends no second attempt. A failed launch RELEASES the claim, keeping the attempt,
  ///     so the step is available again rather than parked behind a session that never
  ///     existed.</para>
  ///     <para>A START THAT FAILS LEAVES THE CHAIN CREATED. The record is a fact about the
  ///     plan; the launch is a fact about this process. Deleting the chain would destroy a
  ///     record the user can resume from, and the released step is exactly what a later
  ///     advance picks up.</para></summary>
  private async Task<CapabilityInvocationResult> CreateAndStartAsync(ChainPlanFacts plan,
      IReadOnlyList<ChainStepSeed> steps, string? sessionId, CancellationToken ct)
  {
    DateTimeOffset now = _clock.GetUtcNow();
    Result<Chain> created = await _chains.CreateAsync(
        new ChainCreation(plan.WorkspaceId, plan.PlanId, plan.Version, plan.Title, sessionId, steps),
        now, ct).ConfigureAwait(false);
    if (!created.IsSuccess)
    {
      return Gutter(created.Error);
    }

    Chain chain = created.Value;
    int first = chain.Steps[0].Position;
    // A GROUP'S MEMBERS ALL START AT CREATION (D2): the first position may open a group, and a
    // group whose members waited for one another would be a sequential chain.
    Result<string> started = chain.Steps[0].Group is { } opening
      ? await StartGroupAsync(chain, opening, plan, now, ct).ConfigureAwait(false)
      : await StartFirstAsync(chain, plan, first, now, ct).ConfigureAwait(false);
    return started.IsSuccess
      ? CapabilityInvocationResult.Ok(string.Create(CultureInfo.InvariantCulture,
          $"[chain] created #{chain.Id} from plan #{plan.PlanId} v{plan.Version}: "
          + $"{chain.Steps.Count} step(s), step {first} started as session {started.Value}"))
      : Gutter(started.Error);
  }

  /// <summary>Claims and starts every PENDING member of <paramref name="group"/>, returning the
  ///     LAST session id started. A member that cannot start releases its own claim and stops the
  ///     fan-out, so the caller reports the refusal rather than a group that half ran.</summary>
  /// <param name="chain">The chain as it stands.</param>
  /// <param name="group">The group id whose members start.</param>
  /// <param name="plan">The plan the chain executes.</param>
  /// <param name="now">The clock the claims are stamped with.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<string>> StartGroupAsync(Chain chain, int group, ChainPlanFacts plan,
      DateTimeOffset now, CancellationToken ct)
  {
    Result<string> started = Result.Failure<string>(new DomainError(ChainCreationCode.NoExecutableSteps,
        $"chain #{chain.Id} group {group} has no member left to start."));
    foreach (ChainStep member in chain.GroupMembers(group)
        .Where(step => step.Status == ChainStepStatus.Pending).ToList())
    {
      started = await StartFirstAsync(chain, plan, member.Position, now, ct).ConfigureAwait(false);
      if (!started.IsSuccess)
      {
        return started;
      }
    }

    return started;
  }

  /// <summary>Claims the step at <paramref name="position"/> and starts its session, releasing the
  ///     claim when the launch fails so the step is available rather than held by a session that
  ///     never existed.</summary>
  /// <param name="chain">The chain as it stands.</param>
  /// <param name="plan">The plan the chain executes.</param>
  /// <param name="position">The 1-based step position.</param>
  /// <param name="now">The clock the claim is stamped with.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<string>> StartFirstAsync(Chain chain, ChainPlanFacts plan, int position,
      DateTimeOffset now, CancellationToken ct)
  {
    string provisional = "pending-" + Guid.NewGuid().ToString("N");
    Result<Chain> claimed = await _chains.ClaimStepAsync(chain.Id, position, provisional, now, ct)
        .ConfigureAwait(false);
    if (!claimed.IsSuccess)
    {
      return Result.Failure<string>(claimed.Error);
    }

    // A GROUP MEMBER RUNS IN ITS OWN CHECKOUT (D3), made BEFORE the launch so the session is
    // anchored at a directory that already exists. A provision that fails RELEASES the claim: the
    // step is available again rather than held by a session that was never started.
    Result<string?> worktree = await EnsureWorktreeAsync(claimed.Value, position, now, ct)
        .ConfigureAwait(false);
    if (!worktree.IsSuccess)
    {
      _ = await _chains.ReleaseStepAsync(chain.Id, position, ChainActor.Harness, now, ct).ConfigureAwait(false);
      return Result.Failure<string>(worktree.Error);
    }

    // THE ROLE TRAVELS FROM THE RECORD, not from the declaration: the record is what a
    // resumed or restarted launch reads, so a caller restating it could disagree with it.
    ChainStep step = claimed.Value.Steps.First(candidate => candidate.Position == position);
    ChainStepAssignment assignment = new ChainStepAssignment(chain.Id, plan.PlanId, position, null)
        .WithRole(step.Role);
    if (worktree.Value is { } path)
    {
      assignment = assignment.WithWorktree(path);
    }

    Result<string> started = await _start.StartFirstStepAsync(assignment, ct).ConfigureAwait(false);
    if (!started.IsSuccess)
    {
      _ = await _chains.ReleaseStepAsync(chain.Id, position, ChainActor.Harness, now, ct).ConfigureAwait(false);
      return started;
    }

    _ = await _chains.ReassignStepAsync(chain.Id, position, started.Value, now, ct).ConfigureAwait(false);
    return started;
  }

  /// <summary>The checkout the step at <paramref name="position"/> runs in, provisioned and
  ///     recorded when the step is a group member and has none yet: null for a sequential step,
  ///     which runs in the workspace checkout.
  ///     <para>A PATH ALREADY ON THE RECORD IS REUSED, never re-provisioned: a retried launch must
  ///     land in the checkout that already holds its work.</para></summary>
  /// <param name="chain">The chain as it stands after the claim.</param>
  /// <param name="position">The 1-based step position.</param>
  /// <param name="now">The clock the record write is stamped with.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<string?>> EnsureWorktreeAsync(Chain chain, int position,
      DateTimeOffset now, CancellationToken ct)
  {
    ChainStep step = chain.Steps.First(candidate => candidate.Position == position);
    if (step.Group is null)
    {
      return Result.Success<string?>(null);
    }

    if (step.WorktreePath is { } recorded)
    {
      return Result.Success<string?>(recorded);
    }

    if (_workspaceGit?.Provisioner is not { } provisioner)
    {
      return Result.Failure<string?>(new DomainError("WorktreeUnsupported",
          "this host cannot provision a worktree, so the group member's session was not started."));
    }

    Result<WorktreeProvision> provisioned = await provisioner
        .CreateAsync(_workspaceGit.Root, ChainWorktreeNaming.For(chain.Id, position), ct)
        .ConfigureAwait(false);
    if (!provisioned.IsSuccess)
    {
      return Result.Failure<string?>(provisioned.Error);
    }

    Result<Chain> stamped = await _chains.WithWorktreeAsync(chain.Id, position,
        provisioned.Value.Path, provisioned.Value.Branch, now, ct).ConfigureAwait(false);
    return stamped.IsSuccess
        ? Result.Success<string?>(provisioned.Value.Path)
        : Result.Failure<string?>(new DomainError(stamped.Error.Code,
            $"the worktree '{provisioned.Value.Path}' was provisioned but could not be recorded: {stamped.Error.Message}"));
  }

  /// <summary>Whether the workspace is a git repository, asked of the git seam that only
  ///     answers inside one: listing a repository's worktrees succeeds there and fails
  ///     anywhere else.
  ///     <para>A WORKSPACE THAT CANNOT BE READ IS NOT A REPOSITORY. Refusing a group is the
  ///     safe direction - the refusal names both remedies - while permitting one would
  ///     create a chain whose first member cannot start.</para>
  ///     <para>A HOST THAT WIRED NO GIT SEAM IS NOT ASKED: with nothing to read, the fact is
  ///     unknown and the declaration is not refused for it.</para></summary>
  private async Task<bool> WorkspaceIsRepositoryAsync(CancellationToken ct)
  {
    if (_workspaceGit is null)
    {
      return true;
    }

    // Named decision (CA1031): a broken read is a workspace this cannot confirm is a
    // repository, and the refusal is the safe answer for a group.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      Result<IReadOnlyList<WorktreeInfo>> listed = await _workspaceGit.Worktrees
          .ListAsync(_workspaceGit.Root, ct).ConfigureAwait(false);
      return listed.IsSuccess;
    }
    catch (Exception)
#pragma warning restore CA1031 // Do not catch general exception types
    {
      return false;
    }
  }

  // ---- strict argument parsing --------------------------------------------

  private static HashSet<string> Allowed(params string[] names) => new(names, StringComparer.Ordinal);

  /// <summary>The chain id, refused when it is missing or not a positive integer.</summary>
  /// <param name="args">The parsed arguments.</param>
  private static int ReqChainId(Dictionary<string, JsonElement> args)
  {
    return args.TryGetValue(IdParam, out JsonElement element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt32(out int id)
            && id >= 1
        ? id
        : throw new ChainInputException($"'{IdParam}' is required and must be an integer >= 1.");
  }

  /// <summary>Reads the required non-blank string argument <paramref name="name"/>.</summary>
  /// <param name="args">The parsed arguments.</param>
  /// <param name="name">The parameter name.</param>
  private static string ReqText(Dictionary<string, JsonElement> args, string name)
  {
    return args.TryGetValue(name, out JsonElement element)
            && element.ValueKind == JsonValueKind.String
            && element.GetString() is { } text
            && !string.IsNullOrWhiteSpace(text)
        ? text.Trim()
        : throw new ChainInputException($"'{name}' is required and must be a non-empty string.");
  }

  /// <summary>The verdict an implementation review recorded: exactly pass | fail.</summary>
  /// <param name="args">The parsed arguments.</param>
  private static ChainReviewVerdict ReqVerdict(Dictionary<string, JsonElement> args)
  {
    string token = ReqText(args, VerdictParam);
    return token switch
    {
      PassVerdict => ChainReviewVerdict.Pass,
      FailVerdict => ChainReviewVerdict.Fail,
      _ => throw new ChainInputException(
          $"'{VerdictParam}' must be exactly {PassVerdict}|{FailVerdict}."),
    };
  }

  /// <summary>The findings a review carries: [{ 'text', 'citation' }], each both non-empty.
  ///     <para>AN EMPTY ARRAY IS LEGAL and is what a clean pass looks like. A FAIL with no
  ///     findings is refused later, by the policy that acts on it, because that refusal is about
  ///     what makes a denial actionable rather than about the shape of the argument.</para></summary>
  /// <param name="args">The parsed arguments.</param>
  private static List<ChainReviewFinding> ReqFindings(Dictionary<string, JsonElement> args)
  {
    JsonElement element = args.TryGetValue(FindingsParam, out JsonElement given)
        && given.ValueKind == JsonValueKind.Array
            ? given
            : throw new ChainInputException($"'{FindingsParam}' is required and must be an array of "
                + $"{{ '{TextParam}', '{CitationParam}' }} objects.");
    List<ChainReviewFinding> findings = [];
    int index = 0;
    foreach (JsonElement entry in element.EnumerateArray())
    {
      findings.Add(Finding(entry, index));
      index++;
    }

    return findings;
  }

  /// <summary>One finding, refused by index when it is not an object with two non-empty strings.
  ///     </summary>
  /// <param name="entry">The array element.</param>
  /// <param name="index">Its zero-based position, so a refusal names the one to fix.</param>
  private static ChainReviewFinding Finding(JsonElement entry, int index)
    => entry.ValueKind == JsonValueKind.Object
      ? new ChainReviewFinding(EntryText(entry, TextParam, index),
          EntryText(entry, CitationParam, index))
      : throw new ChainInputException(
          $"'{FindingsParam}[{index}]' must be an object with '{TextParam}' and '{CitationParam}'.");

  /// <summary>One non-empty string field of a finding, refused by index.</summary>
  /// <param name="entry">The finding object.</param>
  /// <param name="name">The field name.</param>
  /// <param name="index">Its zero-based position.</param>
  private static string EntryText(JsonElement entry, string name, int index)
  {
    return entry.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
            && value.GetString() is { } text
            && !string.IsNullOrWhiteSpace(text)
        ? text.Trim()
        : throw new ChainInputException(
            $"'{FindingsParam}[{index}].{name}' is required and must be a non-empty string.");
  }

  private static Dictionary<string, JsonElement> ParseArgs(string json, HashSet<string> allowed)
  {
    JsonElement root;
    try
    {
      using JsonDocument doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
      root = doc.RootElement.Clone();
    }
    catch (JsonException ex)
    {
      throw new ChainInputException($"Arguments are not valid JSON: {ex.Message}");
    }

    if (root.ValueKind != JsonValueKind.Object)
    {
      throw new ChainInputException("Arguments must be a JSON object.");
    }

    Dictionary<string, JsonElement> args = [with(StringComparer.Ordinal)];
    foreach (JsonProperty property in root.EnumerateObject())
    {
      if (!allowed.Contains(property.Name))
      {
        throw new ChainInputException($"Unknown parameter '{property.Name}'.");
      }

      args[property.Name] = property.Value.Clone();
    }

    return args;
  }

  private static int ReqPlanId(Dictionary<string, JsonElement> args)
  {
    int id = !args.TryGetValue(PlanIdParam, out JsonElement element)
            || element.ValueKind != JsonValueKind.Number
            || !element.TryGetInt32(out int parsed)
        ? throw new ChainInputException($"'{PlanIdParam}' is required and must be an integer.")
        : parsed;
    return id >= 1 ? id : throw new ChainInputException($"'{PlanIdParam}' must be >= 1.");
  }

  /// <summary>The declared steps, or every UNFINISHED plan step as an implementer step when
  ///     none were named.
  ///     <para>OMITTING 'steps' MEANS 'EXECUTE WHAT IS LEFT OF THE PLAN', which is the common
  ///     case: a model that planned and now wants it run should not have to restate every
  ///     position. D3's 'not every step becomes a chain step' is served by NAMING the ones that
  ///     do - the omission is the shortcut, the declaration is the control.</para>
  ///     <para>A SETTLED POSITION IS NOT PART OF WHAT IS LEFT. A plan whose first two steps are
  ///     already Done is a plan whose remaining work starts at step 3, and a chain that claimed
  ///     step 1 would start a fresh session over work that already landed.</para></summary>
  private static Result<IReadOnlyList<ChainStepSeed>> OptSteps(Dictionary<string, JsonElement> args,
      ChainPlanFacts plan, bool workspaceIsRepository)
  {
    if (!args.TryGetValue(StepsParam, out JsonElement element))
    {
      return DefaultSteps(plan);
    }

    if (element.ValueKind != JsonValueKind.Array)
    {
      return Result.Failure<IReadOnlyList<ChainStepSeed>>(new DomainError("InvalidActionInput",
          $"'{StepsParam}' must be an array of step objects."));
    }

    List<ChainStepSeed> seeds = [];
    int index = 0;
    foreach (JsonElement item in element.EnumerateArray())
    {
      index++;
      if (item.ValueKind != JsonValueKind.Object)
      {
        return Result.Failure<IReadOnlyList<ChainStepSeed>>(new DomainError("InvalidActionInput",
            $"'{StepsParam}[{index}]' must be a step object."));
      }

      Result<ChainStepSeed> seed = ParseStep(item, index);
      if (!seed.IsSuccess)
      {
        return Result.Failure<IReadOnlyList<ChainStepSeed>>(seed.Error);
      }

      seeds.Add(seed.Value);
    }

    // The plan-level rules (D4/D10) run here rather than only in the aggregate, because
    // the aggregate sees the seeds and this sees the PLAN they must fit.
    DomainError? refusal = ChainCreationPolicy.RefusalFor(seeds, plan.StepPositions,
        workspaceIsRepository, plan.Settled);
    return refusal is null
        ? Result.Success<IReadOnlyList<ChainStepSeed>>(seeds)
        : Result.Failure<IReadOnlyList<ChainStepSeed>>(refusal);
  }

  /// <summary>The declaration a call that named no steps gets: every position the plan has not
  ///     already settled, as an implementer step.
  ///     <para>REFUSED WHEN NOTHING IS LEFT, by name. A chain over a fully finished plan would
  ///     either report Completed immediately - a lie about work that did not happen - or, worse,
  ///     redo work that already landed. Naming the refusal is what tells the caller the plan is
  ///     finished rather than the declaration being wrong.</para></summary>
  /// <param name="plan">The plan the chain would execute.</param>
  private static Result<IReadOnlyList<ChainStepSeed>> DefaultSteps(ChainPlanFacts plan)
  {
    IReadOnlyList<int> remaining = plan.ExecutablePositions;
    return remaining.Count > 0
        ? Result.Success<IReadOnlyList<ChainStepSeed>>(
            [.. remaining.Select(ChainStepSeed.Implementing)])
        : Result.Failure<IReadOnlyList<ChainStepSeed>>(new DomainError(
            ChainCreationCode.NothingToExecute,
            $"plan #{plan.PlanId} records every one of its {plan.StepPositions.Count} step(s) as Done "
            + "or Skipped, so there is nothing left for a chain to execute. Name the positions "
            + "explicitly if you meant to redo one."));
  }

  private static Result<ChainStepSeed> ParseStep(JsonElement item, int index)
  {
    Dictionary<string, JsonElement> step = [with(StringComparer.Ordinal)];
    foreach (JsonProperty property in item.EnumerateObject())
    {
      if (!StepAllowed.Contains(property.Name))
      {
        return Result.Failure<ChainStepSeed>(new DomainError("InvalidActionInput",
            $"Unknown parameter '{StepsParam}[{index}].{property.Name}'."));
      }

      step[property.Name] = property.Value.Clone();
    }

    if (!step.TryGetValue(PositionParam, out JsonElement positionElement)
        || positionElement.ValueKind != JsonValueKind.Number
        || !positionElement.TryGetInt32(out int position)
        || position < 1)
    {
      return Result.Failure<ChainStepSeed>(new DomainError("InvalidActionInput",
          $"'{StepsParam}[{index}].{PositionParam}' is required and must be an integer >= 1."));
    }

    Result<ChainStepRole> role = ParseRole(step, index);
    if (!role.IsSuccess)
    {
      return Result.Failure<ChainStepSeed>(role.Error);
    }

    Result<int?> group = OptGroup(step, index);
    return group.IsSuccess
        ? Result.Success(new ChainStepSeed(position, role.Value, group.Value))
        : Result.Failure<ChainStepSeed>(group.Error);
  }

  /// <summary>The step's group id, or null when it runs alone.
  ///     <para>A GROUP ID IS AN IDENTIFIER, NOT AN ORDER. It groups the steps that share
  ///     it and carries no ordering meaning, so any integer >= 1 is legal and nothing
  ///     requires the ids to be contiguous.</para></summary>
  private static Result<int?> OptGroup(Dictionary<string, JsonElement> step, int index) =>
      !step.TryGetValue(GroupParam, out JsonElement element)
          || element.ValueKind == JsonValueKind.Null
        ? Result.Success<int?>(null)
        : ValidateGroup(element, index);

  /// <summary>A present group id, refused when it is not an integer >= 1.</summary>
  private static Result<int?> ValidateGroup(JsonElement element, int index) =>
      element.ValueKind == JsonValueKind.Number
          && element.TryGetInt32(out int group)
          && group >= 1
        ? Result.Success<int?>(group)
        : Result.Failure<int?>(new DomainError("InvalidActionInput",
            $"'{StepsParam}[{index}].{GroupParam}' must be an integer >= 1 when present."));

  /// <summary>The step's role: exactly implement | refine, defaulting to implement.
  ///     <para>THE VOCABULARY IS CLOSED (D7). An unknown token is refused by name rather
  ///     than defaulted, because a role a reader cannot name is a step nobody can start
  ///     correctly - the same rule the persisted actor and status columns follow.</para></summary>
  private static Result<ChainStepRole> ParseRole(Dictionary<string, JsonElement> step, int index)
  {
    Result<string?> token = OptString(step, RoleParam, index);
    return token.IsSuccess ? RoleFrom(token.Value, index) : Result.Failure<ChainStepRole>(token.Error);
  }

  /// <summary>The role an optional token names.</summary>
  private static Result<ChainStepRole> RoleFrom(string? token, int index) =>
      token switch
      {
        null => Result.Success(ChainStepRole.Implement),
        ImplementRole => Result.Success(ChainStepRole.Implement),
        RefineRole => Result.Success(ChainStepRole.Refine),
        ReviewRole => Result.Success(ChainStepRole.Review),
        _ => Result.Failure<ChainStepRole>(new DomainError("InvalidActionInput",
            $"'{StepsParam}[{index}].{RoleParam}' must be exactly "
            + $"{ImplementRole}|{RefineRole}|{ReviewRole}.")),
      };

  /// <summary>An optional non-empty string on a step object. A present-but-empty value is
  ///     refused rather than read as absent: the caller stated the member, so treating it as
  ///     omitted would silently discard an intention.</summary>
  private static Result<string?> OptString(Dictionary<string, JsonElement> args, string name,
      int index)
  {
    return !args.TryGetValue(name, out JsonElement element) || element.ValueKind == JsonValueKind.Null
        ? Result.Success<string?>(null)
        : ValidateOptionalString(element, name, index);
  }

  /// <summary>A present optional string, refused when it is not a non-empty string.</summary>
  private static Result<string?> ValidateOptionalString(JsonElement element, string name, int index) =>
      element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString())
          ? Result.Failure<string?>(new DomainError("InvalidActionInput",
              $"'{StepsParam}[{index}].{name}' must be a non-empty string when present."))
          : Result.Success<string?>(element.GetString()!.Trim());

  private static CapabilityInvocationResult Gutter(DomainError error)
      => CapabilityInvocationResult.Fail($"Error [{error.Code}]: {error.Message}");
}

/// <summary>The two actions that move a chain nothing else can move: resume a PARKED one and
///     repair a STUCK one.
///     <para>THEY TRAVEL TOGETHER because they are the same kind of act - the harness starting a
///     session for a chain that has stopped - and because a host that can do one can always do
///     the other. Grouping them is also what keeps the provider's constructor inside the
///     parameter bound an analyzer enforces, without either action becoming optional in a way
///     a caller could forget.</para>
///     <para>NULL MEANS 'THIS HOST CANNOT START A SESSION', and each action refuses by name
///     rather than reporting success over nothing.</para></summary>
/// <param name="Resume">Un-parks a parked chain and starts what is now available.</param>
/// <param name="Repair">Repairs a chain that cannot move on its own.</param>
public sealed record ChainRecoveryActions(
    Func<int, Task<CapabilityInvocationResult>> Resume,
    Func<int, Task<CapabilityInvocationResult>> Repair);

/// <summary>The optional collaborators the chain provider can use, each absent for its own
///     reason: a host with no git machinery has no <see cref="WorkspaceGit"/>, a host with no
///     shell cannot start a session so it has no <see cref="Recovery"/>, and a host with no
///     review store has no <see cref="Reviews"/>.</summary>
/// <param name="WorkspaceGit">The git seam and the workspace directory it is asked of.</param>
/// <param name="Recovery">The two actions that move a chain nothing else can move.</param>
/// <param name="Reviews">Records and reads an implementation review.</param>
/// <param name="Verdicts">Settles a review step and enacts its verdict, which recording alone
///     does not do.</param>
/// <param name="Refinements">Settles a refine step and advances, which is how the refine role
///     completes without writing a plan step Done.</param>
public sealed record ChainProviderHooks(ChainWorkspaceGit? WorkspaceGit = null,
    ChainRecoveryActions? Recovery = null, ChainReviewService? Reviews = null,
    ChainVerdictActions? Verdicts = null, ChainRefineActions? Refinements = null);

/// <summary>What recording a verdict does to the chain, as a delegate the provider cannot
///     implement itself.
///     <para>RECORDING IS NOT ENOUGH, and that is the defect this exists to close. A verdict the
///     cursor reads only when the review step settles left the step Running forever whenever the
///     reviewer obeyed the rule against closing it after a denial - so the chain froze with its
///     work done. The enactment settles the review step and moves the cursor in one act, and it
///     lives in the application layer because starting a session is not a domain act.</para>
///     <para>REQUIRED WHERE A REVIEW STORE IS WIRED. A host that can record a verdict but not
///     act on it would report success and move nothing, which is the silent discard the whole
///     review path exists to prevent.</para></summary>
/// <param name="Enact">Settles the review step and enacts its verdict, answering with the
///     report the reviewer reads.</param>
public sealed record ChainVerdictActions(
    Func<int, string, CancellationToken, Task<CapabilityInvocationResult>> Enact);

/// <summary>What completing a refine step does to the chain, as a delegate the provider cannot
///     implement itself.
///     <para>A REFINE STEP COMPLETES BY ITS OWN ACT, never by writing a plan step Done. Its plan
///     position carries implementation work that a later step will do, so a Done written there
///     claims work nobody did - the defect this exists to make impossible.</para>
///     <para>REQUIRED WHERE A REFINE STEP CAN BE DECLARED. A host that can start a refine step
///     but not complete one would leave the role unable to finish, which is worse than the plan
///     write it replaces.</para></summary>
/// <param name="Complete">Settles the refine step and advances, answering with the report the
///     refiner reads.</param>
public sealed record ChainRefineActions(
    Func<int, string, CancellationToken, Task<CapabilityInvocationResult>> Complete);
