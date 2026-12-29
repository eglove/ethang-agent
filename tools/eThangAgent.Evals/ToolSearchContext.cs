using System.Globalization;
using Microsoft.Extensions.AI.Evaluation;

namespace eThangAgent.Evals;

/// <summary>The expectation one tool-search scenario is scored against, carried into the
///     evaluator as evaluation context.</summary>
/// <param name="expectedActions">The action names any one of which satisfies the prompt.</param>
/// <param name="requireSearch">True when the session must call Tools.Search before dispatching.
///     </param>
/// <param name="invoked">The capability action names the session's exec programs invoked.</param>
/// <param name="searched">True when a session program called Tools.Search.</param>
/// <param name="error">The session's failure, or null when it completed.</param>
internal sealed class ToolSearchContext(IReadOnlyList<string> expectedActions, bool requireSearch,
    IReadOnlyList<string> invoked, bool searched, string? error)
    : EvaluationContext(ContextName, Describe(expectedActions, requireSearch, error))
{
  /// <summary>The context's name, which is how the evaluator finds it among the contexts a
  ///     scenario supplies.</summary>
  public const string ContextName = "Tool Search Expectation";

  /// <summary>The action names any one of which satisfies the prompt.</summary>
  public IReadOnlyList<string> ExpectedActions { get; } = expectedActions;

  /// <summary>True when the session must call Tools.Search before dispatching.</summary>
  public bool RequireSearch { get; } = requireSearch;

  /// <summary>The capability action names the session's exec programs invoked.</summary>
  public IReadOnlyList<string> Invoked { get; } = invoked;

  /// <summary>True when a session program called Tools.Search.</summary>
  public bool Searched { get; } = searched;

  /// <summary>The session's failure, or null when it completed.</summary>
  public string? Error { get; } = error;

  private static string Describe(IReadOnlyList<string> expected, bool requireSearch, string? error)
  {
    string want = string.Join(", ", expected) + (requireSearch ? " (after Tools.Search)" : string.Empty);
    return error is null
        ? $"expected: {want}"
        : string.Create(CultureInfo.InvariantCulture, $"expected: {want}; session error: {error}");
  }
}
