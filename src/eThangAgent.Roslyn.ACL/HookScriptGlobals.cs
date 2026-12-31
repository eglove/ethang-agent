using eThangAgent.CapabilityDomain;
using eThangAgent.ConversationDomain;
using eThangAgent.HookDomain;
using eThangAgent.ToolDomain;
using eThangAgent.ToolDomain.Verification;

namespace eThangAgent.Roslyn.ACL;

/// <summary>The globals a HOOK script sees: everything an exec script sees, plus
///     <c>Hook</c>.</summary>
/// <param name="registry">The capability registry.</param>
/// <param name="workspace">The workspace root.</param>
/// <param name="temp">The temp root.</param>
/// <param name="conversation">The conversation hooks post to.</param>
/// <param name="turn">Read-only facts about the current turn.</param>
/// <param name="captureStdout">Whether to capture Console.Out.</param>
/// <param name="verificationSink">Shell run ledger, or null.</param>
/// <param name="execBudget">The enclosing call's stated budget.</param>
/// <param name="ceilings">Resource ceilings for spawned programs.</param>
/// <param name="progress">Where printed lines are published.</param>
/// <param name="handoffTurn">Context-handoff turn flag, or null.</param>
/// <param name="planMode">Plan mode flag, or null.</param>
/// <param name="shellToken">Cancellation token for synchronous surfaces.</param>
public sealed class HookScriptGlobals(ICapabilityRegistry registry, string workspace, string temp,
    Conversation conversation, HookTurn turn, bool captureStdout = true,
    IVerificationLedger? verificationSink = null, TimeSpan? execBudget = null,
    ScriptCeilings? ceilings = null, ExecOutputProgress? progress = null,
    Func<bool>? handoffTurn = null, Func<bool>? planMode = null,
    CancellationToken shellToken = default)
    : ScriptGlobals(registry, workspace, temp, captureStdout, verificationSink, execBudget, ceilings,
        progress: progress, handoffTurn: handoffTurn, shellToken: shellToken, planMode: planMode)
{
  /// <summary>The hook surface: Hook.User(text), Hook.System(text), Hook.Turn.</summary>
  public HookApi Hook { get; } = new(conversation, turn);
}
