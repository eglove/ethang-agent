namespace eThangAgent.ToolDomain;

/// <summary>Post-failure diagnostic hints for exec parse errors. Scans the program
///     text for the recurring raw-string mistakes that Roslyn reports as misleading
///     generic syntax errors ('; expected', ') expected'), and produces short
///     actionable hint lines rendered above the raw diagnostics. Runs only on the
///     parse-failure path - never on a successful compile.</summary>
public static class ExecParseHints
{
  /// <summary>What a script may call without qualification. A name the compiler reports as
  ///     missing is almost always a tool the model expected to be a global (Read, Write, ...)
  ///     or a helper that does not exist.</summary>
  private const string ScriptSurfaceHint =
      "hint: a program has only these top-level members - Output(value), Tail(text, chars), "
      + "Shell(exe, args...), Workspace, ResolvePath(path), and Tools (Tools.Invoke(\"name\", args), "
      + "Tools.read(...), Tools.List(), Tools.Describe(name)). Every other capability is reached "
      + "through Tools.";

  /// <summary>The hints for one parse failure: the raw-string mistakes the program text shows,
  ///     plus the script surface when a diagnostic names a member that does not exist.</summary>
  public static IReadOnlyList<string> Analyze(string programText, IReadOnlyList<ExecParseError> errors)
  {
    ArgumentNullException.ThrowIfNull(errors);
    List<string> hints = [.. Analyze(programText)];
    if (errors.Any(error => error.Message.Contains("does not exist in the current context", StringComparison.Ordinal)))
    {
      hints.Add(ScriptSurfaceHint);
    }

    return hints;
  }

  public static IReadOnlyList<string> Analyze(string programText)
  {
    ArgumentNullException.ThrowIfNull(programText);
    List<string> hints = [];
    string[] lines = programText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
    bool insideRaw = false;
    for (int i = 0; i < lines.Length; i++)
    {
      string line = lines[i];
      int run = MaxQuoteRun(line);
      if (run > 3)
      {
        hints.Add($"hint (line {i + 1}): raw-string delimiter conflict - never type more than 3 quote characters in a row; to write content that itself contains raw strings, pass the write tool's `lines` parameter (one array element per line, carried verbatim) instead of building it inside the script");
        continue;
      }

      if (run < 3)
      {
        continue;
      }

      ScanTripleQuoteLine(line, i + 1, insideRaw, hints, out insideRaw);
    }

    return hints;
  }

  /// <summary>Classifies one triple-quote line and emits its hint, if any.
  ///     Reports the resulting raw-string state through <paramref name="insideRaw"/>.</summary>
  private static void ScanTripleQuoteLine(string line, int lineNumber, bool insideRaw, List<string> hints, out bool resultingState)
  {
    if (!insideRaw)
    {
      ScanOpeningDelimiter(line, lineNumber, hints);
      resultingState = true;
      return;
    }

    // Inside a raw string, a triple-quote line is a closing attempt: it must have
    // no prefix and only terminators after it.
    ScanClosingDelimiter(line, lineNumber, hints);
    resultingState = false;
  }

  /// <summary>A triple-quote line outside a raw string is an opening delimiter:
  ///     it must be followed by a newline, so content on the same line is a hint.</summary>
  private static void ScanOpeningDelimiter(string line, int lineNumber, List<string> hints)
  {
    int start = line.IndexOf('\"', StringComparison.Ordinal);
    string after = line[(start + 3)..].TrimStart();
    if (after.Length > 0 && after[0] is not ';' and not ')' and not ',' and not ']')
    {
      hints.Add($"hint (line {lineNumber}): the opening raw-string delimiter must be followed by a newline - put content on the next line; if the content itself contains raw strings, write it with the write tool's `lines` parameter (one array element per line, carried verbatim) instead");
    }
  }

  /// <summary>A triple-quote line inside a raw string is a closing attempt: it must
  ///     have no prefix and only terminators after it.</summary>
  private static void ScanClosingDelimiter(string line, int lineNumber, List<string> hints)
  {
    int start = line.IndexOf('\"', StringComparison.Ordinal);
    string after = line[(start + 3)..].TrimStart();
    if (start > 0 || (after.Length > 0 && after[0] is not ';' and not ')' and not ',' and not ']'))
    {
      hints.Add($"hint (line {lineNumber}): a closing raw-string delimiter must start its own line (no leading whitespace or code before it); if the content itself contains raw strings, write it with the write tool's `lines` parameter (one array element per line, carried verbatim) instead");
    }
  }

  private static int MaxQuoteRun(string line)
  {
    int best = 0;
    int current = 0;
    foreach (char c in line)
    {
      if (c == '\"')
      {
        current++;
        best = Math.Max(best, current);
      }
      else
      {
        current = 0;
      }
    }

    return best;
  }
}
