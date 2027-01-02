using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.AgentDomain;

public partial class Agent
{
  /// <summary>The per-iteration context-pressure phase: the shrink observation, the threshold
  ///     prune, and the turn-local auto-prune backstop. It runs BEFORE a model call, so what it
  ///     decides is what that call sends.</summary>
  internal async Task ManageContextAsync(TurnState state, TurnCallbacks? callbacks,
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
    // A prune that failed blocks the backstop for the rest of the turn: the conversation did not
    // shrink, so utilization would re-fire every iteration.
    state.AutoPruneBlocked = pruned || shrinkObserved;
  }

  /// <summary>ONE logical provider call: the request is sent, and a TRANSIENT failure retries the
  ///     SAME request after the policy's wait, up to <see cref="TurnRetryPolicy.MaxAttempts"/>
  ///     attempts and <see cref="TurnRetryPolicy.TotalBudget"/> of total waiting per turn. Text the
  ///     failed attempt streamed is withdrawn before the retry notice and the wait, so an observer
  ///     ends up showing the successful answer once.
  ///     <para>NOTHING IS REWOUND IN THE CONVERSATION: a failed attempt appended no assistant
  ///     message, so every attempt carries a byte-identical request.</para>
  ///     <para>A code that is not transient returns its failure untouched, to be handled by the
  ///     caller. A cancellation during the wait surfaces as the turn's cancellation, never as a
  ///     turn fault.</para></summary>
  internal async Task<ModelResponse> SendTurnAsync(TurnState state, TurnCallbacks? callbacks,
      CancellationToken ct)
  {
    while (true)
    {
      state.RetryAttempts++;
      Result<ModelResponse> result = await StreamOnceAsync(callbacks, state, ct).ConfigureAwait(false);
      if (state.ReasoningLoopTripped)
      {
        state.ReasoningLoopTripped = false;
        BreakReasoningLoop(state, callbacks);
        continue;
      }

      if (result.IsSuccess)
      {
        state.RetryAttempts = 0;
        state.RetrySlept = TimeSpan.Zero;
        return result.Value;
      }

      if (await RetryOrFailAsync(result.Error, state, callbacks, ct).ConfigureAwait(false) is { } failure)
      {
        throw new ModelProviderException(failure);
      }
    }
  }

  /// <summary>Decides what one failed attempt means: hand a drop verdict back to the walk, retry the
  ///     same request after the policy's wait, or end the turn. Null means the caller may send again -
  ///     the overflow recovery ran; a failure is this attempt's terminal result.
  ///     <para>A DROP VERDICT IS THE WALK'S, NOT THE TURN'S. It is returned unclassified and without a
  ///     retry, so the model that could not serve is dropped rather than retried, no turn-failure line
  ///     is written for a turn that goes on to succeed, and the text it streamed is withdrawn before
  ///     the next entry answers.</para></summary>
  private async Task<DomainError?> RetryOrFailAsync(DomainError failure, TurnState state,
      TurnCallbacks? callbacks, CancellationToken ct)
  {
    if (state.Walk is not null && TurnRetryPolicy.IsDropVerdict(failure.Code))
    {
      state.RetryAttempts = 0;
      state.RetrySlept = TimeSpan.Zero;
      WithdrawStreamedText(callbacks, state);
      return failure;
    }

    TimeSpan retryDelay = TurnRetryPolicy.ComputeDelay(state.RetryAttempts, Jitter());
    if (!ShouldRetry(failure, state, retryDelay))
    {
      state.RetryAttempts = 0;
      state.RetrySlept = TimeSpan.Zero;
      return await ClassifyFailureAsync(failure, state, callbacks, ct).ConfigureAwait(false);
    }

    Func<TimeSpan, CancellationToken, Task> wait = _turnRetryDelay ?? TurnRetryPolicy.SleepAsync;
    return await WaitForRetryAsync(wait, retryDelay, state, callbacks, failure, ct).ConfigureAwait(false);
  }

  /// <summary>A failed provider call that the retry policy will not retry: the caller-stop check,
  ///     the one-shot overflow recovery, or the transcript turn-failure line. Null means recovery
  ///     ran and the caller may re-send; a failure is the turn's terminal result.</summary>
  private async Task<DomainError?> ClassifyFailureAsync(DomainError error, TurnState state,
      TurnCallbacks? callbacks, CancellationToken ct)
  {
    // A caller stop that landed DURING the provider call arrives here as a provider failure: the
    // ACL maps every OperationCanceledException to ProviderTimeout and cannot tell a caller stop
    // from a genuine timeout. Our own ct is the authority for who cancelled — take the interruption
    // path (repair + TurnCancelled), never a "[turn failed] ProviderTimeout" line for the user's
    // own stop.
    if (ct.IsCancellationRequested || error.Code is TurnCancelledCode)
    {
      RepairInterruptedToolCalls();
      return new DomainError(TurnCancelledCode, RuntimeErrors.TurnCancelled);
    }

    // Context-window overflow recovery: the provider ACL's distinct code is the seam — the domain
    // knows nothing about HTTP. One forced prune (the utilization check cannot see the drift that
    // just overflowed) and one re-send of the SAME request; a second overflow fails the turn.
    if (error.Code is ContextWindowExceededCode && !state.OverflowRecovered)
    {
      Result<string>? recovered = await RecoverFromContextOverflowAsync(error, state, callbacks, ct)
          .ConfigureAwait(false);
      if (recovered is null)
      {
        state.OverflowRecovered = true;
        // The monitor's utilization report predates the overflow — re-running the threshold check
        // on it would prune again on stale state. The turn rests the backstop here exactly as a
        // successful threshold prune does.
        state.AutoPruneBlocked = true;
        return null;
      }

      return recovered.Error;
    }

    // The failure becomes part of the transcript: a turn that dies on a provider error must not
    // leave the conversation ending on a bare tool result with no record of why — the model (and
    // any resumed session) reads this line.
    string failure = $"{TurnFailedPrefix}Error [{error.Code}]: {error.Message}";
    Conversation.AddSystemMessage(failure);
    callbacks?.OnSystemMessage?.Invoke(failure);
    return error;
  }

  /// <summary>Withdraws the failed attempt's text, states the retry notice, and waits the policy's
  ///     delay. Null means the wait completed and the request may be sent again; a failure is the
  ///     turn's cancellation, which ends it.</summary>
  private async Task<DomainError?> WaitForRetryAsync(
      Func<TimeSpan, CancellationToken, Task> wait, TimeSpan delay, TurnState state,
      TurnCallbacks? callbacks, DomainError failure, CancellationToken ct)
  {
    WithdrawStreamedText(callbacks, state);
    callbacks?.OnStreamRetrying?.Invoke(state.RetryAttempts + 1, delay, failure.Message);
    DomainError? cancelled = await WaitAsync(wait, delay, ct).ConfigureAwait(false);
    if (cancelled is not null)
    {
      return cancelled;
    }

    state.RetrySlept += delay;
    return null;
  }

  /// <summary>True when the same request is worth sending again: it failed with a transient code
  ///     and the policy still allows another attempt within its bounds.</summary>
  private static bool ShouldRetry(DomainError failure, TurnState state, TimeSpan delay) =>
      TurnRetryPolicy.IsTransient(failure.Code)
      && TurnRetryPolicy.AllowsRetry(state.RetryAttempts, state.RetrySlept, delay);

  /// <summary>One attempt's provider call, with both delta observers counting what the attempt
  ///     streamed so the rewind decision can be made from the count. The reasoning stream is
  ///     watched by the loop guard, which cancels this attempt's linked token when the
  ///     reasoning repeats so the request stops mid-stream.</summary>
  private async Task<Result<ModelResponse>> StreamOnceAsync(TurnCallbacks? callbacks,
      TurnState state, CancellationToken ct)
  {
    state.StreamedDeltas = 0;
    state.ReasoningLoopTripped = false;
    state.ReasoningGuard.Reset();
    using CancellationTokenSource attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
    Action<string>? contentDelta =
        WrapStreamStamp(CountDeltas(callbacks?.OnContentDelta, state), StreamFragmentKinds.Content);
    Action<string>? observedReasoning =
        WrapStreamStamp(CountDeltas(callbacks?.OnReasoningDelta, state), StreamFragmentKinds.Reasoning);
    void ReasoningDelta(string text)
    {
      observedReasoning?.Invoke(text);
      if (!state.ReasoningLoopTripped && state.ReasoningGuard.Observe(text))
      {
        state.ReasoningLoopTripped = true;
        attemptCts.Cancel();
      }
    }
    // Snapshot, not view: Conversation.Messages is a live wrapper over the growing list, so handing
    // it out directly would let every consumer of this request (retries, logging, tests) read
    // messages added by later iterations.
    ModelRequest request = new([.. Conversation.Messages], _turnPrefix.Tools,
        JoinInstructions(_turnPrefix.SystemPrompt, state.ProviderInstructions), _sessionId);
    // The attempt's own provider and config when a walk entered an entry; the agent's own
    // otherwise, which is the single-model shape every unwired caller keeps.
    return await (state.AttemptProvider ?? _provider).SendStreamingAsync(
        state.AttemptConfig ?? Config, request, contentDelta, ReasoningDelta, attemptCts.Token)
        .ConfigureAwait(false);
  }

  /// <summary>Handles one tripped reasoning loop: withdraws the looping text from the stream
  ///     observer, then states the loop-guard nudge for the re-sent request or ends the turn
  ///     when the nudge budget is spent.</summary>
  private void BreakReasoningLoop(TurnState state, TurnCallbacks? callbacks)
  {
    WithdrawStreamedText(callbacks, state);
    state.RetryAttempts = 0;
    HandleReasoningLoop(state, callbacks, state.ReasoningGuard);
  }

  /// <summary>States the loop-guard nudge for a model whose reasoning repeated itself — naming the
  ///     sentence that recurred when the guard that tripped is known — or ends the turn once the
  ///     turn's nudge budget is spent.</summary>
  internal void HandleReasoningLoop(TurnState state, TurnCallbacks? callbacks,
      ReasoningLoopGuard? guard = null)
  {
    if (state.ReasoningLoopNudges >= MaxReasoningLoopNudges)
    {
      InjectSystemLine(ReasoningLoopStopLine, callbacks);
      throw new ModelProviderException(new DomainError(ReasoningLoopStopCode, RuntimeErrors.ReasoningLoopStop));
    }

    state.ReasoningLoopNudges++;
    InjectSystemLine(ReasoningLoopNudgeFor(guard), callbacks);
  }

  /// <summary>Withdraws the text a failed attempt streamed: the retry carries the same request, so a
  ///     prefix left in place would be followed by the retry's own text and the answer would read
  ///     twice. A no-op when the attempt streamed nothing.</summary>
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
  private async Task<DomainError?> WaitAsync(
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
      return new DomainError(TurnCancelledCode, RuntimeErrors.TurnCancelled);
    }
  }

  private static Action<string>? CountDeltas(Action<string>? turnCallback, TurnState state)
      => turnCallback is { } forward
          ? text =>
          {
            state.StreamedDeltas++;
            forward(text);
          }
  : null;

  /// <summary>Composes the stream-fragment callback: the stamp fires first (liveness), then the
  ///     turn callback if present. Neither present means null — the provider receives no callback
  ///     at all, byte-identical to legacy.</summary>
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
}
