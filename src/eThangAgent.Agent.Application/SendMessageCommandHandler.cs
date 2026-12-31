using System.Globalization;
using eThangAgent.AgentDomain;
using eThangAgent.ConversationDomain;
using eThangAgent.HookDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using eThangAgent.ToolDomain.Verification;
using Ag = eThangAgent.AgentDomain.Agent;

namespace eThangAgent.Agent.Application;

/// <summary>The root-resolution seam, grouped: the holder that rebuilds the root agent when its model changes and the resolver that picks the model to serve each turn.</summary>
public sealed record RootTurnServices(RootAgentHolder Holder, RootAgentResolver Resolver);

/// <summary>The verification-gate collaborators, grouped: the gate deciding when a nudge is due and the resolver of the files changed since the last verification run.</summary>
public sealed record VerificationCollaborators(
    VerificationGate Gate,
    Func<IReadOnlyList<(string Path, DateTimeOffset ModifiedUtc)>> ChangedFilesResolver);

/// <summary>Sends a user message through the agent loop and runs workspace-authored hooks at the turn's hook points.</summary>
/// <remarks>Root model resolution: when the <see cref="RootTurnServices"/> seam is supplied, each turn first resolves the model to serve, rebuilds the root agent when the model changed, and surfaces resolution notices via the onNotice callback.</remarks>
public class SendMessageCommandHandler(
    Ag? agent = null,
    Conversation? conversation = null,
    IAgentInbox? inbox = null,
    RootTurnServices? rootTurn = null,
    VerificationCollaborators? verification = null,
    ExperimentGate? experimentGate = null,
    IHookRunner? hookRunner = null)
{
  private readonly Ag? _agent = agent;
  private readonly Conversation? _conversation = conversation;
  private readonly IAgentInbox? _inbox = inbox;
  private readonly RootTurnServices? _rootTurn = rootTurn;
  private readonly VerificationCollaborators? _verification = verification;
  private readonly ExperimentGate? _experimentGate = experimentGate;
  private readonly IHookRunner? _hookRunner = hookRunner;

  /// <summary>Cap on hook-initiated turns per user turn, so a hook that always posts a user message cannot loop forever.</summary>
  private const int MaxHookTurns = 10;

  public async Task<Result<string>> Handle(SendMessageCommand command,
      TurnCallbacks? callbacks = null,
      Action<string>? onNotice = null,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(command);
    Ag active;
    try
    {
      Result<Ag> resolved = await ResolveAgentAsync(onNotice, ct).ConfigureAwait(false);
      if (!resolved.IsSuccess)
      {
        return Result.Failure<string>(resolved.Error);
      }
      active = resolved.Value;
    }
    catch (OperationCanceledException)
    {
      return Result.Failure<string>(new DomainError(Ag.TurnCancelledCode, RuntimeErrors.TurnCancelled));
    }

    int iterations = 0;
    TurnCallbacks counted = CountIterations(callbacks, () => iterations++);

    if (_hookRunner is { } startRunner && _conversation is { } startConversation)
    {
      await RunStartTurnHooksAsync(startRunner, startConversation, callbacks, onNotice, ct).ConfigureAwait(false);
    }

    Result<string> result = await active.SendMessage(command.Text, counted, _inbox,
        command.ImageParts, command.UserMessageId, ct).ConfigureAwait(false);
    if (ct.IsCancellationRequested)
    {
      return result;
    }

    if (result.IsSuccess)
    {
      ApplyVerificationGate(callbacks);
      await ApplyExperimentGateAsync(callbacks, ct).ConfigureAwait(false);
    }

    return await RunHookTurnsAsync(active, callbacks, onNotice, result, iterations, ct).ConfigureAwait(false);
  }

  /// <summary>Runs the start-turn hooks before the turn's first model call. Their posted messages are already in the conversation, so the turn's first request reads them.</summary>
  private static async Task RunStartTurnHooksAsync(IHookRunner runner, Conversation conversation,
      TurnCallbacks? callbacks, Action<string>? onNotice, CancellationToken ct)
  {
    HookTurn turn = new("starting", 0, conversation.Messages.Count);
    List<HookMessage> posted = [];
    List<string> notices = [];
    await CollectAsync(runner, HookPoint.StartTurn, turn, posted, notices, ct).ConfigureAwait(false);
    Surface(posted, notices, callbacks, onNotice);
  }

  /// <summary>Runs end-turn hooks after each settled turn and turn-failed hooks after a failed one. A hook that posts a user message starts another turn with that message as input, up to MaxHookTurns hook-initiated turns per user turn.</summary>
  private async Task<Result<string>> RunHookTurnsAsync(Ag active, TurnCallbacks? callbacks,
      Action<string>? onNotice, Result<string> currentResult, int iterations, CancellationToken ct)
  {
    if (_hookRunner is not { } runner || _conversation is not { } conv)
    {
      return currentResult;
    }

    Result<string> result = currentResult;
    int lastIterations = iterations;
    int hookTurns = 0;

    while (hookTurns < MaxHookTurns)
    {
      HookTurn turn = new(result.IsSuccess ? "success" : "failure", lastIterations, conv.Messages.Count);
      List<HookMessage> posted = [];
      List<string> notices = [];
      await CollectAsync(runner, HookPoint.EndTurn, turn, posted, notices, ct).ConfigureAwait(false);
      if (!result.IsSuccess)
      {
        await CollectAsync(runner, HookPoint.TurnFailed, turn, posted, notices, ct).ConfigureAwait(false);
      }
      Surface(posted, notices, callbacks, onNotice);

      HookMessage? next = posted.FirstOrDefault(m => m.Role == "user");
      if (next is null)
      {
        break;
      }

      hookTurns++;
      int turnIterations = 0;
      TurnCallbacks counted = CountIterations(callbacks, () => turnIterations++);
      result = await active.SendMessage(next.Text, counted, _inbox, null,
          next.MessageId?.ToString("D", CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
      lastIterations = turnIterations;
      if (result.IsSuccess)
      {
        ApplyVerificationGate(callbacks);
        await ApplyExperimentGateAsync(callbacks, ct).ConfigureAwait(false);
      }
    }

    return result;
  }

  /// <summary>Runs one hook point and collects its posted messages and notices.</summary>
  private static async Task CollectAsync(IHookRunner runner, HookPoint point, HookTurn turn,
      List<HookMessage> posted, List<string> notices, CancellationToken ct)
  {
    Result<HookRunOutcome> outcome = await runner.RunAsync(point, turn, ct).ConfigureAwait(false);
    if (!outcome.IsSuccess)
    {
      notices.Add($"hook '{point.Name}' could not run: {outcome.Error.Message}");
      return;
    }

    posted.AddRange(outcome.Value.Posted);
    notices.AddRange(outcome.Value.Notices);
  }

  /// <summary>Surfaces hook notices through the notice callback and hook-posted system messages through the system-message callback.</summary>
  private static void Surface(IReadOnlyList<HookMessage> posted, IReadOnlyList<string> notices,
      TurnCallbacks? callbacks, Action<string>? onNotice)
  {
    foreach (string notice in notices)
    {
      onNotice?.Invoke(notice);
    }
    foreach (HookMessage message in posted.Where(m => m.Role == "system"))
    {
      callbacks?.OnSystemMessage?.Invoke(message.Text);
    }
  }

  /// <summary>Wraps the turn's callbacks so each provider response increments the iteration count.</summary>
  private static TurnCallbacks CountIterations(TurnCallbacks? callbacks, Action onIteration)
  {
    TurnCallbacks source = callbacks ?? new TurnCallbacks();
    return source with
    {
      OnIterationEnd = () =>
      {
        onIteration();
        source.OnIterationEnd?.Invoke();
      },
    };
  }

  /// <summary>Gate B (spec #24): one bounded verification nudge per turn when files changed without a fresh verification run.</summary>
  private void ApplyVerificationGate(TurnCallbacks? callbacks)
  {
    if (_verification is not { } collaborators || collaborators.Gate is not { Enabled: true } gate)
    {
      return;
    }

    string? nudge = gate.NudgeLine(collaborators.ChangedFilesResolver());
    if (nudge is null || _conversation is null)
    {
      return;
    }

    _conversation.AddSystemMessage(nudge);
    callbacks?.OnSystemMessage?.Invoke(nudge);
  }

  /// <summary>Gate C: one bounded experiment nudge per turn when this session left a prediction without a verdict.</summary>
  private async Task ApplyExperimentGateAsync(TurnCallbacks? callbacks, CancellationToken ct)
  {
    if (_experimentGate is null || _conversation is null)
    {
      return;
    }

    string? nudge = await _experimentGate.NudgeLineAsync(ct).ConfigureAwait(false);
    if (nudge is null)
    {
      return;
    }

    _conversation.AddSystemMessage(nudge);
    callbacks?.OnSystemMessage?.Invoke(nudge);
  }

  /// <summary>Resolves the agent to serve this turn. When the root holder/resolver seam is wired, runs pre-turn model resolution, rebuilds the agent when the model changed, and surfaces any notice.</summary>
  private async Task<Result<Ag>> ResolveAgentAsync(Action<string>? onNotice, CancellationToken ct)
  {
    if (_rootTurn is not { } services)
    {
      return _agent is { } built
          ? Result.Success(built)
          : throw new InvalidOperationException(
              "SendMessageCommandHandler has no agent and no root holder; one must be supplied.");
    }

    Result<(ModelConfig Config, string? Notice)> resolution = await services.Resolver.ResolveAsync(ct)
        .ConfigureAwait(false);
    if (!resolution.IsSuccess)
    {
      return Result.Failure<Ag>(resolution.Error);
    }

    (ModelConfig config, string? notice) = resolution.Value;
    if (notice is not null)
    {
      onNotice?.Invoke(notice);
    }

    return Result.Success(services.Holder.Build(services.Holder.Current, config));
  }
}
