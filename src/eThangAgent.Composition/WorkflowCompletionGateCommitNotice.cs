using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Composition;

/// <summary>Composition adapter: renders the completion gate's verdict as the ADVISORY line
///     <c>git_commit</c> appends. The same gate that refuses a workflow node completion speaks
///     here, so the two attach points can never disagree about the session's state - only about
///     how loudly they say it.</summary>
internal sealed class WorkflowCompletionGateCommitNotice(IWorkflowCompletionGate gate)
    : ICommitCompletionNotice
{
  private readonly IWorkflowCompletionGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));

  public async Task<string?> NoticeAsync(CancellationToken ct = default)
  {
    Result<bool> allowed = await _gate.EvaluateAsync("commit", ct).ConfigureAwait(false);
    return allowed.IsSuccess
        ? null
        : "[warning] " + allowed.Error.Message + " (the commit proceeded.)";
  }
}
