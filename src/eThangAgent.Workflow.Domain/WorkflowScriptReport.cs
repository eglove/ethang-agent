namespace eThangAgent.WorkflowDomain;

/// <summary>One reason a script was refused: where the fault is and what is wrong.
///     <para>THE LINE AND COLUMN ARE THE POINT. A script is code, so a refusal that did not say
///     where the fault sits would leave the author to find it - and a compile error is the one
///     failure a workflow author can fix without running anything.</para></summary>
/// <param name="Line">The 1-based line the fault sits on, or 0 when it belongs to no single
///     place.</param>
/// <param name="Column">The 1-based column the fault sits on, or 0 when it belongs to no single
///     place.</param>
/// <param name="Message">What is wrong, as the compiler stated it.</param>
public sealed record WorkflowScriptError(int Line, int Column, string Message)
{
  /// <summary>The error as one line: where it is, then what is wrong.</summary>
  public override string ToString() =>
      Line > 0
          ? $"line {Line}, column {Column}: {Message}"
          : Message;
}

/// <summary>The outcome of validating a script: whether it compiles, and every reason it does
///     not.
///     <para>A REPORT IS NEVER A REFUSAL. Validation always answers with a report, so a caller can
///     render 'invalid, here is why' without distinguishing it from 'the tool broke'.</para>
///     <para>AN EMPTY ERROR LIST IS THE ONLY PROOF OF VALIDITY. <see cref="IsValid"/> is derived
///     from it rather than stored beside it, so a report cannot claim validity while carrying
///     errors.</para></summary>
/// <param name="Errors">Every reason the script was refused, in the order the compiler reported
///     them.</param>
public sealed record WorkflowScriptReport(IReadOnlyList<WorkflowScriptError> Errors)
{
  /// <summary>A report for a script that compiles.</summary>
  public static WorkflowScriptReport Valid { get; } = new([]);

  /// <summary>True when the script compiles.</summary>
  public bool IsValid => Errors.Count == 0;

  /// <summary>A report carrying one reason the script was refused.</summary>
  /// <param name="error">The reason.</param>
  public static WorkflowScriptReport Invalid(WorkflowScriptError error)
  {
    ArgumentNullException.ThrowIfNull(error);
    return new([error]);
  }

  /// <summary>A report carrying every reason the script was refused.</summary>
  /// <param name="errors">The reasons.</param>
  public static WorkflowScriptReport Invalid(IReadOnlyList<WorkflowScriptError> errors)
  {
    ArgumentNullException.ThrowIfNull(errors);
    return new(errors);
  }

  /// <summary>The report as one line per fault.</summary>
  public IReadOnlyList<string> Lines() => [.. Errors.Select(error => error.ToString())];
}
