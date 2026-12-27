using System.Diagnostics;
using System.Globalization;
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

  /// <summary>The absolute path of the PowerShell that runs a verifier.</summary>
  private static string PwshPath { get; } = Path.Combine(
      Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe");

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
        : await RunVerifierAsync(context.VerifierPath, context.WorkspacePath).ConfigureAwait(false);
    return new EvaluationResult(
        new BooleanMetric(CompletedMetricName, passed, reason)
        {
          Interpretation = new EvaluationMetricInterpretation(
              passed ? EvaluationRating.Good : EvaluationRating.Unacceptable, failed: !passed, reason: reason),
        },
        new NumericMetric(WallSecondsMetricName, context.WallSeconds),
        new NumericMetric(ToolCallsMetricName, context.ToolCalls));
  }

  /// <summary>Runs the verifier at <paramref name="verifierPath"/> against
  ///     <paramref name="workspacePath"/> and returns whether it exited zero with its output.</summary>
  /// <param name="verifierPath">The verifier script.</param>
  /// <param name="workspacePath">The workspace to judge.</param>
  private static async Task<(bool Passed, string Output)> RunVerifierAsync(string verifierPath, string workspacePath)
  {
    ProcessStartInfo start = new(PwshPath)
    {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
      CreateNoWindow = true,
    };
    start.ArgumentList.Add("-NoProfile");
    start.ArgumentList.Add("-File");
    start.ArgumentList.Add(verifierPath);
    start.ArgumentList.Add(workspacePath);
    using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(VerifierTimeoutSeconds));
    try
    {
      using Process? process = Process.Start(start);
      if (process is null)
      {
        return (false, "the verifier process did not start");
      }

      Task<string> output = process.StandardOutput.ReadToEndAsync(deadline.Token);
      Task<string> error = process.StandardError.ReadToEndAsync(deadline.Token);
      try
      {
        await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
      }
      catch (OperationCanceledException)
      {
        process.Kill(entireProcessTree: true);
        return (false, string.Create(CultureInfo.InvariantCulture, $"the verifier did not finish within {VerifierTimeoutSeconds}s"));
      }

      string text = (await output.ConfigureAwait(false)) + (await error.ConfigureAwait(false));
      return (process.ExitCode == 0, FirstLine(text));
    }
    // Named decision (CA1031): a verifier that cannot start is a failed check, never a run abort.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
    {
      return (false, "the verifier could not run: " + ex.Message);
    }
#pragma warning restore CA1031 // Do not catch general exception types
  }

  /// <summary>The first non-empty line of the verifier's output, which is its reason.</summary>
  private static string FirstLine(string text) =>
      text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? string.Empty;
}
