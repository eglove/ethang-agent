using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Workflow.ACL.Tests;

/// <summary>A completion gate that answers from a script, so a node's refusal is observable
///     without a shell ledger or a workspace.
///     <para>IT RECORDS WHICH SESSION IT WAS ASKED ABOUT, because the gate is asked once per
///     settled session and about that session - a gate asked about the wrong id would refuse the
///     wrong work.</para></summary>
internal sealed class FakeWorkflowCompletionGate : IWorkflowCompletionGate
{
  private readonly List<string> _asked = [];

  /// <summary>Whether the gate allows completion.</summary>
  public bool Allowed { get; init; } = true;

  /// <summary>A gate that could not answer, or null when it answers.</summary>
  public DomainError? Error { get; init; }

  /// <summary>The refusal sentence a disallowed gate carries.</summary>
  public string Refusal { get; init; } = "[completion gate] This claim is unbacked: no command has exited 0 in this session.";

  /// <summary>Every session id the gate was asked about, in order.</summary>
  public IReadOnlyList<string> Asked => _asked;

  public Task<Result<bool>> EvaluateAsync(string sessionId, CancellationToken ct = default)
  {
    _asked.Add(sessionId);
    return Task.FromResult(Error is not null
        ? Result.Failure<bool>(Error)
        : Result.Success(Allowed));
  }
}
