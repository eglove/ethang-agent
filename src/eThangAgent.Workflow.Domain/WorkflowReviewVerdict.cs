using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain;

/// <summary>What a reviewer concluded about one version of a workflow.</summary>
public enum WorkflowReviewVerdict
{
  /// <summary>The work may advance.</summary>
  Approve,

  /// <summary>The work goes back for a fix.</summary>
  Deny,

  /// <summary>The work may advance once the findings are addressed.</summary>
  ApproveWithConditions,
}

/// <summary>The one place a <see cref="WorkflowReviewVerdict"/> becomes text and back.
///     <para>STRICT, NOT LENIENT: only the three exact tokens decode. A case-insensitive match
///     would be a silent coercion at a boundary that must be exact, and the review brief
///     publishes the exact spelling, so a conforming reviewer writes it. An unknown value is a
///     NAMED failure that quotes what it saw, never a default.</para></summary>
public static class WorkflowReviewVerdictCodec
{
  private const string ApproveToken = "approve";
  private const string DenyToken = "deny";
  private const string ConditionsToken = "approve-with-conditions";

  /// <summary>Every allowed token, in the order the review brief publishes them.</summary>
  public static IReadOnlyList<string> Tokens { get; } = [ApproveToken, DenyToken, ConditionsToken];

  /// <summary>The stored text for <paramref name="verdict"/>.</summary>
  /// <param name="verdict">The verdict to encode.</param>
  public static string Encode(WorkflowReviewVerdict verdict) => verdict switch
  {
    WorkflowReviewVerdict.Approve => ApproveToken,
    WorkflowReviewVerdict.Deny => DenyToken,
    WorkflowReviewVerdict.ApproveWithConditions => ConditionsToken,
    _ => throw new ArgumentOutOfRangeException(nameof(verdict), verdict,
        "not a workflow review verdict."),
  };

  /// <summary>Reads a verdict. Fails with <c>UnknownVerdict</c> naming the value it saw.
  ///     <para>A null or blank value fails the same way rather than reading as an approve: the
  ///     safe direction for a gate is 'not a verdict', never 'probably fine'.</para></summary>
  /// <param name="value">The text to read.</param>
  public static Result<WorkflowReviewVerdict> Decode(string? value) => value switch
  {
    ApproveToken => Result.Success(WorkflowReviewVerdict.Approve),
    DenyToken => Result.Success(WorkflowReviewVerdict.Deny),
    ConditionsToken => Result.Success(WorkflowReviewVerdict.ApproveWithConditions),
    _ => Result.Failure<WorkflowReviewVerdict>(Unknown(value)),
  };

  /// <summary>True when <paramref name="verdict"/> is a defined member.</summary>
  /// <param name="verdict">The verdict to check.</param>
  public static bool IsDefined(WorkflowReviewVerdict verdict) => Enum.IsDefined(verdict);

  private static DomainError Unknown(string? value)
  {
    string seen = string.IsNullOrWhiteSpace(value) ? "(none)" : value;
    return new DomainError("UnknownVerdict",
        $"'{seen}' is not a workflow review verdict; the allowed values are "
        + string.Join(", ", Tokens) + ".");
  }
}
