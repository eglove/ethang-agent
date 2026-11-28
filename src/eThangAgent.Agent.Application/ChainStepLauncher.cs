using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Agent.Application;

/// <summary>Claims a step, launches its session, and corrects the claim to the real id.
///     <para>ONE SEQUENCE, SHARED. A step started from a role's own completion act (a verdict,
///     a refinement) needs exactly what an ordinary advance does: the claim is what makes the
///     new session's ownership check pass, and a launch that fails must release the claim so the
///     step stays available rather than parked behind a session that never existed. Two copies
///     of that order is two chances to get it wrong.</para>
///     <para>IT TAKES THE RESUME LAUNCH PORT, not the advance's host: these completions can
///     arrive from the child host, which starts a session through the wire but has no shell.
///     </para></summary>
internal static class ChainStepLauncher
{
  /// <summary>Claims and starts <paramref name="step"/>, answering with the new session's id.
  ///     </summary>
  /// <param name="chains">The chain application service.</param>
  /// <param name="launch">Starts the session.</param>
  /// <param name="chain">The chain the step belongs to.</param>
  /// <param name="step">The step to start.</param>
  /// <param name="now">The clock.</param>
  /// <param name="ct">Cancellation.</param>
  internal static async Task<Result<string>> ClaimAndStartAsync(ChainService chains,
      IChainResumeLaunchPort launch, Chain chain, ChainStep step, DateTimeOffset now,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(chains);
    ArgumentNullException.ThrowIfNull(launch);
    ArgumentNullException.ThrowIfNull(chain);
    ArgumentNullException.ThrowIfNull(step);

    string provisional = ChainStep.PlaceholderPrefix + Guid.NewGuid().ToString("N");
    Result<Chain> claimed = await chains
        .ClaimStepAsync(chain.Id, step.Position, provisional, now, ct).ConfigureAwait(false);
    if (!claimed.IsSuccess)
    {
      return Result.Failure<string>(claimed.Error);
    }

    Result<string> started = await launch
        .StartResumedSessionAsync(new ChainStepAssignment(chain.Id, chain.PlanId, step.Position,
            null).WithRole(step.Role), ct).ConfigureAwait(false);
    if (!started.IsSuccess)
    {
      _ = await chains.ReleaseStepAsync(chain.Id, step.Position, ChainActor.Harness, now, ct)
          .ConfigureAwait(false);
      return started;
    }

    Result<Chain> reassigned = await chains
        .ReassignStepAsync(chain.Id, step.Position, started.Value, now, ct).ConfigureAwait(false);
    return reassigned.IsSuccess
        ? started
        : Result.Failure<string>(new DomainError(ChainAdvanceCode.ClaimNotCorrected,
            $"chain #{chain.Id} step {step.Position} was started as session {started.Value} but its "
            + $"claim could not be corrected to it ({reassigned.Error.Code}: {reassigned.Error.Message})."));
  }
}
