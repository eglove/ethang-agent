using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>How a launched session's settlement is observed: its node's outcome, once the session
///     can no longer change.
///     <para>THE TAB OWNS THE WAIT, NOT THE GRAPH. A node's session is a cell in this tab, so its
///     settlement arrives on this tab's stream; the graph runner asks a question it can state and
///     the tab answers from the fact it holds.</para>
///     <para>IT IS A SEAM SO THE RUNNER IS TESTABLE WITHOUT A WINDOW. The runner's subject is the
///     order it retires and launches in, and a test that had to build a session to observe that
///     would be testing the session instead.</para></summary>
internal interface ISessionSettlementObserver
{
  /// <summary>Waits for one session to settle and answers its node's outcome.</summary>
  /// <param name="sessionId">The session to wait for.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<WorkflowSessionOutcome>> AwaitAsync(AgentId sessionId, CancellationToken ct = default);
}
