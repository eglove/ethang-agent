using System.Text.Json;
using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain;

/// <summary>Strict JSON argument reading for the workflow capability provider.
///     <para>EVERY REFUSAL NAMES THE PARAMETER. The caller is usually a model filling a JSON
///     payload, so 'invalid input' tells it nothing while "'yaml' is required and must be a
///     non-empty string" tells it exactly what to send. An unknown parameter is REFUSED rather
///     than ignored, because a caller that misspelled a field would otherwise be served a call
///     that silently did something else.</para>
///     <para>SHAPE FAULTS THROW <see cref="WorkflowInputException"/>; VALUE FAULTS RETURN A
///     <see cref="DomainError"/>. The distinction is what the caller sees: a shape fault is
///     <c>InvalidActionInput</c>, while a negative rubric score or an uncited finding carries the
///     code that names the rule it broke.</para></summary>
internal static class WorkflowActionArguments
{
  private const string ScoresParam = "scores";
  private const string FindingsParam = "findings";
  private const string FindingText = "text";
  private const string FindingCitation = "citation";
  private const string CoverageField = "requirementCoverage";
  private const string TestabilityField = "testability";
  private const string BlastRadiusField = "blastRadius";
  private const string StepDesignField = "stepDesign";

  /// <summary>Parses the raw argument text into the parameters the action accepts, refusing
  ///     anything that is not a JSON object or names a parameter the action does not take.
  ///     </summary>
  /// <param name="json">The raw arguments.</param>
  /// <param name="allowed">The parameter names the action accepts.</param>
  public static Dictionary<string, JsonElement> Parse(string json, params string[] allowed)
  {
    JsonElement root;
    try
    {
      using JsonDocument document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
      root = document.RootElement.Clone();
    }
    catch (JsonException ex)
    {
      throw new WorkflowInputException($"Arguments are not valid JSON: {ex.Message}");
    }

    if (root.ValueKind != JsonValueKind.Object)
    {
      throw new WorkflowInputException("Arguments must be a JSON object.");
    }

    HashSet<string> accepted = new(allowed, StringComparer.Ordinal);
    Dictionary<string, JsonElement> args = [with(StringComparer.Ordinal)];
    foreach (JsonProperty property in root.EnumerateObject())
    {
      if (!accepted.Contains(property.Name))
      {
        throw new WorkflowInputException($"Unknown parameter '{property.Name}'.");
      }

      args[property.Name] = property.Value.Clone();
    }

    return args;
  }

  /// <summary>The required non-empty string <paramref name="name"/>, trimmed.</summary>
  /// <param name="args">The parsed arguments.</param>
  /// <param name="name">The parameter name.</param>
  public static string RequireString(Dictionary<string, JsonElement> args, string name)
  {
    ArgumentNullException.ThrowIfNull(args);
    return !args.TryGetValue(name, out JsonElement element)
            || element.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(element.GetString())
        ? throw new WorkflowInputException($"'{name}' is required and must be a non-empty string.")
        : element.GetString()!.Trim();
  }

  /// <summary>The optional non-empty string <paramref name="name"/>, or null when absent.
  ///     <para>Present but blank is REFUSED rather than read as absent: a caller that sent an
  ///     empty description meant to clear it, and silently keeping the old one would do something
  ///     else.</para></summary>
  /// <param name="args">The parsed arguments.</param>
  /// <param name="name">The parameter name.</param>
  public static string? OptionalString(Dictionary<string, JsonElement> args, string name)
  {
    ArgumentNullException.ThrowIfNull(args);
    return !args.TryGetValue(name, out JsonElement element) || element.ValueKind == JsonValueKind.Null
        ? null
        : PresentString(element, name);
  }

  /// <summary>A parameter the caller sent, which must be a non-empty string.
  ///     <para>PRESENT BUT BLANK IS REFUSED rather than read as absent: a caller that sent an
  ///     empty value meant something by it, and silently treating it as 'not supplied' would do
  ///     something else.</para></summary>
  private static string PresentString(JsonElement element, string name) =>
      element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString())
          ? throw new WorkflowInputException($"'{name}' must be a non-empty string when present.")
          : element.GetString()!.Trim();

  /// <summary>The required integer <paramref name="name"/>.</summary>
  /// <param name="args">The parsed arguments.</param>
  /// <param name="name">The parameter name.</param>
  public static int RequireInt(Dictionary<string, JsonElement> args, string name)
  {
    ArgumentNullException.ThrowIfNull(args);
    return !args.TryGetValue(name, out JsonElement element)
            || element.ValueKind != JsonValueKind.Number
            || !element.TryGetInt32(out int value)
        ? throw new WorkflowInputException($"'{name}' is required and must be an integer.")
        : value;
  }

  /// <summary>The optional integer <paramref name="name"/>, or null when absent.</summary>
  /// <param name="args">The parsed arguments.</param>
  /// <param name="name">The parameter name.</param>
  public static int? OptionalInt(Dictionary<string, JsonElement> args, string name)
  {
    ArgumentNullException.ThrowIfNull(args);
    return !args.TryGetValue(name, out JsonElement element) || element.ValueKind == JsonValueKind.Null
        ? null
        : PresentInt(element, name);
  }

  /// <summary>A parameter the caller sent, which must be an integer.</summary>
  private static int PresentInt(JsonElement element, string name) =>
      element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int value)
          ? value
          : throw new WorkflowInputException($"'{name}' must be an integer when present.");

  /// <summary>The required id <paramref name="name"/>: an integer of at least 1, because no
  ///     stored row ever carries 0.</summary>
  /// <param name="args">The parsed arguments.</param>
  /// <param name="name">The parameter name.</param>
  public static int RequireId(Dictionary<string, JsonElement> args, string name)
  {
    int id = RequireInt(args, name);
    return id >= 1 ? id : throw new WorkflowInputException($"'{name}' must be >= 1.");
  }

  /// <summary>The verdict token, decoded by the record's own codec so the accepted spellings
  ///     have one home.</summary>
  /// <param name="args">The parsed arguments.</param>
  /// <param name="name">The parameter name.</param>
  public static Result<WorkflowReviewVerdict> Verdict(Dictionary<string, JsonElement> args,
      string name) => WorkflowReviewVerdictCodec.Decode(OptionalString(args, name));

  /// <summary>The four rubric dimensions, each a non-negative integer.</summary>
  /// <param name="args">The parsed arguments.</param>
  public static Result<WorkflowReviewScores> Scores(Dictionary<string, JsonElement> args)
  {
    ArgumentNullException.ThrowIfNull(args);
    if (!args.TryGetValue(ScoresParam, out JsonElement element)
        || element.ValueKind != JsonValueKind.Object)
    {
      throw new WorkflowInputException(
          $"'{ScoresParam}' is required and must be an object with '{CoverageField}', "
          + $"'{TestabilityField}', '{BlastRadiusField}', and '{StepDesignField}'.");
    }

    HashSet<string> fields = new(
        [CoverageField, TestabilityField, BlastRadiusField, StepDesignField], StringComparer.Ordinal);
    JsonProperty? unknown = element.EnumerateObject()
        .Cast<JsonProperty?>()
        .FirstOrDefault(property => !fields.Contains(property!.Value.Name));
    return unknown is { } rejected
        ? throw new WorkflowInputException($"Unknown parameter '{ScoresParam}.{rejected.Name}'.")
        : WorkflowReviewScores.Create(
            RequireField(element, CoverageField), RequireField(element, TestabilityField),
            RequireField(element, BlastRadiusField), RequireField(element, StepDesignField));
  }

  /// <summary>The cited findings. EVERY finding must say something and cite something, and the
  ///     refusal names the offender's index so a reviewer with twelve findings is not told only
  ///     that 'something' was uncited.</summary>
  /// <param name="args">The parsed arguments.</param>
  public static Result<IReadOnlyList<WorkflowReviewFinding>> Findings(
      Dictionary<string, JsonElement> args)
  {
    ArgumentNullException.ThrowIfNull(args);
    if (!args.TryGetValue(FindingsParam, out JsonElement element)
        || element.ValueKind != JsonValueKind.Array)
    {
      throw new WorkflowInputException($"'{FindingsParam}' is required and must be an array.");
    }

    List<WorkflowReviewFinding> findings = [];
    int index = 0;
    foreach (JsonElement item in element.EnumerateArray())
    {
      Result<WorkflowReviewFinding> finding = Finding(item, index);
      if (!finding.IsSuccess)
      {
        return Result.Failure<IReadOnlyList<WorkflowReviewFinding>>(finding.Error);
      }

      findings.Add(finding.Value);
      index++;
    }

    return Result.Success<IReadOnlyList<WorkflowReviewFinding>>(findings);
  }

  /// <summary>One finding, refused by index when it is not an object, names an unknown member,
  ///     or cites nothing.</summary>
  private static Result<WorkflowReviewFinding> Finding(JsonElement item, int index)
  {
    if (item.ValueKind != JsonValueKind.Object)
    {
      return Result.Failure<WorkflowReviewFinding>(new DomainError("InvalidActionInput",
          $"'{FindingsParam}[{index}]' must be a finding object with '{FindingText}' and "
          + $"'{FindingCitation}'."));
    }

    string? text = null;
    string? citation = null;
    foreach (JsonProperty property in item.EnumerateObject())
    {
      if (string.Equals(property.Name, FindingText, StringComparison.Ordinal))
      {
        text = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
      }
      else if (string.Equals(property.Name, FindingCitation, StringComparison.Ordinal))
      {
        citation = property.Value.ValueKind == JsonValueKind.String
            ? property.Value.GetString()
            : null;
      }
      else
      {
        return Result.Failure<WorkflowReviewFinding>(new DomainError("InvalidActionInput",
            $"Unknown parameter '{FindingsParam}[{index}].{property.Name}'."));
      }
    }

    Result<WorkflowReviewFinding> built = WorkflowReviewFinding.Create(text, citation);
    return built.IsSuccess
        ? built
        : Result.Failure<WorkflowReviewFinding>(new DomainError(built.Error.Code,
            $"finding {index}: {built.Error.Message}"));
  }

  /// <summary>One integer field of the scores object.</summary>
  private static int RequireField(JsonElement scores, string name)
  {
    foreach (JsonProperty property in scores.EnumerateObject())
    {
      if (!string.Equals(property.Name, name, StringComparison.Ordinal))
      {
        continue;
      }

      return property.Value.ValueKind == JsonValueKind.Number
              && property.Value.TryGetInt32(out int value)
          ? value
          : throw new WorkflowInputException($"'{ScoresParam}.{name}' must be an integer.");
    }

    throw new WorkflowInputException($"'{ScoresParam}.{name}' is required.");
  }
}
