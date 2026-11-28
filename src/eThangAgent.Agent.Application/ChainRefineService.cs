using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Agent.Application;

/// <summary>The named refusals completing a refine step produces.</summary>
public static class ChainRefineCode
{
  /// <summary>The session holds no refine step, so its completion moves no chain.</summary>
  public const string NotARefineStep = "ChainRefineNotARefineStep";
}

/// <summary>What completing a refine step did, stated so the refiner's caller can report it.
///     <para>A REFINE STEP'S COMPLETION IS ITS OWN ACT, not a plan write. The refiner's work is
///     the plan, but the plan step it sits at belongs to the implementer that will do that work -
///     so a Done written there claims work nobody did. This outcome is the record of the
///     completion that actually happened: the refine step settled, and the cursor moved.</para>
///     </summary>
/// <param name="ChainId">The chain the completion moved.</param>
/// <param name="Position">The refine step that settled.</param>
/// <param name="StartedPosition">The step started next, or null when none was.</param>
/// <param name="SessionId">The session started for the next step, or null.</param>
/// <param name="Reason">Why nothing was started, or null.</param>
public sealed record ChainRefineOutcome(int ChainId, int Position, int? StartedPosition,
    string? SessionId, string? Reason)
{
  /// <summary>True when a session was started for the step after this one.</summary>
  public bool Started => SessionId is not null;
}

/// <summary>Settles a refine step and advances the chain (the refine role's completion act).
///     <para>WHY THE ROLE NEEDS ITS OWN ACT. A refine step's session makes the plan executable
///     and then completes. The only completion the harness understood was a plan step marked
///     Done, and a refine step sits at a plan position that carries IMPLEMENTATION work - so the
///     refiner's completion wrote a Done for work nobody had done. The plan record, which is the
///     execution record a reader trusts, was false at that position from the moment the chain
///     started.</para>
///     <para>THE REVIEW ROLE HAD THE SAME DEFECT and was fixed the same way: it got
///     <c>chain.judge</c>, which settles its own step, and its brief stopped telling it to write
///     a plan Done. This is that fix applied to the other role.</para>
///     <para>IT USES THE RESUME LAUNCH PORT, not the advance's host, for the reason the verdict
///     service does: a refine step can complete from the child host, which starts a session
///     through the wire but has no shell.</para>
///     <para>THE RULE IS <see cref="ChainAdvancePolicy"/>; this class only performs what the
///     rule decided.</para></summary>
/// <param name="chains">The chain application service.</param>
/// <param name="launch">Starts the session the advance names.</param>
public sealed class ChainRefineService(ChainService chains, IChainResumeLaunchPort launch)
{
  private readonly ChainService _chains = chains ?? throw new ArgumentNullException(nameof(chains));
  private readonly IChainResumeLaunchPort _launch = launch ?? throw new ArgumentNullException(nameof(launch));

  /// <summary>Settles the refine step <paramref name="sessionId"/> holds and advances.
  ///     <para>IDEMPOTENT: a step that already settled advances nothing, so a refiner that
  ///     completes twice does not start two successors.</para></summary>
  /// <param name="chainId">The chain the refiner belongs to.</param>
  /// <param name="sessionId">The refining session.</param>
  /// <param name="now">The clock.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task<Result<ChainRefineOutcome>> CompleteAsync(int chainId, string sessionId,
      DateTimeOffset now, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
    Result<Chain> loaded = await _chains.GetAsync(chainId, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return Result.Failure<ChainRefineOutcome>(loaded.Error);
    }

    Chain chain = loaded.Value;
    ChainStep? step = chain.Steps.FirstOrDefault(candidate =>
        string.Equals(candidate.SessionId, sessionId, StringComparison.Ordinal));
    if (step is null || !step.Role.IsRefine)
    {
      return Result.Failure<ChainRefineOutcome>(new DomainError(ChainRefineCode.NotARefineStep,
          $"session {sessionId} holds no refine step of chain #{chainId}, so its completion moves nothing. "
          + "An implementer completes by marking its plan step Done; a reviewer completes through chain.judge."));
    }

    if (step.Status is ChainStepStatus.Done or ChainStepStatus.Skipped)
    {
      return Result.Success(new ChainRefineOutcome(chainId, step.Position, null, null,
          "the refine step had already settled."));
    }

    Result<Chain> settled = await _chains.SettleStepAsync(chainId, step.Position,
        ChainStepStatus.Done, ChainActor.Session(sessionId), null, now, ct).ConfigureAwait(false);
    return settled.IsSuccess
        ? await AdvanceAsync(settled.Value, step.Position, now, ct).ConfigureAwait(false)
        : Result.Failure<ChainRefineOutcome>(settled.Error);
  }

  /// <summary>Moves the cursor exactly as an ordinary completion does, because a refine step's
  ///     completion is not a different kind of progress.</summary>
  /// <param name="chain">The chain as it stands after the refine step settled.</param>
  /// <param name="position">The refine step's position.</param>
  /// <param name="now">The clock.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<ChainRefineOutcome>> AdvanceAsync(Chain chain, int position,
      DateTimeOffset now, CancellationToken ct)
  {
    ChainAdvance next = ChainAdvancePolicy.Next(chain);
    return next.Kind switch
    {
      ChainAdvanceKind.CompleteChain => await CompleteAsync(chain, position, now, ct)
          .ConfigureAwait(false),
      ChainAdvanceKind.StartStep => await StartNextAsync(chain, position, next.Position!.Value,
          now, ct).ConfigureAwait(false),
      ChainAdvanceKind.Blocked or ChainAdvanceKind.Refused or ChainAdvanceKind.NotInAChain
          or ChainAdvanceKind.AlreadySettled => Result.Success(new ChainRefineOutcome(chain.Id,
              position, null, null, next.Reason)),
      _ => Result.Failure<ChainRefineOutcome>(new DomainError("UnknownAdvanceKind",
          $"{next.Kind} is not a chain advance kind; the set is closed.")),
    };
  }

  /// <summary>Every step settled, so the chain is finished.</summary>
  /// <param name="chain">The chain to complete.</param>
  /// <param name="position">The refine step's position.</param>
  /// <param name="now">The clock.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<ChainRefineOutcome>> CompleteAsync(Chain chain, int position,
      DateTimeOffset now, CancellationToken ct)
  {
    Result<Chain> completed = await _chains
        .SetStatusAsync(chain.Id, ChainStatus.Completed, ChainActor.Harness, now, ct)
        .ConfigureAwait(false);
    return completed.IsSuccess
        ? Result.Success(new ChainRefineOutcome(chain.Id, position, null, null, null))
        : Result.Failure<ChainRefineOutcome>(completed.Error);
  }

  /// <summary>The step after the refine, started exactly as an ordinary advance starts one.
  ///     </summary>
  /// <param name="chain">The chain to advance.</param>
  /// <param name="position">The refine step's position.</param>
  /// <param name="next">The position to start.</param>
  /// <param name="now">The clock.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<ChainRefineOutcome>> StartNextAsync(Chain chain, int position,
      int next, DateTimeOffset now, CancellationToken ct)
  {
    ChainStep step = chain.StepAt(next)!;
    Result<string> started = await ChainStepLauncher
        .ClaimAndStartAsync(_chains, _launch, chain, step, now, ct).ConfigureAwait(false);
    return started.IsSuccess
        ? Result.Success(new ChainRefineOutcome(chain.Id, position, next, started.Value, null))
        : Result.Failure<ChainRefineOutcome>(started.Error);
  }
}
