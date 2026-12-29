using System.Globalization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace eThangAgent.Evals;

/// <summary>Scores one tool-search session: the metric is true when the session invoked one of
///     the expected capability actions, called Tools.Search first when the prompt requires it,
///     and did not fail. The expectation travels in <see cref="ToolSearchContext"/>; the
///     actions and the search call are read from the exec programs the scenario carries as
///     <c>exec</c> function calls on the evaluated response.</summary>
internal sealed class ToolSearchEvaluator : IEvaluator
{
  /// <summary>The metric's name in the report.</summary>
  public const string MetricName = "Tool Search";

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
    ToolSearchContext? expectation = additionalContext?.OfType<ToolSearchContext>().FirstOrDefault();
    return ValueTask.FromResult(expectation is null
        ? new EvaluationResult(new BooleanMetric(MetricName, null, "no expectation was supplied for this scenario")
        {
          Interpretation = new EvaluationMetricInterpretation(EvaluationRating.Inconclusive, reason: "no expectation was supplied for this scenario"),
        })
        : Score(expectation, Actions(modelResponse), Searched(modelResponse)));
  }

  /// <summary>The scored result for one expectation and what the session's programs did.
  ///     </summary>
  private static EvaluationResult Score(ToolSearchContext expectation, IReadOnlyList<string> actions, bool searched)
  {
    bool matched = expectation.ExpectedActions.Count == 0
        || expectation.ExpectedActions.Any(expected =>
            actions.Contains(expected, StringComparer.OrdinalIgnoreCase));
    bool searchOk = !expectation.RequireSearch || searched;
    bool correct = expectation.Error is null && matched && searchOk;
    string got = actions.Count == 0 ? "none" : string.Join(",", actions);
    string want = string.Join(",", expectation.ExpectedActions);
    string searchText = searched ? "searched" : "no search";
    string reason = expectation.Error is null
        ? string.Create(CultureInfo.InvariantCulture,
            $"invoked {got}; expected {want}; {searchText}")
        : $"the session failed before it produced a result: {expectation.Error}";
    return new EvaluationResult(new BooleanMetric(MetricName, correct, reason)
    {
      Interpretation = new EvaluationMetricInterpretation(
          correct ? EvaluationRating.Good : EvaluationRating.Unacceptable, failed: !correct, reason: reason),
    });
  }

  /// <summary>Every capability action the response's exec programs invoked.</summary>
  private static IReadOnlyList<string> Actions(ChatResponse response) =>
      [.. Programs(response).SelectMany(ToolSearch.InvokedActions)
          .Distinct(StringComparer.Ordinal)];

  /// <summary>True when any of the response's exec programs called Tools.Search.</summary>
  private static bool Searched(ChatResponse response) =>
      Programs(response).Any(ToolSearch.UsesSearch);

  /// <summary>The exec program texts the response's function calls carry.</summary>
  private static IReadOnlyList<string> Programs(ChatResponse response) =>
      [.. response.Messages
          .SelectMany(message => message.Contents)
          .OfType<FunctionCallContent>()
          .Where(call => string.Equals(call.Name, "exec", StringComparison.Ordinal))
          .Select(call => call.Arguments is not null && call.Arguments.TryGetValue("program", out object? value)
              ? value as string : null)
          .Where(program => !string.IsNullOrWhiteSpace(program))
          .Select(program => program!)];
}
