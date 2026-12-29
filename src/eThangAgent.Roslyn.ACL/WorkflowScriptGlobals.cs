using eThangAgent.CapabilityDomain;
using eThangAgent.ToolDomain;
using eThangAgent.ToolDomain.Verification;

namespace eThangAgent.Roslyn.ACL;

/// <summary>The globals a WORKFLOW script sees: everything an exec program sees, plus
///     <c>Workflow</c>.
///     <para>THE EXEC TOOL'S GLOBALS DO NOT CARRY IT. A workflow's progress is remembered by
///     re-running its script and skipping the calls already recorded, so <c>Workflow</c> exists
///     only where a host supplies a replay engine - and an exec program, which has none, must not
///     be able to compile a call to it. The engine derives the script's globals type from the
///     instance it is handed, so the member exists for exactly the hosts that supplied it.</para>
///     </summary>
/// <param name="registry">The capability registry this execution dispatches through.</param>
/// <param name="workspace">The workspace root the script resolves paths against.</param>
/// <param name="temp">The temp root the script sees.</param>
/// <param name="context">The host's replay engine.</param>
/// <param name="captureStdout">Whether to capture Console.Out.</param>
/// <param name="verificationSink">The ledger every completed Shell run is recorded in, or null.
///     </param>
/// <param name="execBudget">The enclosing call's stated budget, or null when budgetless.</param>
/// <param name="ceilings">The resource ceilings every spawned program runs under.</param>
/// <param name="progress">Where printed lines are published as they are printed, or null.
///     </param>
/// <param name="handoffTurn">Whether this execution belongs to a context-handoff turn, or null
///     when the host refuses nothing.</param>
/// <param name="shellToken">The run's cancellation token, which synchronous script surfaces
///     honor and which cancelling a run fires.</param>
public sealed class WorkflowScriptGlobals(ICapabilityRegistry registry, string workspace, string temp,
    IWorkflowCallContext context, bool captureStdout = true,
    IVerificationLedger? verificationSink = null, TimeSpan? execBudget = null,
    ScriptCeilings? ceilings = null, ExecOutputProgress? progress = null,
    Func<bool>? handoffTurn = null, CancellationToken shellToken = default)
    : ScriptGlobals(registry, workspace, temp, captureStdout, verificationSink, execBudget, ceilings,
        progress: progress, handoffTurn: handoffTurn, shellToken: shellToken)
{
  /// <summary>The workflow surface: <c>Workflow.Step</c>, <c>Workflow.Agent</c>,
  ///     <c>Workflow.Parallel</c>, <c>Workflow.ParallelSettled</c>, <c>Workflow.Value</c>,
  ///     <c>Workflow.Log</c> and <c>Workflow.Fail</c>.</summary>
  public WorkflowScriptApi Workflow { get; } = new(context, shellToken);
}
