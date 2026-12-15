namespace eThangAgent.AgentDomain;

/// <summary>The name a session carries in the Sessions catalog, derived from the first
///     prompt the user sent it. A prompt carrying no text (an image-only message, an
///     empty string) yields no title, so the catalog falls back to its own placeholder
///     rather than inventing a name.</summary>
public static class SessionTitle
{
  /// <summary>The most characters a title keeps from its prompt, before the ellipsis
  ///     that marks the cut.</summary>
  public const int MaxLength = 60;

  /// <summary>The title for a session whose opening prompt is <paramref name="prompt"/>:
  ///     the first line carrying text, its whitespace runs collapsed to one space, cut at
  ///     the last word boundary inside the budget when one falls in the second half of it
  ///     and marked with an ellipsis when anything was cut. Null when the prompt carries
  ///     no text.</summary>
  /// <param name="prompt">The text of the session's opening user message.</param>
  public static string? FromPrompt(string? prompt)
  {
    if (string.IsNullOrWhiteSpace(prompt))
    {
      return null;
    }

    string? line = prompt
        .Split('\n')
        .Select(candidate => candidate.Trim())
        .FirstOrDefault(candidate => candidate.Length > 0);
    if (line is null)
    {
      return null;
    }

    string collapsed = string.Join(' ', line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    if (collapsed.Length <= MaxLength)
    {
      return collapsed;
    }

    string head = collapsed[..MaxLength];
    int boundary = head.LastIndexOf(' ', StringComparison.Ordinal);
    if (boundary >= MaxLength / 2)
    {
      head = head[..boundary];
    }

    return head.TrimEnd() + "…";
  }
}
