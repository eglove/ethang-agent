using System.Globalization;
using Microsoft.Extensions.AI.Evaluation;

namespace eThangAgent.Evals;

/// <summary>The expectation one skill-activation scenario is scored against, carried into the
///     evaluator as evaluation context.</summary>
/// <param name="expectedSkills">The skill names any one of which satisfies the prompt.</param>
/// <param name="expectNone">True when the prompt expects no skill to activate.</param>
/// <param name="error">The session's failure, or null when it completed.</param>
internal sealed class SkillActivationContext(IReadOnlyList<string> expectedSkills, bool expectNone, string? error)
    : EvaluationContext(ContextName, Describe(expectedSkills, expectNone, error))
{
  /// <summary>The context's name, which is how the evaluator finds it among the contexts a
  ///     scenario supplies.</summary>
  public const string ContextName = "Skill Activation Expectation";

  /// <summary>The skill names any one of which satisfies the prompt.</summary>
  public IReadOnlyList<string> ExpectedSkills { get; } = expectedSkills;

  /// <summary>True when the prompt expects no skill to activate.</summary>
  public bool ExpectNone { get; } = expectNone;

  /// <summary>The session's failure, or null when it completed.</summary>
  public string? Error { get; } = error;

  private static string Describe(IReadOnlyList<string> expected, bool expectNone, string? error)
  {
    string want = expectNone ? "no skill" : string.Join(", ", expected);
    return error is null
        ? $"expected: {want}"
        : string.Create(CultureInfo.InvariantCulture, $"expected: {want}; session error: {error}");
  }
}
