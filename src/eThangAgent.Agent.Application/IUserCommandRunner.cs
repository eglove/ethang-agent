using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Agent.Application;

/// <summary>Runs one user command (the ! chat command) against the session's
///     workspace. Implemented by <see cref="UserCommandRunner"/>; hosts and surfaces
///     depend on this seam, not the concrete runner.</summary>
public interface IUserCommandRunner
{
  /// <summary>Runs <paramref name="command"/> and books its result. <paramref
  ///     name="onOutputLine"/> receives each output line as the process writes it.</summary>
  Task<Result<CommandRun>> RunAsync(string command, Action<string>? onOutputLine = null,
      CancellationToken ct = default);
}
