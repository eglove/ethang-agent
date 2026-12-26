using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace eThangAgent.Evals;

/// <summary>Scores one session against the skill its prompt expects: the metric is true when
///     an expected skill was activated, or when the prompt expects none and nothing activated.
///     <para>The expectation travels in <see cref="SkillActivationContext"/>; the activated
///     names travel as the <c>skill_view</c> function calls on the response being evaluated.
///     A scenario with no expectation, or one whose session failed, is never scored true.</para></summary>
internal sealed class SkillActivationEvaluator : IEvaluator
{
  /// <summary>The metric's name in the report.</summary>
  public const string MetricName = "Skill Activation";

  /// <inheritdoc />
  public IReadOnlyCollection<string> EvaluationMetricNames { get; } = [MetricName];

  /// <inheritdoc />
  public ValueTask<EvaluationResult> EvaluateAsync(
      IEnumerable<ChatMessage> messages,
      ChatResponse modelResponse,
      ChatConfiguration? chatConfiguration = null,
      IEnumerable<EvaluationContext>? additionalContext = null,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(messages);
    ArgumentNullException.ThrowIfNull(modelResponse);
    SkillActivationContext? expectation = additionalContext?.OfType<SkillActivationContext>().FirstOrDefault();
    return ValueTask.FromResult(expectation is null
        ? new EvaluationResult(new BooleanMetric(MetricName, null, "no expectation was supplied for this scenario")
        {
          Interpretation = new EvaluationMetricInterpretation(EvaluationRating.Inconclusive, reason: "no expectation was supplied for this scenario"),
        })
        : Score(expectation, Activated(modelResponse)));
  }

  /// <summary>The scored result for one expectation and the skills the session activated.</summary>
  private static EvaluationResult Score(SkillActivationContext expectation, IReadOnlyList<string> activated)
  {
    bool correct = expectation.Error is null && (expectation.ExpectNone
        ? activated.Count == 0
        : activated.Any(name => expectation.ExpectedSkills.Contains(name, StringComparer.OrdinalIgnoreCase)));
    string got = activated.Count == 0 ? "none" : string.Join(",", activated);
    string want = expectation.ExpectNone ? "none" : string.Join(",", expectation.ExpectedSkills);
    string reason = expectation.Error is null
        ? $"activated {got}; expected {want}"
        : $"the session failed before it produced a result: {expectation.Error}";
    return new EvaluationResult(new BooleanMetric(MetricName, correct, reason)
    {
      Interpretation = new EvaluationMetricInterpretation(
          correct ? EvaluationRating.Good : EvaluationRating.Unacceptable, failed: !correct, reason: reason),
    });
  }

  /// <summary>The skill names the response's function calls viewed.</summary>
  private static IReadOnlyList<string> Activated(ChatResponse response) =>
      [.. response.Messages
          .SelectMany(message => message.Contents)
          .OfType<FunctionCallContent>()
          .Where(call => string.Equals(call.Name, "skill_view", StringComparison.Ordinal))
          .Select(call => call.Arguments is not null && call.Arguments.TryGetValue("name", out object? value) ? value as string : null)
          .Where(name => !string.IsNullOrWhiteSpace(name))
          .Select(name => name!)
          .Distinct(StringComparer.OrdinalIgnoreCase)];
}
