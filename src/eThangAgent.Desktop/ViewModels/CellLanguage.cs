using System.Text.Json;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>Which grammar a cell's text is highlighted with. The language is read from the
///     text itself, because one column holds prose in one row and JSON in the next.</summary>
internal static class CellLanguage
{
  /// <summary>The first word of a statement that makes the text SQL.</summary>
  private static readonly string[] SqlStarters =
      ["SELECT", "INSERT", "UPDATE", "DELETE", "CREATE", "ALTER", "DROP", "WITH", "PRAGMA", "EXPLAIN", "REPLACE"];

  /// <summary>The text a C# source file carries and prose does not.</summary>
  private static readonly string[] CSharpSignals =
      ["using System", "namespace ", "public class ", "public sealed class ", "internal sealed class ", "private readonly "];

  /// <summary>The file extension whose grammar colours the text, or null when no language is
  ///     recognised.</summary>
  /// <param name="text">The cell's whole value.</param>
  public static string? Detect(string text)
  {
    ArgumentNullException.ThrowIfNull(text);
    string trimmed = text.TrimStart();
    if (trimmed.Length == 0)
    {
      return null;
    }

    if (IsJson(trimmed))
    {
      return "json";
    }

    if (trimmed[0] == '<' && trimmed.Contains('>', StringComparison.Ordinal))
    {
      return LooksLikeHtml(trimmed) ? "html" : "xml";
    }

    if (HasMarkdownSignal(text))
    {
      return "md";
    }

    if (HasSqlSignal(trimmed))
    {
      return "sql";
    }

    string? language = null;
    if (HasCSharpSignal(text))
    {
      language = "cs";
    }
    else if (HasYamlSignal(text))
    {
      language = "yaml";
    }

    return language;
  }

  /// <summary>The language's name for the reader.</summary>
  /// <param name="extension">The extension <see cref="Detect"/> chose, or null.</param>
  public static string DisplayName(string? extension) => extension switch
  {
    "md" => "Markdown",
    "json" => "JSON",
    "sql" => "SQL",
    "html" => "HTML",
    "xml" => "XML",
    "cs" => "C#",
    "yaml" => "YAML",
    _ => "plain text",
  };

  /// <summary>True when the text parses as a JSON object or array.</summary>
  private static bool IsJson(string trimmed)
  {
    if (trimmed[0] is not ('{' or '['))
    {
      return false;
    }

    try
    {
      using JsonDocument document = JsonDocument.Parse(trimmed);
      return true;
    }
    catch (JsonException)
    {
      return false;
    }
  }

  /// <summary>True when markup that opens with a tag is an HTML document rather than XML.
  ///     </summary>
  private static bool LooksLikeHtml(string trimmed) =>
      trimmed.Contains("<!doctype html", StringComparison.OrdinalIgnoreCase)
      || trimmed.Contains("<html", StringComparison.OrdinalIgnoreCase);

  /// <summary>True when the text carries a heading, a fenced code block, or a link - the
  ///     marks prose written as markdown has and plain prose does not.</summary>
  private static bool HasMarkdownSignal(string text)
  {
    foreach (string line in text.Split('\n'))
    {
      string trimmed = line.TrimStart();
      if (trimmed.StartsWith("```", StringComparison.Ordinal)
          || IsHeading(trimmed)
          || trimmed.Contains("](", StringComparison.Ordinal))
      {
        return true;
      }
    }

    return false;
  }

  /// <summary>True when the line opens with one to six hashes followed by a space. A hash
  ///     that starts a word, as in <c>#region</c>, is not a heading.</summary>
  private static bool IsHeading(string trimmed)
  {
    int hashes = 0;
    while (hashes < trimmed.Length && trimmed[hashes] == '#')
    {
      hashes++;
    }

    return hashes is >= 1 and <= 6 && hashes < trimmed.Length && trimmed[hashes] == ' ';
  }

  /// <summary>True when the text opens with a SQL statement's first word.</summary>
  private static bool HasSqlSignal(string trimmed)
  {
    int end = 0;
    while (end < trimmed.Length && char.IsLetter(trimmed[end]))
    {
      end++;
    }

    if (end == 0)
    {
      return false;
    }

    string first = trimmed[..end];
    return SqlStarters.Any(starter => starter.Equals(first, StringComparison.OrdinalIgnoreCase));
  }

  /// <summary>True when the text carries a declaration a C# source file has and prose does
  ///     not.</summary>
  private static bool HasCSharpSignal(string text) =>
      CSharpSignals.Any(signal => text.Contains(signal, StringComparison.Ordinal));

  /// <summary>True when most of the text's content lines are <c>key: value</c> pairs or list
  ///     items, and at least two of them are pairs.</summary>
  private static bool HasYamlSignal(string text)
  {
    int pairs = 0;
    int contentLines = 0;
    foreach (string raw in text.Split('\n'))
    {
      string line = raw.Trim();
      if (line.Length == 0 || line[0] == '#')
      {
        continue;
      }

      contentLines++;
      if (IsYamlPair(line) || line.StartsWith("- ", StringComparison.Ordinal))
      {
        pairs++;
      }
    }

    return pairs >= 2 && pairs * 5 >= contentLines * 3;
  }

  /// <summary>True when the line is a <c>key:</c> or <c>key: value</c> pair, the key being
  ///     letters, digits, dots, dashes, or underscores.</summary>
  private static bool IsYamlPair(string line)
  {
    int colon = line.IndexOf(':', StringComparison.Ordinal);
    if (colon <= 0)
    {
      return false;
    }

    for (int i = 0; i < colon; i++)
    {
      char c = line[i];
      if (!char.IsLetterOrDigit(c) && c is not ('_' or '-' or '.'))
      {
        return false;
      }
    }

    return colon == line.Length - 1 || line[colon + 1] == ' ';
  }
}
