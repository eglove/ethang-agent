using System.Text.Json;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

public sealed record ExecToolInput(string Title, string Program)
{
  /// <summary>Parses the arguments body the model sent: a JSON object, or the literal markdown
  ///     template (<see cref="ExecCallTemplate"/>), which needs no JSON escaping for the program.
  ///     A JSON value that is not an object keeps the JSON error; any other text is read as the
  ///     template and reports its typed error.</summary>
  public static Result<ExecToolInput> Create(string jsonArguments)
  {
    ArgumentNullException.ThrowIfNull(jsonArguments);
    if (jsonArguments.TrimStart().StartsWith('{', StringComparison.Ordinal))
    {
      return FromJson(jsonArguments);
    }

    if (IsJsonValue(jsonArguments))
    {
      return Failure(new DomainError("InvalidJsonArguments", "Arguments must be a JSON object."));
    }

    Result<ExecCallTemplate> template = ExecCallTemplate.Parse(jsonArguments);
    return template.IsSuccess
        ? Result.Success(new ExecToolInput(template.Value.Title, template.Value.Program))
        : Failure(template.Error);
  }

  private static Result<ExecToolInput> FromJson(string jsonArguments)
  {
    Result<JsonElement> baseParse = ToolArguments.ParseObject(jsonArguments);
    if (!baseParse.IsSuccess)
    {
      return Failure(baseParse.Error);
    }

    JsonElement json = baseParse.Value;

    HashSet<string> known = new(["program", "title", ToolTimeout.ParameterName], StringComparer.Ordinal);
    List<string> unknown = [.. json.EnumerateObject()
        .Where(p => !known.Contains(p.Name))
        .Select(p => p.Name)];
    if (unknown.Count > 0)
    {
      return Failure(new DomainError("UnknownParameter",
          $"Unknown parameter(s): {ToolArguments.DescribeUnknown(unknown, ["title", "program", ToolTimeout.ParameterName])}. Allowed: title, program, {ToolTimeout.ParameterName}."));
    }

    if (!json.TryGetProperty("title", out JsonElement titleEl))
    {
      return Failure(new DomainError("MissingParameter",
          "Missing required parameter 'title'."));
    }

    if (titleEl.ValueKind != JsonValueKind.String)
    {
      return Failure(new DomainError("InvalidParameterType",
          $"'title' must be a string, but got {titleEl.ValueKind}."));
    }

    string title = titleEl.GetString()!;
    if (string.IsNullOrWhiteSpace(title))
    {
      return Failure(new DomainError("InvalidParameterValue",
          "'title' must be a non-empty string."));
    }

    if (!json.TryGetProperty("program", out JsonElement programEl))
    {
      return Failure(new DomainError("MissingParameter",
          "Missing required parameter 'program'."));
    }

    if (programEl.ValueKind != JsonValueKind.String)
    {
      return Failure(new DomainError("InvalidParameterType",
          $"'program' must be a string, but got {programEl.ValueKind}."));
    }

    string program = programEl.GetString()!;
    return program.Length == 0
      ? Failure(new DomainError("InvalidParameterValue",
          "'program' must be a non-empty string."))
      : Result.Success(new ExecToolInput(title, program));
  }

  private static bool IsJsonValue(string text)
  {
    try
    {
      using JsonDocument document = JsonDocument.Parse(text);
      return true;
    }
    catch (JsonException)
    {
      return false;
    }
  }

  private static Result<ExecToolInput> Failure(DomainError error)
      => Result.Failure<ExecToolInput>(error);
}
