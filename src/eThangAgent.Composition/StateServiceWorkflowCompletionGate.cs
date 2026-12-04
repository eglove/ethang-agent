using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain.Verification;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Composition;

/// <summary>Composition adapter: answers the Workflow Domain's completion-gate question from the
///     Tool Domain's <see cref="CompletionGate"/>.
///     <para>THE DOMAIN ASKS THE QUESTION AND THE TOOL DOMAIN OWNS THE ANSWER; only the
///     composition root may know both.</para>
///     <para>A REFUSAL CARRIES THE GATE'S OWN CODE, so a node that settled without a fresh
///     passing command is refused with the name a caller branches on rather than a sentence it
///     would have to parse.</para></summary>
internal sealed class StateServiceWorkflowCompletionGate(CompletionGate gate)
    : IWorkflowCompletionGate
{
  private readonly CompletionGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));

  public async Task<Result<bool>> EvaluateAsync(string sessionId, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
    CompletionVerdict verdict = await _gate.EvaluateAsync(ct).ConfigureAwait(false);
    return verdict.BlocksCompletion
        ? Result.Failure<bool>(new DomainError(WorkflowCompletionGateCodes.NotFresh, verdict.Message))
        : Result.Success(true);
  }
}
