using System.Globalization;
using Microsoft.Extensions.AI.Evaluation;

namespace eThangAgent.Evals;

/// <summary>What one benchmark run produced, carried into the evaluator as evaluation context:
///     where the work happened, the verifier that judges it, and the run's cost side.</summary>
/// <param name="workspacePath">The workspace the arm worked in.</param>
/// <param name="verifierPath">The verifier script that decides completion.</param>
/// <param name="armError">The arm's failure, or null when it completed.</param>
/// <param name="wallSeconds">How long the arm took.</param>
/// <param name="toolCalls">How many tool calls the arm made.</param>
internal sealed class TaskCompletionContext(string workspacePath, string verifierPath, string? armError,
    double wallSeconds, int toolCalls)
    : EvaluationContext(ContextName, Describe(workspacePath, armError))
{
  /// <summary>The context's name, which is how the evaluator finds it.</summary>
  public const string ContextName = "Task Completion";

  /// <summary>The workspace the arm worked in.</summary>
  public string WorkspacePath { get; } = workspacePath;

  /// <summary>The verifier script that decides completion.</summary>
  public string VerifierPath { get; } = verifierPath;

  /// <summary>The arm's failure, or null when it completed.</summary>
  public string? ArmError { get; } = armError;

  /// <summary>How long the arm took.</summary>
  public double WallSeconds { get; } = wallSeconds;

  /// <summary>How many tool calls the arm made.</summary>
  public int ToolCalls { get; } = toolCalls;

  private static string Describe(string workspace, string? error) =>
      error is null
          ? $"workspace: {workspace}"
          : string.Create(CultureInfo.InvariantCulture, $"workspace: {workspace}; arm error: {error}");
}
