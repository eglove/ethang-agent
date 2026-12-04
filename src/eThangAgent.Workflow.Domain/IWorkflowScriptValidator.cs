using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain;

/// <summary>Answers whether a workflow script compiles, without running it and without saving it.
///     <para>THE SEAM TAKES SOURCE AND RETURNS A REPORT. The compiler, its diagnostics and the
///     assembly it would emit stay behind the ACL, so the domain never learns what a workflow
///     script is made of - only whether the text a model or a person wrote will execute.</para>
///     <para>VALIDATION RUNS NO SCRIPT. Compiling reads the text and emits nothing, so a
///     validator that reached a provider, a session or a shell has reached it for no reason.
///     </para></summary>
public interface IWorkflowScriptValidator
{
  /// <summary>Validates <paramref name="script"/> and returns the report.
  ///     <para>A script that does not compile is a SUCCESSFUL call carrying an invalid report -
  ///     that is the answer, not a failure. The <c>Result</c> fails only for a fault in the call
  ///     itself, such as a null script.</para></summary>
  /// <param name="script">The script to compile.</param>
  Result<WorkflowScriptReport> Validate(string script);
}
