using System.Text.Json;

namespace eThangAgent.Evals;

/// <summary>One tool-search prompt: the user message under test, the capability actions any one
///     of which satisfies it, and whether the session must have searched for the tool before
///     dispatching.</summary>
/// <param name="Id">The prompt's stable identifier.</param>
/// <param name="Prompt">The user message the session is sent.</param>
/// <param name="ExpectedActions">The action names any one of which satisfies the prompt.</param>
/// <param name="RequireSearch">True when the session must call Tools.Search before dispatching.
///     </param>
// Named decision (CA1812): JsonSerializer materializes ToolSearchPrompt instances during
// deserialization - the analyzer cannot see that construction site.
#pragma warning disable CA1812 // Avoid uninstantiated internal classes
internal sealed record ToolSearchPrompt(string Id, string Prompt, string[] ExpectedActions,
    bool RequireSearch);
#pragma warning restore CA1812 // Avoid uninstantiated internal classes

/// <summary>Reads the tool-search prompt set and selects the prompts a run is scoped to.</summary>
internal static class ToolSearchPromptSet
{
  private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

  /// <summary>The prompts in a tool-search prompts document, in file order.</summary>
  /// <param name="json">The document's text.</param>
  public static List<ToolSearchPrompt> Parse(string json) =>
      JsonSerializer.Deserialize<List<ToolSearchPrompt>>(json, Options) ?? [];

  /// <summary>Selects the prompts named by <paramref name="ids"/>, or every prompt when the
  ///     list is empty. An id the set does not carry is refused rather than ignored.</summary>
  /// <param name="prompts">The whole prompt set.</param>
  /// <param name="ids">The prompt ids to select, or an empty list for all of them.</param>
  /// <param name="selected">The selected prompts, in file order.</param>
  /// <param name="error">The refusal, or null when the selection succeeded.</param>
  public static bool TrySelect(IReadOnlyList<ToolSearchPrompt> prompts, IReadOnlyList<string> ids,
      out List<ToolSearchPrompt> selected, out string? error)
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
