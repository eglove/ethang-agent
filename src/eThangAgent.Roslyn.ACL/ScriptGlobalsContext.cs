using eThangAgent.CapabilityDomain;
using eThangAgent.ToolDomain;
using eThangAgent.ToolDomain.Verification;

namespace eThangAgent.Roslyn.ACL;

/// <summary>Everything one execution's globals are built from: the capability registry, the two
///     roots, and the per-run state the engine resolves fresh for every call.
///     <para>IT EXISTS SO A HOST CAN SUPPLY ITS OWN GLOBALS TYPE. The exec engine builds
///     <see cref="ScriptGlobals"/> by default, and a host that needs a wider script surface -
///     the workflow runner, whose scripts call <c>Workflow</c> - supplies a factory that answers
///     a subclass instead. The engine derives the script's globals type from the instance it is
///     given, so a member the subclass adds exists for that host's scripts and for no other
///     host's.</para></summary>
/// <param name="Registry">The capability registry this execution dispatches through.</param>
/// <param name="Workspace">The workspace root the script resolves paths against.</param>
/// <param name="Temp">The temp root the script sees.</param>
/// <param name="VerificationSink">The ledger every completed Shell run is recorded in, or null.
///     </param>
/// <param name="ExecBudget">The enclosing call's stated budget, or null when budgetless.
///     </param>
/// <param name="Ceilings">The resource ceilings every spawned program runs under.</param>
/// <param name="Progress">Where printed lines are published as they are printed, or null.
///     </param>
/// <param name="ShellToken">The token synchronous script surfaces honor.</param>
/// <param name="HandoffTurn">Whether this execution belongs to a context-handoff turn, or null
///     when the host refuses nothing.</param>
/// <param name="PlanMode">Whether this execution belongs to a session in plan mode, or null
///     when the host gates nothing.</param>
public sealed record ScriptGlobalsContext(
    ICapabilityRegistry Registry,
    string Workspace,
    string Temp,
    IVerificationLedger? VerificationSink,
    TimeSpan? ExecBudget,
    ScriptCeilings Ceilings,
    ExecOutputProgress? Progress,
    Func<bool>? HandoffTurn,
    CancellationToken ShellToken,
    Func<bool>? PlanMode = null)
{
  /// <summary>The globals an execution gets when its host supplies no factory.</summary>
  public ScriptGlobals Default() => new(Registry, Workspace, Temp,
      verificationSink: VerificationSink, execBudget: ExecBudget, ceilings: Ceilings,
      progress: Progress, handoffTurn: HandoffTurn, shellToken: ShellToken, planMode: PlanMode);
}
