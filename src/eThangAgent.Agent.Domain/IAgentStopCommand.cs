using eThangAgent.SharedKernel;

namespace eThangAgent.AgentDomain;

/// <summary>The seam that stops an agent this session's own runtime does not own: a background
///     agent runs in a container of its own, so the only surface that can stop it is the shell
///     that holds every session. A host that wires no stop port leaves <c>agent.cancel</c>
///     reaching only the agents its own runtime owns.</summary>
public interface IAgentStopCommand
{
  /// <summary>Force-stops one agent by its id.</summary>
  /// <param name="agentId">The agent to stop.</param>
  /// <param name="ct">Cancellation.</param>
  /// <returns>The stopped agent's id, or the refusal the shell answered with.
  ///     <c>NotFound</c> when no session in the workspace holds that id, and <c>NotRunning</c>
  ///     when the agent is idle.</returns>
  Task<Result<AgentId>> StopAsync(AgentId agentId, CancellationToken ct = default);
}
