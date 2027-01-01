using System.Globalization;
using System.Text.Json;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>The literal markdown template a model may write as the exec call's argument body:
///     '---' front matter carrying <c>title</c> and <c>timeoutSeconds</c>, then one fenced code
///     block holding the program verbatim — quotes, backslashes, tabs and newlines need no
///     escaping. <see cref="ToJson"/> renders the canonical JSON arguments object the rest of
///     the tool contract reads.</summary>
public sealed record ExecCallTemplate(string Title, int TimeoutSeconds, string Program)
{
  /// <summary>The format contract every structural error ends with, so the model reads the
  ///     exact shape it must write next.</summary>
  public const string FormatContract =
      "Write the exec arguments as a markdown template:\n"
      + "---\n"
      + "title: <short imperative label>\n"
      + "timeoutSeconds: <whole seconds, 1..3600>\n"
      + "---\n"
      + "\n"
      + "```csharp\n"
      + "<the C# program, written literally: no JSON escaping>\n"
      + "```\n"
      + "A program that itself contains a line of triple backticks is fenced with longer runs of backticks.";

  private const string FrontMatterDelimiter = "---";
  private const string InvalidTemplateCode = "InvalidArgumentsTemplate";
  private static readonly string[] KnownKeys = ["title", "timeoutSeconds"];

  /// <summary>Parses the literal template: '---' front matter with <c>title</c> and
  ///     <c>timeoutSeconds</c>, then one fenced code block whose content is the program verbatim.
  ///     Strict: unknown or duplicate keys, a missing key, an unclosed fence and content outside
  ///     the template are typed errors carrying the format contract.</summary>
  public static Result<ExecCallTemplate> Parse(string raw)
  {
    ArgumentNullException.ThrowIfNull(raw);
    string normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    string[] lines = normalized.Split('\n');
    Result<(string Title, int TimeoutSeconds, int NextIndex)> front = ReadFrontMatter(lines);
    if (!front.IsSuccess)
    {
      return Result.Failure<ExecCallTemplate>(front.Error);
    }

    Result<string> program = ReadProgram(lines, front.Value.NextIndex);
    return program.IsSuccess
        ? Result.Success(new ExecCallTemplate(front.Value.Title, front.Value.TimeoutSeconds, program.Value))
        : Result.Failure<ExecCallTemplate>(program.Error);
  }

  /// <summary>The canonical JSON arguments object (<c>title</c>, <c>timeoutSeconds</c>,
  ///     <c>program</c>) with every escaping generated here.</summary>
  public string ToJson() =>
      JsonSerializer.Serialize(new { title = Title, timeoutSeconds = TimeoutSeconds, program = Program });

  private static Result<(string Title, int TimeoutSeconds, int NextIndex)> ReadFrontMatter(string[] lines)
  {
    if (lines.Length == 0 || !IsDelimiterLine(lines[0], FrontMatterDelimiter))
    {
      return FrontMatterFailure(TemplateError(
          "The arguments are not the exec markdown template: it must open with a '---' front matter line."));
    }

    Dictionary<string, string> fields = [];
    int index = 1;
    bool closed = false;
    while (index < lines.Length)
    {
      string line = lines[index];
      index++;
      if (IsDelimiterLine(line, FrontMatterDelimiter))
      {
        closed = true;
        break;
      }

      if (ReadField(line, fields) is { } fieldError)
      {
        return FrontMatterFailure(fieldError);
      }
    }

    if (!closed)
    {
      return FrontMatterFailure(TemplateError("Front matter is not closed: expected a second '---' line."));
    }

    Result<(string Title, int TimeoutSeconds)> validated = ValidateFields(fields);
    return validated.IsSuccess
        ? Result.Success((validated.Value.Title, validated.Value.TimeoutSeconds, index))
        : FrontMatterFailure(validated.Error);
  }

  private static DomainError? ReadField(string line, Dictionary<string, string> fields)
  {
    if (line.Trim().Length == 0)
    {
      return TemplateError("Front matter cannot contain a blank line before its closing '---' line.");
    }

    int colon = line.IndexOf(':', StringComparison.Ordinal);
    if (colon < 0)
    {
      return TemplateError("Front matter line '" + line + "' is not a 'key: value' pair.");
    }

    string key = line[..colon].TrimEnd();
    if (!KnownKeys.Contains(key, StringComparer.Ordinal))
    {
      return new DomainError("UnknownParameter",
          "Unknown parameter(s): " + ToolArguments.DescribeUnknown([key], KnownKeys)
          + ". Allowed: title, timeoutSeconds.");
    }

    if (fields.ContainsKey(key))
    {
      return TemplateError("Duplicate parameter '" + key + "' in the front matter.");
    }

    fields[key] = line[(colon + 1)..].Trim();
    return null;
  }

  private static Result<(string Title, int TimeoutSeconds)> ValidateFields(Dictionary<string, string> fields)
  {
    if (!fields.TryGetValue("title", out string? title))
    {
      return FieldFailure(new DomainError("MissingParameter",
          "Missing required parameter 'title'. The front matter states it as 'title: <short imperative label>'."));
    }

    if (title.Length == 0)
    {
      return FieldFailure(new DomainError("InvalidParameterValue", "'title' must be a non-empty string."));
    }

    if (!fields.TryGetValue("timeoutSeconds", out string? timeoutText))
    {
      return FieldFailure(new DomainError("MissingParameter",
          "Missing required parameter 'timeoutSeconds'. The front matter states it as 'timeoutSeconds: <whole seconds, 1..3600>'."));
    }

    Result<int> timeout = ParseTimeout(timeoutText);
    return timeout.IsSuccess
        ? Result.Success((title, timeout.Value))
        : FieldFailure(timeout.Error);
  }

  private static Result<int> ParseTimeout(string text)
  {
    if (!IsDigits(text))
    {
      return Result.Failure<int>(new DomainError("InvalidParameterType",
          "'timeoutSeconds' must be a whole number of seconds, but got '" + text + "'."));
    }

    bool parsed = int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds);
    return parsed && seconds >= 1 && seconds <= ToolTimeout.MaxSeconds
        ? Result.Success(seconds)
        : Result.Failure<int>(new DomainError("InvalidParameterValue",
            "'timeoutSeconds' must be between 1 and " + ToolTimeout.MaxSeconds + " seconds (got " + text + ")."));
  }

  private static Result<string> ReadProgram(string[] lines, int startIndex)
  {
    Result<(char FenceChar, int FenceLength, int BodyStart)> opening = ReadOpeningFence(lines, startIndex);
    if (!opening.IsSuccess)
    {
      return Result.Failure<string>(opening.Error);
    }

    Result<(List<string> ProgramLines, int NextIndex)> body =
        ReadFencedBody(lines, opening.Value.BodyStart, opening.Value.FenceChar, opening.Value.FenceLength);
    if (!body.IsSuccess)
    {
      return Result.Failure<string>(body.Error);
    }

    for (int i = body.Value.NextIndex; i < lines.Length; i++)
    {
      if (lines[i].Trim().Length > 0)
      {
        return Result.Failure<string>(TemplateError(
            "Unexpected content after the closing code fence: '" + lines[i] + "'. "
            + "A program that itself contains a line of fence characters needs a longer opening fence."));
      }
    }

    string program = string.Join("\n", body.Value.ProgramLines);
    return program.Length == 0
        ? Result.Failure<string>(new DomainError("InvalidParameterValue",
            "'program' must be a non-empty string: the fenced code block is empty."))
        : Result.Success(program);
  }

  private static Result<(char FenceChar, int FenceLength, int BodyStart)> ReadOpeningFence(string[] lines, int startIndex)
  {
    int index = startIndex;
    while (index < lines.Length && lines[index].Trim().Length == 0)
    {
      index++;
    }

    string found = index < lines.Length ? "'" + lines[index] + "'" : "the end of the arguments";
    return index < lines.Length && TryOpeningFence(lines[index], out char fenceChar, out int fenceLength)
        ? Result.Success((fenceChar, fenceLength, index + 1))
        : OpeningFailure(TemplateError(
            "After the front matter the program must be one fenced code block (```csharp ... ```) starting in the first column; found "
            + found + "."));
  }

  private static Result<(List<string> ProgramLines, int NextIndex)> ReadFencedBody(
      string[] lines, int startIndex, char fenceChar, int fenceLength)
  {
    List<string> programLines = [];
    int index = startIndex;
    while (index < lines.Length)
    {
      string line = lines[index];
      index++;
      if (IsClosingFence(line, fenceChar, fenceLength))
      {
        return Result.Success((programLines, index));
      }

      programLines.Add(line);
    }

    return Result.Failure<(List<string>, int)>(TemplateError(
        "The program's code fence is not closed: end it with a line of at least as many fence characters as the opening fence. "
        + "A program that itself contains a line of triple backticks needs a longer opening fence."));
  }

  private static DomainError TemplateError(string message) =>
      new(InvalidTemplateCode, message + "\n" + FormatContract);

  private static Result<(string Title, int TimeoutSeconds, int NextIndex)> FrontMatterFailure(DomainError error) =>
      Result.Failure<(string, int, int)>(error);

  private static Result<(string Title, int TimeoutSeconds)> FieldFailure(DomainError error) =>
      Result.Failure<(string, int)>(error);

  private static Result<(char FenceChar, int FenceLength, int BodyStart)> OpeningFailure(DomainError error) =>
      Result.Failure<(char, int, int)>(error);

  private static bool IsDelimiterLine(string line, string delimiter) =>
      line.TrimEnd().Equals(delimiter, StringComparison.Ordinal);

  private static bool IsDigits(string value) =>
      value.Length > 0 && value.All(char.IsAsciiDigit);

  /// <summary>An opening code fence: three or more backticks or tildes at column 0; a backtick
  ///     fence's info string may not contain a backtick.</summary>
  private static bool TryOpeningFence(string line, out char fenceChar, out int fenceLength)
  {
    fenceChar = line.Length > 0 && line[0] is '`' or '~' ? line[0] : '\0';
    fenceLength = 0;
    if (fenceChar == '\0')
    {
      return false;
    }

    while (fenceLength < line.Length && line[fenceLength] == fenceChar)
    {
      fenceLength++;
    }

    return fenceLength >= 3
        && !(fenceChar == '`' && line[fenceLength..].Contains('`', StringComparison.Ordinal));
  }

  /// <summary>A closing code fence: the same fence character, at least as many as the opening
  ///     fence, at column 0, and nothing but whitespace after it.</summary>
  private static bool IsClosingFence(string line, char fenceChar, int openingLength)
  {
    int count = 0;
    while (count < line.Length && line[count] == fenceChar)
    {
      count++;
    }

    return count >= openingLength && line[count..].Trim().Length == 0;
  }
}
