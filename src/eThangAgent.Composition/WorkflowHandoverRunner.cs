using System.Runtime.CompilerServices;
using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Composition;

/// <summary>The runner a container uses when it owns no run: it publishes the command and answers,
///     and the process that owns a cell performs it.
///     <para>WHY A HANDOVER AT ALL. A workflow's session nodes are harness sessions, and a session
///     is a cell in a tab - which only the app can open. A conversation host that started a run
///     itself would launch nothing for its nodes and report a run that quietly did no work, so
///     the command travels to the process that can perform it.</para>
///     <para>THE ANSWER IS THE HANDOVER, NOT THE OUTCOME. A start that returned only once the run
///     finished would hold the authoring turn open for the whole workflow, which is the opposite
///     of what starting means: the author is done with it.</para>
///     <para>PAUSE AND CANCEL ARE HANDED OVER TOO, for the same reason - the owner holds the
///     runtime's cancellation, and a command that answered without reaching it would report a run
///     stopped while it kept advancing.</para></summary>
/// <param name="store">The definitions, runs and node states.</param>
/// <param name="events">The session's agent event stream.</param>
/// <param name="author">The agent a handover is attributed to, read at publish time.</param>
public sealed class WorkflowHandoverRunner(IWorkflowStore store, IAgentEvents events,
    Func<AgentId> author) : IWorkflowGraphRunner
{
  private readonly IWorkflowStore _store = store ?? throw new ArgumentNullException(nameof(store));
  private readonly IAgentEvents _events = events ?? throw new ArgumentNullException(nameof(events));
  private readonly Func<AgentId> _author = author ?? throw new ArgumentNullException(nameof(author));

  public async Task<Result<bool>> StartAsync(int runId, CancellationToken ct = default) =>
      await HandOverAsync(runId, "started", ct).ConfigureAwait(false);

  public async Task<Result<bool>> ResumeAsync(int runId, CancellationToken ct = default) =>
      await HandOverAsync(runId, "resumed", ct).ConfigureAwait(false);

  public async Task<Result<bool>> PauseAsync(int runId, CancellationToken ct = default) =>
      await HandOverAsync(runId, "pause", ct).ConfigureAwait(false);

  public async Task<Result<bool>> CancelAsync(int runId, CancellationToken ct = default) =>
      await HandOverAsync(runId, "cancel", ct).ConfigureAwait(false);

  /// <summary>This container observes no run: the owner does.</summary>
  /// <param name="runId">The run whose facts would be read.</param>
  /// <param name="ct">Cancellation.</param>
  public async IAsyncEnumerable<WorkflowGraphEvent> EventsAsync(int runId,
      [EnumeratorCancellation] CancellationToken ct = default)
  {
    _ = runId;
    await Task.CompletedTask.ConfigureAwait(false);
    _ = ct;
    yield break;
  }

  /// <summary>Publishes one command for the owning process and answers that it was handed over.
  ///     </summary>
  /// <param name="runId">The run the command names.</param>
  /// <param name="change">The command's tag.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<bool>> HandOverAsync(int runId, string change, CancellationToken ct)
  {
    Result<WorkflowRun> run = await _store.GetRunAsync(runId, ct).ConfigureAwait(false);
    if (!run.IsSuccess)
    {
      return Result.Failure<bool>(run.Error);
    }

    _events.Publish(new WorkflowChangedEvent(_author(), DateTimeOffset.UtcNow, run.Value.WorkflowId,
        runId, change, null));
    return Result.Success(true);
  }
}
