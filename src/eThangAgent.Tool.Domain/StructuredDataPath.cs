using System.Globalization;
using System.Text.Json;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>Resolves a dot/bracket path against a JSON tree. Segments are separated by '.';
///     a segment is a key name, an integer array index in brackets ([0]), or a quoted key in
///     brackets (["a.b"]). An empty path or "." selects the whole document.</summary>
public static class StructuredDataPath
{
  /// <summary>Selects the value at <paramref name="path"/> from <paramref name="document"/>,
  ///     or a typed <c>QueryNotFound</c> error naming the missing segment.</summary>
  public static Result<JsonElement> Select(JsonElement document, string path)
  {
    ArgumentNullException.ThrowIfNull(path);
    string trimmed = path.Trim();
    if (trimmed.Length == 0 || trimmed == ".")
    {
      return Result.Success(document);
    }

    Result<IReadOnlyList<Segment>> parsed = Parse(trimmed);
    if (!parsed.IsSuccess)
    {
      return Result.Failure<JsonElement>(parsed.Error);
    }

    JsonElement current = document;
    foreach (Segment segment in parsed.Value)
    {
      Result<JsonElement> next = Step(current, segment);
      if (!next.IsSuccess)
      {
        return next;
      }

      current = next.Value;
    }

    return Result.Success(current);
  }

  private readonly record struct Segment(string? Key, int? Index, string Display);

  private static Result<JsonElement> Step(JsonElement current, Segment segment)
  {
    if (segment.Key is { } key)
    {
      return current.ValueKind == JsonValueKind.Object && current.TryGetProperty(key, out JsonElement value)
        ? Result.Success(value)
        : Result.Failure<JsonElement>(NotFound(segment));
    }

    int index = segment.Index!.Value;
    return current.ValueKind == JsonValueKind.Array && index >= 0 && index < current.GetArrayLength()
      ? Result.Success(current[index])
      : Result.Failure<JsonElement>(NotFound(segment));
  }

  private static DomainError NotFound(Segment segment) =>
      new("QueryNotFound", $"The path has no member '{segment.Display}'.");

  private static Result<IReadOnlyList<Segment>> Parse(string path)
  {
    List<Segment> segments = [];
    int i = 0;
    while (i < path.Length)
    {
      if (path[i] == '.')
      {
        i++;
        continue;
      }

      Result<(Segment Segment, int Next)> step = path[i] == '['
          ? ParseBracket(path, i)
          : ParseKey(path, i);
      if (!step.IsSuccess)
      {
        return Result.Failure<IReadOnlyList<Segment>>(step.Error);
      }

      segments.Add(step.Value.Segment);
      i = step.Value.Next;
    }

    return Result.Success<IReadOnlyList<Segment>>(segments);
  }

  private static Result<(Segment Segment, int Next)> ParseBracket(string path, int start)
  {
    int close = path.IndexOf(']', start + 1, StringComparison.Ordinal);
    return close < 0
      ? Result.Failure<(Segment, int)>(new DomainError("InvalidParameterValue",
          $"Unterminated '[' in query '{path}'."))
      : BracketSegment(path[(start + 1)..close].Trim(), close + 1);
  }

  private static Result<(Segment Segment, int Next)> BracketSegment(string inner, int next) =>
      IsQuoted(inner)
        ? Result.Success<(Segment, int)>((new Segment(inner[1..^1], null, inner[1..^1]), next))
        : IndexSegment(inner, next);

  private static Result<(Segment Segment, int Next)> IndexSegment(string inner, int next) =>
      int.TryParse(inner, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)
        ? Result.Success<(Segment, int)>(
            (new Segment(null, index, $"[{index.ToString(CultureInfo.InvariantCulture)}]"), next))
        : Result.Failure<(Segment, int)>(new DomainError("InvalidParameterValue",
            $"Bracket segment '[{inner}]' must be an integer index or a quoted key."));

  private static bool IsQuoted(string inner) =>
      inner.Length >= 2
      && ((inner[0] == '"' && inner[^1] == '"') || (inner[0] == '\'' && inner[^1] == '\''));

  private static Result<(Segment Segment, int Next)> ParseKey(string path, int start)
  {
    int i = start;
    while (i < path.Length && path[i] != '.' && path[i] != '[')
    {
      i++;
    }

    string key = path[start..i];
    return key.Length == 0
      ? Result.Failure<(Segment, int)>(new DomainError("InvalidParameterValue",
          $"Empty key segment in query '{path}'."))
      : Result.Success<(Segment, int)>((new Segment(key, null, key), i));
  }
}
