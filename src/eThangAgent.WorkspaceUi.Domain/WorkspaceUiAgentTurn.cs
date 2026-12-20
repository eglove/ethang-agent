using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.WorkspaceUiDomain;

/// <summary>What a workspace UI asks an agent to do: one turn in a background session.
///     <para>A BLANK PROMPT IS REFUSED: an agent started with nothing to do would park until a
///     human typed into it.</para></summary>
/// <param name="Prompt">The turn's text. Non-blank.</param>
/// <param name="Label">The caption the session's record carries, or null for the workspace name.</param>
/// <param name="Choice">The model choice to serve the turn - the ordered model list, the
///     routing variant, the retention tier, effort, and the sampling knobs - or null to
///     inherit the workspace's own stored choice in full. A choice that names only some
///     members overrides those and keeps the rest of the workspace's choice.</param>
public sealed record WorkspaceUiAgentTurn(string Prompt, string? Label = null,
    ModelChoice? Choice = null)
{
  /// <summary>True when this turn names work an agent can start from.</summary>
  public bool IsRunnable => !string.IsNullOrWhiteSpace(Prompt);
}

/// <summary>How one turn settled: the session that ran it, whether it succeeded, and what it
///     reported.</summary>
/// <param name="SessionId">The session's id.</param>
/// <param name="Succeeded">True when the turn completed.</param>
/// <param name="Report">What the session reported, or why it failed.</param>
public sealed record WorkspaceUiAgentOutcome(string SessionId, bool Succeeded, string? Report);

/// <summary>Runs one turn in a background agent session of this workspace and answers when the
///     turn settles.
///     <para>IT ANSWERS WHEN THE TURN ENDS, NOT WHEN THE AGENT IS LAUNCHED: the caller receives
///     the report the turn produced, which is what a UI asking the agent a question needs.
///     </para>
///     <para>EVERY FAILURE IS A TYPED <see cref="DomainError"/>: a turn that could not start,
///     or one that settled without succeeding, is a value the caller branches on.</para>
///     </summary>
public interface IWorkspaceUiAgentTurns
{
  /// <summary>Runs one turn and answers how it settled.</summary>
  /// <param name="turn">The work the turn starts from.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<WorkspaceUiAgentOutcome>> RunAsync(WorkspaceUiAgentTurn turn,
      CancellationToken ct = default);
}
