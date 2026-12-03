using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain;

/// <summary>Launches a harness session for a session node and answers once it settles.
///     <para>THE DOMAIN ASKS, THE DESKTOP LAUNCHES. The launch path belongs to the desktop, so
///     this port is the whole of the dependency: the graph runner that needs a session for a
///     node asks a question it can state, and the composition root binds the real launcher to
///     it.</para>
///     <para>THE CALL COMPLETES WHEN THE SESSION SETTLES, never before. A node does not advance
///     while its session is still working, and nothing polls: the implementation awaits the
///     settlement fact it already holds.</para>
///     <para>A FAILURE TO LAUNCH IS A FAILED RESULT, not an exception. A session that ran and
///     failed is a SUCCESSFUL call carrying a Failed outcome, because the node did settle - the
///     two are different facts and a caller acts on them differently.</para></summary>
public interface IWorkflowSessionRunner
{
  /// <summary>Launches the session <paramref name="request"/> describes and returns its outcome
  ///     once it settles.</summary>
  /// <param name="request">What the node asks for.</param>
  /// <param name="ct">Cancellation; cancelling the run cancels its in-flight sessions.</param>
  Task<Result<WorkflowSessionOutcome>> RunAsync(WorkflowSessionRequest request,
      CancellationToken ct = default);
}
