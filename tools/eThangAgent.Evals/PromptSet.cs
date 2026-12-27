using System.Text.Json;

namespace eThangAgent.Evals;

/// <summary>One prompts.json entry: the prompt under test and the skill activation it expects.
///     <para>An abstention entry (<see cref="ExpectNone"/>) expects nothing to activate; a task
///     entry expects any one of <see cref="Expected"/> to activate.</para></summary>
/// <param name="Id">The prompt's stable identifier.</param>
/// <param name="Prompt">The user message the session is sent.</param>
/// <param name="Expected">The skill names any one of which satisfies the prompt.</param>
/// <param name="ExpectNone">True when the prompt expects no skill to activate.</param>
// Named decision (CA1812): JsonSerializer materializes EvalPrompt instances during
// deserialization - the analyzer cannot see that construction site.
#pragma warning disable CA1812 // Avoid uninstantiated internal classes
internal sealed record EvalPrompt(string Id, string Prompt, string[] Expected, bool ExpectNone);
#pragma warning restore CA1812 // Avoid uninstantiated internal classes

/// <summary>Reads the prompt set and selects the prompts a run is scoped to.</summary>
internal static class PromptSet
{
  private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

  /// <summary>The prompts in a prompts.json document, in file order.</summary>
  /// <param name="json">The document's text.</param>
  public static List<EvalPrompt> Parse(string json) =>
      JsonSerializer.Deserialize<List<EvalPrompt>>(json, Options) ?? [];

  /// <summary>Selects the prompts named by <paramref name="ids"/>, or every prompt when the
  ///     list is empty. An id the set does not carry is refused rather than ignored: a run
  ///     scoped to a mistyped id would silently measure fewer prompts than it reports.</summary>
  /// <param name="prompts">The whole prompt set.</param>
  /// <param name="ids">The prompt ids to select, or an empty list for all of them.</param>
  /// <param name="selected">The selected prompts, in file order.</param>
  /// <param name="error">The refusal, or null when the selection succeeded.</param>
  public static bool TrySelect(IReadOnlyList<EvalPrompt> prompts, IReadOnlyList<string> ids,
      out List<EvalPrompt> selected, out string? error)
  {
    ArgumentNullException.ThrowIfNull(prompts);
    ArgumentNullException.ThrowIfNull(ids);
    selected = [];
    error = null;
    if (ids.Count == 0)
    {
      selected = [.. prompts];
      return true;
    }

    string[] unknown = [.. ids.Where(id => !prompts.Any(prompt => string.Equals(prompt.Id, id, StringComparison.Ordinal)))];
    if (unknown.Length > 0)
    {
      error = "unknown prompt id(s): " + string.Join(", ", unknown);
      return false;
    }

    selected = [.. prompts.Where(prompt => ids.Contains(prompt.Id, StringComparer.Ordinal))];
    return true;
  }
}
