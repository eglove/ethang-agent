using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain;

/// <summary>Starts, advances, pauses and resumes a run, and streams the facts it produces.
///     <para>EVERY COMMAND ANSWERS WITH A <see cref="Result"/>. A run that cannot start - an
///     unknown id, a run something is already driving, a script that does not compile - is a
///     named refusal, not an exception and not a silent no-op.</para>
///     <para>THE STREAM IS THE PROGRESS, SO NOTHING POLLS. A caller that wants to know where a
///     run stands subscribes; the runner publishes a fact when something happens rather than a
///     caller asking whether it has.</para>
///     <para>THE IMPLEMENTATION IS THE ACL'S. The graph runtime, its checkpoint manager and its
///     event types never cross this seam.</para></summary>
public interface IWorkflowGraphRunner
{
  /// <summary>Starts a Pending run and returns once the run has been handed to the runtime.
  ///     Fails with <c>RunNotFound</c>, <c>InvalidTransition</c>, or <c>InvalidWorkflowYaml</c>.
  ///     </summary>
  /// <param name="runId">The run to start.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<bool>> StartAsync(int runId, CancellationToken ct = default);

  /// <summary>Resumes a run from its journal, whatever status it holds, without re-running the
  ///     calls the journal records as succeeded. Fails with <c>RunNotFound</c>,
  ///     <c>InvalidTransition</c> when something is already driving the run, or
  ///     <c>InvalidWorkflowScript</c> when the script no longer compiles.</summary>
  /// <param name="runId">The run to resume.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<bool>> ResumeAsync(int runId, CancellationToken ct = default);

  /// <summary>Pauses a Running run at its next node boundary. Fails with <c>RunNotFound</c> or
  ///     <c>InvalidTransition</c>.</summary>
  /// <param name="runId">The run to pause.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<bool>> PauseAsync(int runId, CancellationToken ct = default);

  /// <summary>Cancels a run and its in-flight sessions. Fails with <c>RunNotFound</c> or
  ///     <c>InvalidTransition</c>.</summary>
  /// <param name="runId">The run to cancel.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<bool>> CancelAsync(int runId, CancellationToken ct = default);

  /// <summary>The facts a run produces, from the moment of subscription until the run settles or
  ///     <paramref name="ct"/> cancels. An unknown run id yields an empty sequence rather than
  ///     throwing.</summary>
  /// <param name="runId">The run to observe.</param>
  /// <param name="ct">Cancellation.</param>
  IAsyncEnumerable<WorkflowGraphEvent> EventsAsync(int runId, CancellationToken ct = default);
}
