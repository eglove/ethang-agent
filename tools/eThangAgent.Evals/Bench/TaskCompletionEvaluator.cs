using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace eThangAgent.Evals;

/// <summary>Scores one benchmark run by running the task's verifier against the workspace the
///     run worked in: the metric is true when the verifier exits zero.
///     <para>The verifier is the task's own script, run in its own process after the arm has
///     finished, so the score is the artifact's state and never the model's claim about it.
///     A run the arm failed is never scored true, whatever the workspace holds.</para></summary>
internal sealed class TaskCompletionEvaluator : IEvaluator
{
  /// <summary>The completion metric's name in the report.</summary>
  public const string CompletedMetricName = "Task Completed";

  /// <summary>The wall-time metric's name in the report.</summary>
  public const string WallSecondsMetricName = "Wall Seconds";

  /// <summary>The tool-call metric's name in the report.</summary>
  public const string ToolCallsMetricName = "Tool Calls";

  /// <summary>The verifier's own deadline: a hung verifier fails the run instead of holding it.</summary>
  private const int VerifierTimeoutSeconds = 120;

  /// <inheritdoc />
  public IReadOnlyCollection<string> EvaluationMetricNames { get; } =
      [CompletedMetricName, WallSecondsMetricName, ToolCallsMetricName];

  /// <inheritdoc />
  public async ValueTask<EvaluationResult> EvaluateAsync(
      IEnumerable<ChatMessage> messages,
      ChatResponse modelResponse,
      ChatConfiguration? chatConfiguration = null,
      IEnumerable<EvaluationContext>? additionalContext = null,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(messages);
    ArgumentNullException.ThrowIfNull(modelResponse);
    TaskCompletionContext? context = additionalContext?.OfType<TaskCompletionContext>().FirstOrDefault();
    if (context is null)
    {
      return new EvaluationResult(new BooleanMetric(CompletedMetricName, null, "no task context was supplied")
      {
        Interpretation = new EvaluationMetricInterpretation(EvaluationRating.Inconclusive, reason: "no task context was supplied"),
      });
    }

    (bool passed, string reason) = context.ArmError is { } armError
        ? (false, "the arm failed: " + armError)
        : await PowerShellScript.RunAsync(context.VerifierPath, context.WorkspacePath, VerifierTimeoutSeconds).ConfigureAwait(false);
    return new EvaluationResult(
        new BooleanMetric(CompletedMetricName, passed, reason)
        {
          Interpretation = new EvaluationMetricInterpretation(
              passed ? EvaluationRating.Good : EvaluationRating.Unacceptable, failed: !passed, reason: reason),
        },
        new NumericMetric(WallSecondsMetricName, context.WallSeconds),
        new NumericMetric(ToolCallsMetricName, context.ToolCalls));
  }
}
