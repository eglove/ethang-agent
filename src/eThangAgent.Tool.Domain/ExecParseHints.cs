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
      + "Tools.read(...), Tools.Search(query), Tools.List(), Tools.Describe(name)). Every other capability is reached "
      + "through Tools.";

  /// <summary>The C# reserved keywords a model reaches for as variable names - the ones
  ///     Roslyn reports as 'Keyword X is not available in the current context' or
  ///     'Invalid expression term X' and that leave a cascade of misleading diagnostics.</summary>
  private static readonly HashSet<string> ReservedKeywords =
  [
    with(StringComparer.Ordinal),
    "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char",
    "checked", "class", "const", "continue", "decimal", "default", "delegate", "do",
    "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
    "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int",
    "interface", "internal", "is", "lock", "long", "namespace", "new", "null",
    "object", "operator", "out", "override", "params", "private", "protected",
    "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof",
    "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true",
    "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using",
    "virtual", "void", "volatile", "while",
  ];

  /// <summary>The hint for a ShellResult type diagnostic: Shell returns a ShellResult, not a
  ///     string, and the compiler's own message never says which member holds the text.</summary>
  private const string ShellResultHint =
      "hint: Shell(...) returns a ShellResult, not a string - read r.Stdout (string), "
      + "r.Stderr (string), r.ExitCode (int)";

  /// <summary>The rule kinds whose hints fire at most once per parse failure.</summary>
  private const string ShellResultKind = "ShellResult";
  private const string ScriptMemberKind = "ScriptMember";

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

  /// <summary>The hints for one parse failure: the raw-string mistakes the program text shows,
  ///     the keyword a variable name collided with, the ShellResult member names when the
  ///     compiler complains about Shell's return type, and the script surface when a
  ///     diagnostic names a member that does not exist (never for a syntax-error cascade).</summary>
  public static IReadOnlyList<string> Analyze(string programText, IReadOnlyList<ExecParseError> errors)
  {
    ArgumentNullException.ThrowIfNull(errors);
    List<string> hints = [.. Analyze(programText), .. ErrorHints(errors)];
    HashSet<string> namedKeywords = [with(StringComparer.Ordinal)];
    HashSet<string> addedKinds = [with(StringComparer.Ordinal)];
    foreach (ExecParseError error in errors)
    {
      AddErrorHints(error, namedKeywords, addedKinds, hints);
    }

    if (namedKeywords.Count == 0
        && !addedKinds.Contains(ShellResultKind)
        && IsMissingNameDiagnostic(errors))
    {
      hints.Add(ScriptSurfaceHint);
    }

    return hints;
  }

  /// <summary>The keyword, ShellResult and script-member hints for one diagnostic, each rule
  ///     firing at most once per run.</summary>
  private static void AddErrorHints(ExecParseError error, HashSet<string> namedKeywords,
      HashSet<string> addedKinds, List<string> hints)
  {
    if (KeywordFrom(error.Message) is { } keyword
        && ReservedKeywords.Contains(keyword)
        && namedKeywords.Add(keyword))
    {
      hints.Add($"hint (line {error.Line}): '{keyword}' is a C# keyword and cannot be a variable name - rename the variable");
    }

    if (HintKind(error) is not { } kind || !addedKinds.Add(kind))
    {
      return;
    }

    hints.Add(kind == ShellResultKind
        ? ShellResultHint
        : $"hint (line {error.Line}): the script runs as top-level statements - remove any class or Main wrapper and call Tools, Output, Shell and Workspace directly");
  }

  /// <summary>The named rule a diagnostic triggers, or null when it triggers none.</summary>
  private static string? HintKind(ExecParseError error) =>
      error.Message.Contains("ShellResult", StringComparison.Ordinal)
          ? ShellResultKind
          : ScriptMemberKindOf(error);

  private static string? ScriptMemberKindOf(ExecParseError error) =>
      error.Message.Contains(
          "An object reference is required for the non-static field, method, or property 'ScriptGlobals.",
          StringComparison.Ordinal)
          ? ScriptMemberKind
          : null;

  /// <summary>The hints for string-literal mistakes across all errors, one per kind per line.
  ///     </summary>
  private static IEnumerable<string> ErrorHints(IReadOnlyList<ExecParseError> errors)
  {
    HashSet<string> emitted = [with(StringComparer.Ordinal)];
    foreach (ExecParseError error in errors)
    {
      if (AddErrorHint(error, emitted) is { } hint)
      {
        yield return hint;
      }
    }
  }

  /// <summary>The hint for a recurring string-literal mistake: an unrecognised escape, a string
  ///     left open at a line break, or a stray character outside a string. At most one hint per
  ///     error kind per line.</summary>
  private static string? AddErrorHint(ExecParseError error, HashSet<string> emitted)
  {
    (string Key, string Text)? hint = null;
    if (error.Message.Contains("Unrecognized escape sequence", StringComparison.Ordinal))
    {
      hint = ("escape:" + error.Line, $"hint (line {error.Line}): a backslash starts an escape sequence inside a C# string - double it for a literal backslash, or put the text in a verbatim or raw string");
    }
    else if (error.Message.Contains("Newline in constant", StringComparison.Ordinal))
    {
      hint = ("newline:" + error.Line, $"hint (line {error.Line}): a string literal was left open at the line break - close the quote on the same line, or use a raw string with its text on its own lines");
    }
    else if (error.Message.Contains("Unexpected character", StringComparison.Ordinal))
    {
      hint = ("character:" + error.Line, $"hint (line {error.Line}): stray quote or character outside a string - check that the quotes on this line balance, or pass file content with the write tool lines parameter");
    }

    return hint is { } value && emitted.Add(value.Key) ? value.Text : null;
  }

  /// <summary>True when a diagnostic names a missing member and the errors are not a
  ///     syntax-error cascade: Roslyn emits 'does not exist in the current context' for
  ///     names it could not see because a syntax error broke the declaration around them,
  ///     and the surface hint then teaches a false rule (a model once concluded `var` was
  ///     banned because `var out = ...` cascaded into 'The name var does not exist').</summary>
  private static bool IsMissingNameDiagnostic(IReadOnlyList<ExecParseError> errors) =>
      !errors.Any(error => IsSyntaxCascade(error.Message)
          || error.Message.Contains("does not exist in the namespace", StringComparison.Ordinal))
      && errors.Any(error => error.Message.Contains("does not exist in the current context", StringComparison.Ordinal)
          && !error.Message.Contains("'var'", StringComparison.Ordinal));

  /// <summary>True for the diagnostic shapes a broken declaration produces as a cascade.
  ///     </summary>
  private static bool IsSyntaxCascade(string message) =>
      message.Contains("; expected", StringComparison.Ordinal)
      || message.Contains(") expected", StringComparison.Ordinal)
      || message.Contains(", expected", StringComparison.Ordinal)
      || message.Contains("Invalid expression term", StringComparison.Ordinal)
      || message.Contains("Invalid token", StringComparison.Ordinal)
      || message.Contains("Member definition", StringComparison.Ordinal)
      || message.Contains("Syntax error", StringComparison.Ordinal)
      || message.Contains("Newline in constant", StringComparison.Ordinal)
      || message.Contains("Type and identifier are both required", StringComparison.Ordinal)
      || message.Contains("'in' expected", StringComparison.Ordinal);

  /// <summary>The keyword a diagnostic names, when it names one: the 'Keyword X is not
  ///     available' and 'Invalid expression term X' shapes both quote it.</summary>
  private static string? KeywordFrom(string message)
  {
    string? keyword = QuotedAfter(message, "Keyword '");
    return keyword ?? QuotedAfter(message, "Invalid expression term '");
  }

  /// <summary>The text between <paramref name="marker"/> and the next single quote, or null.
  ///     </summary>
  private static string? QuotedAfter(string message, string marker)
  {
    int at = message.IndexOf(marker, StringComparison.Ordinal);
    if (at < 0)
    {
      return null;
    }

    int start = at + marker.Length;
    int end = message.IndexOf('\'', start, StringComparison.Ordinal);
    return end > start ? message[start..end] : null;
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
