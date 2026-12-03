using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain;

/// <summary>Answers whether a workflow document is runnable, without running it and without
///     saving it.
///     <para>THE SEAM TAKES A STRING AND RETURNS A REPORT. The document type, the graph and the
///     runtime that builds them stay behind the ACL, so the domain never learns what a workflow
///     is made of - only whether the text a model wrote will execute.</para>
///     <para>VALIDATION NEEDS NO MODEL. Building the graph constructs executors and invokes
///     nothing, so a validator that reaches a provider has reached it for no reason.</para>
///     </summary>
public interface IWorkflowYamlValidator
{
  /// <summary>Validates <paramref name="yaml"/> and returns the report.
  ///     <para>An unrunnable document is a SUCCESSFUL call carrying an invalid report - that is
  ///     the answer, not a failure. The <c>Result</c> fails only for a fault in the call itself,
  ///     such as a null document.</para></summary>
  /// <param name="yaml">The document to validate.</param>
  Result<WorkflowValidationReport> Validate(string yaml);
}
