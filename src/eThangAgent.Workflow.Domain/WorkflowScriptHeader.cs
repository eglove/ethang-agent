namespace eThangAgent.WorkflowDomain;

/// <summary>What a script's leading comment block declares about itself: the name a catalog
///     lists it under and the one-line description beside it.
///     <para>THE HEADER IS A COMMENT BLOCK, NOT AN ATTRIBUTE. A script is a file a person
///     writes and a model writes, and a comment block is the one form both already produce
///     without a parser, an attribute target, or a compilation - so a script that does not
///     compile still announces itself.</para>
///     <para>THE PARSE IS MECHANICAL AND FORGIVING. The first comment line is the name, the
///     first <c>Goal:</c> line is the description, and a script with no header at all falls
///     back to its file name - because a script that cannot be listed is a script nobody can
///     start.</para></summary>
/// <param name="Name">The name to list the script under. Never blank.</param>
/// <param name="Description">The one-line description, or null when the header declares none.
///   </param>
public sealed record WorkflowScriptHeader(string Name, string? Description)
{
  /// <summary>The key a header line carries its description under.</summary>
  private const string GoalKey = "Goal:";

  /// <summary>Reads the header of <paramref name="script"/>, falling back to
  ///     <paramref name="fallbackName"/> when the script declares no name.
  ///     <para>THE FALLBACK IS THE FILE'S OWN NAME, so a script whose header is missing or
  ///     unreadable is still listed and still startable.</para></summary>
  /// <param name="script">The script's text.</param>
  /// <param name="fallbackName">The name to use when the header declares none.</param>
  public static WorkflowScriptHeader Read(string? script, string fallbackName)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(fallbackName);
    List<string> header = HeaderLines(script);
    string? name = header.Count > 0 ? header[0].Trim() : null;
    string? description = header
        .Select(line => line.Trim())
        .FirstOrDefault(line => line.StartsWith(GoalKey, StringComparison.Ordinal));
    return new WorkflowScriptHeader(
        string.IsNullOrWhiteSpace(name) ? fallbackName : name,
        description is null ? null : Trimmed(description[GoalKey.Length..]));
  }

  /// <summary>The text of the leading comment block: every line before the first line that is
  ///     neither a comment nor blank, with the comment markers removed.
  ///     <para>BLANK LINES INSIDE THE BLOCK DO NOT END IT, because the header a person writes
  ///     separates its parts with them; a blank line before any comment at all is simply
  ///     skipped.</para></summary>
  /// <param name="script">The script's text, or null.</param>
  private static List<string> HeaderLines(string? script)
  {
    List<string> lines = [];
    if (string.IsNullOrWhiteSpace(script))
    {
      return lines;
    }

    foreach (string raw in script.Split('\n'))
    {
      string line = raw.TrimEnd('\r').Trim();
      if (line.Length == 0)
      {
        continue;
      }

      if (!line.StartsWith("//", StringComparison.Ordinal))
      {
        break;
      }

      lines.Add(line[2..]);
    }

    return lines;
  }

  /// <summary><paramref name="value"/> trimmed, or null when it holds nothing.</summary>
  /// <param name="value">The value to trim.</param>
  private static string? Trimmed(string? value) =>
      string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
