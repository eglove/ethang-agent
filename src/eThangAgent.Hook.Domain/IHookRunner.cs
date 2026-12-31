using eThangAgent.SharedKernel;

namespace eThangAgent.HookDomain;

/// <summary>Runs workspace-authored hook scripts at a hook point.
///     <para>THE SCRIPT SEES THE FULL HARNESS API: Tools.*, Shell, Output, Workspace,
///     PathResolver, Temp - the same surface a workflow script sees - plus Hook, which
///     posts user and system messages to the conversation.</para>
///     <para>A hook that posts a user message at HookPoint.EndTurn keeps the session going:
///     the message is appended to the conversation and another turn runs. A hook that posts
///     nothing lets the session settle.</para>
///     <para>A hook that throws, fails to compile, or has an unknown name does not fail the
///     turn: the problem is reported as a notice in the outcome and the other hooks and the
///     session continue normally.</para></summary>
public interface IHookRunner
{
  /// <summary>Runs every hook script whose stem names <paramref name="point"/>, in file-name
  ///     order, and returns the messages the hooks posted and the notices for any hook that
  ///     could not run.</summary>
  /// <param name="point">The hook point to run.</param>
  /// <param name="turn">Read-only facts about the current turn.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<HookRunOutcome>> RunAsync(HookPoint point, HookTurn turn, CancellationToken ct = default);
}
