using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Workflow.ACL;

/// <summary>Answers whether a workflow script compiles, by compiling it with the harness's own
///     exec engine.
///     <para>IT COMPILES, IT DOES NOT RUN. The engine's validation path reads the compilation's
///     diagnostics and never emits or loads an assembly, so a validator that reached a provider,
///     a session or a shell has reached it for no reason - and the leak contract in
///     <c>CSharpScriptExecEngine</c> stays intact because nothing
///     is materialized.</para>
///     <para>THE GLOBALS TYPE IS THE WORKFLOW'S, NOT THE EXEC TOOL'S. A script that calls
///     <c>Workflow.Step</c> compiles only against the wider globals, so validating it against the
///     plain ones would refuse every real workflow script for a missing member.</para>
///     <para>THE NATIVE-INTEROP GATE COMES WITH THE COMPILATION. The engine's validation adds the
///     gate's own findings to the diagnostics, so a script carrying a <c>DllImport</c> is refused
///     here for the same reason and with the same message an exec program gets.</para></summary>
/// <param name="engine">The exec engine whose compilation path is reused.</param>
public sealed class ScriptWorkflowValidator(IExecEngine engine) : IWorkflowScriptValidator
{
  private readonly IExecEngine _engine = engine ?? throw new ArgumentNullException(nameof(engine));

  /// <inheritdoc />
  public Result<WorkflowScriptReport> Validate(string script)
  {
    if (script is null)
    {
      return Result.Failure<WorkflowScriptReport>(new DomainError("InvalidArgument",
          "validate needs a script; the script was null."));
    }

    if (string.IsNullOrWhiteSpace(script))
    {
      return Result.Success(WorkflowScriptReport.Invalid(new WorkflowScriptError(0, 0,
          "the script is blank; a workflow script needs at least one statement.")));
    }

    // THE ENGINE'S VALIDATION IS SYNCHRONOUS WORK BEHIND AN ASYNC SHAPE: it reads
    // GetDiagnostics on a compilation and allocates no assembly, so waiting for it here is
    // waiting for a CPU-bound call rather than for I/O.
    Result<IReadOnlyList<ExecParseError>> parsed = _engine
        .ValidateAsync(new ExecProgram(script), CancellationToken.None)
        .GetAwaiter().GetResult();
    return parsed.IsSuccess
        ? Result.Success(Report(parsed.Value))
        : Result.Failure<WorkflowScriptReport>(parsed.Error);
  }

  /// <summary>The engine's diagnostics as the domain's report.</summary>
  /// <param name="errors">The errors the compilation reported.</param>
  private static WorkflowScriptReport Report(IReadOnlyList<ExecParseError> errors) =>
      errors.Count == 0
          ? WorkflowScriptReport.Valid
          : WorkflowScriptReport.Invalid([.. errors.Select(error =>
              new WorkflowScriptError(error.Line, error.Column, error.Message))]);
}
