using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Transport.ACL;

namespace eThangAgent.Composition;

/// <summary>The composition adapter for <c>IAgentStopCommand</c>: emits a stop request through
///     the live turn's session-request channel and answers with the stopped agent's id, or the
///     shell's typed refusal verbatim.
///     <para>WHY THE CHANNEL: a background agent runs in a container of its own, and the model
///     that asks to stop it runs in a host process that holds no reference to that container.
///     The only object that holds every session is the app, and the session-request channel is
///     the wire that already reaches it for a launch.</para></summary>
public sealed class WireAgentStopPort(SessionRequestChannel channel) : IAgentStopCommand
{
  private readonly SessionRequestChannel _channel = channel ?? throw new ArgumentNullException(nameof(channel));

  /// <inheritdoc />
  public async Task<Result<AgentId>> StopAsync(AgentId agentId, CancellationToken ct = default)
  {
    SessionRequestPayload payload = new(Guid.NewGuid().ToString("N"), Prompt: string.Empty)
    {
      StopAgentId = agentId.ToString(),
    };
    Result<string> answered = await _channel.RequestAsync(payload, ct).ConfigureAwait(false);
    return answered.IsSuccess
        ? ParseStoppedId(answered.Value)
        : Result.Failure<AgentId>(answered.Error);
  }

  /// <summary>The stopped id the app answered with, strictly parsed: an id this build cannot
  ///     address is refused now rather than followed into a later call.</summary>
  /// <param name="answered">The app's answer.</param>
  private static Result<AgentId> ParseStoppedId(string answered)
      => Guid.TryParseExact(answered, "D", out Guid parsed)
          ? Result.Success(new AgentId(parsed))
          : Result.Failure<AgentId>(new DomainError("SessionResponseMalformed",
              "the app answered a stop with an agent id that is not a GUID: '" + answered + "'."));
}
