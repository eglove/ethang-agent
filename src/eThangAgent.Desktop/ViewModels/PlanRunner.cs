using System.Globalization;
using eThangAgent.AgentDomain;
using eThangAgent.PlanDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>Advances a started plan: one session per step, launched by the harness, in position
///     order.
///     <para>THE HARNESS IS THE ORCHESTRATOR, so the session that wrote the plan does not run
///     the plan. It writes the plan, starts it, and its own turn is over - which is why a
///     started plan's author is retired rather than left watching its siblings. Nothing here
///     waits on an agent: an advance is triggered by a plan fact, reads the record, and
///     launches the next step if one is ready.</para>
///     <para>IT KNOWS NOTHING ABOUT A TAB. Where a session lands, what its cell is called, and
///     which cell it retires are the shell's business, so both acts are delegates the shell
///     binds. That is what makes the runner testable without a window, and it is why the
///     decision it makes - 'this step is ready, launch it' - is the whole of what it decides.
///     </para>
///     <para>ONE ADVANCE AT A TIME PER PLAN. Two facts arriving together (a step marked Done
///     and the plan's own start, say) would otherwise both find the same Pending step and
///     launch two sessions for it. The gate is per plan id and held across the whole advance,
///     including the launch, so the second fact finds the step claimed.</para>
///     <para>IT NEVER LAUNCHES A STEP THAT ALREADY NAMES A SESSION. The claim is written
///     before the launch, so a crash between the two leaves a step claimed and unlaunched -
///     which parks rather than double-launching, and a human can clear it. That is the right
///     way round: a stranded claim is visible in plan.show, a second agent working one step is
///     not.</para></summary>
internal sealed class PlanRunner
{
  /// <summary>Starts one session for a plan step: the shell's own launch path, which builds the
  ///     container, appends the cell, and fires the brief as the session's first turn.</summary>
  /// <param name="brief">The rendered brief, which becomes the session's first turn.</param>
  /// <param name="label">The caption its cell shows.</param>
  /// <param name="predecessor">The session this launch retires, or null for none.</param>
  /// <returns>The session that was started, or the typed refusal.</returns>
  internal delegate Task<Result<AgentId>> StepLauncher(string brief, string label,
      AgentId? predecessor);

  /// <summary>Ends one session's chat: the plan's author, once its plan has started.
  ///     <para>IT IS AWAITED, and that is the point. The author's turn is still running when the
  ///     start fact arrives, so a launch that did not wait would put step 1's session on the same
  ///     tree as a turn that is still writing it. Waiting for the turn to end is what makes 'the
  ///     author is done with the plan' true rather than hopeful.</para></summary>
  /// <param name="sessionId">The session to retire.</param>
  internal delegate Task AuthorRetirer(AgentId sessionId);

  private readonly PlanService _plans;
  private readonly StepLauncher _launch;
  private readonly AuthorRetirer _retireAuthor;
  private readonly Lock _gate = new();
  private readonly HashSet<int> _advancing = [];

  /// <summary>Builds a runner over one plan service and the two acts it needs from the shell.
  ///     </summary>
  /// <param name="plans">The plan service the tab's sessions write through.</param>
  /// <param name="launch">The shell's session-start path, which owns the UI thread.</param>
  /// <param name="retireAuthor">The shell's cell-retirement path.</param>
  internal PlanRunner(PlanService plans, StepLauncher launch, AuthorRetirer retireAuthor)
  {
    _plans = plans ?? throw new ArgumentNullException(nameof(plans));
    _launch = launch ?? throw new ArgumentNullException(nameof(launch));
    _retireAuthor = retireAuthor ?? throw new ArgumentNullException(nameof(retireAuthor));
  }

  /// <summary>Advances one plan: launches the next step if the plan has started and a step is
  ///     ready for a session.
  ///     <para>IDEMPOTENT BY CONSTRUCTION. Every path that could want an advance calls this - a
  ///     plan fact, a start, a session settling - and the record decides whether anything
  ///     happens. A second call for a plan whose step is already claimed does nothing, so the
  ///     callers need no coordination with each other.</para></summary>
  /// <param name="planId">The plan to advance.</param>
  /// <param name="ct">Cancellation.</param>
  /// <returns>The step launched, or null when nothing was launched.</returns>
  internal async Task<int?> AdvanceAsync(int planId, CancellationToken ct = default)
  {
    lock (_gate)
    {
      if (!_advancing.Add(planId))
      {
        return null; // an advance for this plan is already in flight
      }
    }

    try
    {
      return await AdvanceCoreAsync(planId, ct).ConfigureAwait(false);
    }
    finally
    {
      lock (_gate)
      {
        _ = _advancing.Remove(planId);
      }
    }
  }

  /// <summary>The advance proper: read the plan, decide whether a step is ready, claim it, and
  ///     launch its session.
  ///     <para>A PLAN THAT HAS NOT STARTED IS NOT ADVANCED. Writing a plan is not starting it:
  ///     the design is still being written, and launching a session for a step that is about to
  ///     be rewritten would spend an agent on a draft.</para></summary>
  /// <param name="planId">The plan to advance.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<int?> AdvanceCoreAsync(int planId, CancellationToken ct)
  {
    Result<Plan> loaded = await _plans.GetAsync(planId, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess || !loaded.Value.HasStarted)
    {
      return null;
    }

    Plan plan = loaded.Value;
    if (plan.Status != PlanStatus.Active)
    {
      return null;
    }

    // THE AUTHOR'S CHAT ENDS WHEN ITS PLAN STARTS. The session that wrote the plan is finished
    // with it - the harness runs it from here - so its turn is ended and its cell retired rather
    // than left watching the agents the plan launches. This happens BEFORE the launch, so step 1
    // never shares a tree with a turn that is still writing it.
    await RetireAuthorAsync(plan, ct).ConfigureAwait(false);

    PlanStep? next = NextLaunchable(plan);
    if (next is null)
    {
      return null;
    }

    Result<Plan> claimed = await ClaimAsync(planId, next.Position, ct).ConfigureAwait(false);
    if (!claimed.IsSuccess)
    {
      return null;
    }

    string brief = PlanStepBrief.Render(claimed.Value, StepAt(claimed.Value, next.Position));
    Result<AgentId> launched = await _launch(brief, LabelFor(plan, next),
        PredecessorFor(plan, next)).ConfigureAwait(false);
    if (!launched.IsSuccess)
    {
      // A REFUSED LAUNCH RELEASES THE CLAIM, so the step stays launchable: a claim nobody can
      // satisfy would park the plan behind an agent that never existed.
      await ReleaseAsync(planId, next.Position, ct).ConfigureAwait(false);
      return null;
    }

    // THE CLAIM BECOMES THE REAL SESSION. Without this the step would carry the placeholder
    // forever, and the next launch would find no predecessor to retire - so every step's session
    // would stay open beside the agents it started, which is the defect this whole change is
    // about, one level down.
    await CorrectClaimAsync(planId, next.Position, launched.Value, ct).ConfigureAwait(false);
    return next.Position;
  }

  /// <summary>The step the harness should launch next, or null when nothing is ready.
  ///     <para>THE PLAN RUNS IN ORDER, ONE STEP AT A TIME. A step is launchable only when every
  ///     step before it has settled, which is what makes 'completing this step starts the next
  ///     one' true rather than a hope - and it is why a claimed-but-unsettled step blocks the
  ///     plan instead of letting the step after it start work the earlier step has not
  ///     produced.</para></summary>
  /// <param name="plan">The started, active plan.</param>
  private static PlanStep? NextLaunchable(Plan plan)
  {
    PlanStep? next = plan.Steps
        .OrderBy(step => step.Position)
        .FirstOrDefault(step => step.Status == PlanStepStatus.Pending && step.SessionId is null);
    return next is not null && plan.Steps.All(step => step.Position >= next.Position
        || step.Status is PlanStepStatus.Done or PlanStepStatus.Skipped)
        ? next
        : null;
  }

  /// <summary>Ends the chat that wrote the plan.
  ///     <para>IT IS THE PLAN'S OWN AUTHOR, named on the plan record, and not 'the tab's live
  ///     cell': by the time a plan starts the tab may hold several agents, and retiring the wrong
  ///     one would end a session that is still working. A plan whose author names no session - a
  ///     plan written by a headless container - retires nothing.</para></summary>
  /// <param name="plan">The started plan.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task RetireAuthorAsync(Plan plan, CancellationToken ct)
  {
    if (Guid.TryParseExact(plan.SessionId, "D", out Guid author))
    {
      await _retireAuthor(new AgentId(author)).WaitAsync(ct).ConfigureAwait(false);
    }
  }

  /// <summary>Claims the step for the session about to be launched, retrying on a version
  ///     conflict.
  ///     <para>THE CLAIM IS A PLACEHOLDER UNTIL THE LAUNCH ANSWERS. It records that a session is
  ///     being started for this step, which is what stops a second advance launching another; the
  ///     real id replaces it once the launch returns.</para></summary>
  /// <param name="planId">The plan id.</param>
  /// <param name="position">The step position.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<Plan>> ClaimAsync(int planId, int position, CancellationToken ct)
  {
    for (int attempt = 1; attempt <= ClaimAttempts; attempt++)
    {
      Result<Plan> loaded = await _plans.GetAsync(planId, ct).ConfigureAwait(false);
      if (!loaded.IsSuccess)
      {
        return loaded;
      }

      Result<Plan> claimed = await _plans.ClaimStepAsync(planId, position, ClaimedSessionId,
          loaded.Value.Version, DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
      if (claimed.IsSuccess || claimed.Error.Code != "VersionConflict")
      {
        return claimed;
      }
    }

    return Result.Failure<Plan>(new DomainError("VersionConflict",
        $"plan #{planId} was rewritten {ClaimAttempts} times while step {position} was being claimed."));
  }

  /// <summary>Replaces the placeholder claim with the session the launch actually started.
  ///     <para>BEST EFFORT, and deliberately silent: the session exists and the step is claimed,
  ///     so a correction that fails leaves the placeholder - which parks the plan visibly (a step
  ///     named 'launching' in plan.show) rather than double-launching or losing the session.
  ///     </para></summary>
  /// <param name="planId">The plan id.</param>
  /// <param name="position">The step position.</param>
  /// <param name="sessionId">The session the launch started.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task CorrectClaimAsync(int planId, int position, AgentId sessionId,
      CancellationToken ct)
  {
    Result<Plan> loaded = await _plans.GetAsync(planId, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return;
    }

    _ = await _plans.UpdateStepAsync(planId, position,
        step => step with { SessionId = sessionId.ToString() }, loaded.Value.Version,
        DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
  }

  /// <summary>Releases a claim a refused launch left behind, so the step is launchable again.
  ///     <para>BEST EFFORT, and deliberately silent: the launch already failed and the caller
  ///     has nothing to act on. A release that also fails leaves the step claimed, which parks
  ///     the plan visibly rather than double-launching it.</para></summary>
  /// <param name="planId">The plan id.</param>
  /// <param name="position">The step position.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task ReleaseAsync(int planId, int position, CancellationToken ct)
  {
    Result<Plan> loaded = await _plans.GetAsync(planId, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return;
    }

    _ = await _plans.UpdateStepAsync(planId, position,
        step => step with { SessionId = null }, loaded.Value.Version, DateTimeOffset.UtcNow, ct)
        .ConfigureAwait(false);
  }

  /// <summary>How many times a claim is re-applied before a version conflict is reported.</summary>
  private const int ClaimAttempts = 5;

  /// <summary>The placeholder a claim carries until the launch answers with the real id.
  ///     <para>IT IS NOT A SESSION ID and is never looked up as one: the runner only tests
  ///     whether a step's session member is null, and a placeholder is not. Its shape makes a
  ///     stranded claim obvious in plan.show.</para></summary>
  internal const string ClaimedSessionId = "launching";

  /// <summary>The step at a position, or a refusal: the caller just read the plan, so a missing
  ///     position is a plan rewritten under it.</summary>
  /// <param name="plan">The plan.</param>
  /// <param name="position">The 1-based position.</param>
  private static PlanStep StepAt(Plan plan, int position)
      => plan.Steps.FirstOrDefault(step => step.Position == position)
          ?? throw new InvalidOperationException(
              $"plan #{plan.Id} has no step at position {position}.");

  /// <summary>The caption the launched cell shows: the plan and the step it works, so a grid of
  ///     several agents says which one is which.</summary>
  /// <param name="plan">The plan.</param>
  /// <param name="step">The step.</param>
  private static string LabelFor(Plan plan, PlanStep step)
      => string.Create(CultureInfo.InvariantCulture,
          $"#{plan.Id} step {step.Position} - {step.Title}");

  /// <summary>The session this launch retires: the one that worked the step before this one, or
  ///     null when this is the first step.
  ///     <para>THE PLAN'S OWN AUTHOR IS RETIRED BY THE START, not here: by the time a step is
  ///     launched the author's turn is already over, and retiring it again would report the
  ///     wrong cell as the one this launch replaced.</para></summary>
  /// <param name="plan">The plan.</param>
  /// <param name="step">The step being launched.</param>
  private static AgentId? PredecessorFor(Plan plan, PlanStep step)
  {
    PlanStep? previous = plan.Steps
        .Where(candidate => candidate.Position < step.Position && candidate.SessionId is not null)
        .OrderByDescending(candidate => candidate.Position)
        .FirstOrDefault();
    return previous?.SessionId is { } id && Guid.TryParseExact(id, "D", out Guid parsed)
        ? new AgentId(parsed)
        : null;
  }
}
