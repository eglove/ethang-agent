using System.Globalization;
using System.Text.Json;

namespace eThangAgent.MutationGate;

/// <summary>Raises the checked-in mutation baseline from the scores one run measured, confirmed
///     against the scores the previous run measured.</summary>
internal static class Program
{
  private const string Usage =
      "usage: eThangAgent.MutationGate --baseline <file> --scores <dir> [--previous <dir>]\n"
      + "       eThangAgent.MutationGate --plan <repository-root> [--changed-files <file>]";

  private const string Clean = "mutation gate: no raise";

  private static readonly JsonSerializerOptions BaselineJson = new()
  {
    WriteIndented = true,
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
  };

  private static readonly JsonSerializerOptions MatrixJson = new()
  {
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
  };

  private static int Main(string[] args)
  {
    if (!TryParse(args, out Options options))
    {
      WriteError(Usage);
      return 2;
    }

    if (options.PlanRoot.Length > 0)
    {
      return RunPlan(options);
    }

    if (!TryReadBaseline(options.Baseline, out Dictionary<string, int> baseline, out string baselineError))
    {
      WriteError(baselineError);
      return 1;
    }

    if (!TryReadScores(options.Scores, true, out Dictionary<string, double> measured, out string scoresError))
    {
      WriteError(scoresError);
      return 1;
    }

    Dictionary<string, double> previous = [with(StringComparer.Ordinal)];
    if (options.Previous.Length > 0
        && !TryReadScores(options.Previous, false, out previous, out string previousError))
    {
      WriteError(previousError);
      return 1;
    }

    if (!MutationRatchet.TryApply(baseline, measured, previous, out IReadOnlyList<string> changes, out string error))
    {
      WriteError(error);
      return 1;
    }

    if (changes.Count == 0)
    {
      Write(Clean);
      return 0;
    }

    foreach (string change in changes)
    {
      Write($"mutation baseline: {change}");
    }

    WriteBaseline(options.Baseline, baseline);
    return 0;
  }

  private static int RunPlan(Options options)
  {
    IReadOnlyCollection<string>? changed = null;
    if (options.ChangedFiles.Length > 0)
    {
      if (!File.Exists(options.ChangedFiles))
      {
        WriteError($"changed files list not found: {options.ChangedFiles}");
        return 1;
      }

      changed = [.. File.ReadAllLines(options.ChangedFiles).Where(line => !string.IsNullOrWhiteSpace(line))];
    }

    if (!MutationPlan.TryBuild(options.PlanRoot, changed, out IReadOnlyList<MutationTarget> targets,
        out IReadOnlyList<string> uncovered, out string error))
    {
      WriteError(error);
      return 1;
    }

    MatrixFile matrix = new([.. targets.Select(target => new MatrixEntry(target.Project, target.TestDirectory))]);
    Write(string.Create(CultureInfo.InvariantCulture, $"count={targets.Count}"));
    Write("matrix=" + JsonSerializer.Serialize(matrix, MatrixJson));
    Write("uncovered=" + string.Join(",", uncovered));
    return 0;
  }

  private static bool TryParse(string[] args, out Options options)
  {
    options = new Options(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);
    Parsed parsed = new();
    int index = 0;
    while (index < args.Length)
    {
      string argument = args[index];
      bool hasValue = index + 1 < args.Length;
      switch (argument)
      {
        case "--baseline" when hasValue:
          parsed.Baseline = args[index + 1];
          index += 2;
          break;
        case "--scores" when hasValue:
          parsed.Scores = args[index + 1];
          index += 2;
          break;
        case "--previous" when hasValue:
          parsed.Previous = args[index + 1];
          index += 2;
          break;
        case "--plan" when hasValue:
          parsed.PlanRoot = args[index + 1];
          index += 2;
          break;
        case "--changed-files" when hasValue:
          parsed.ChangedFiles = args[index + 1];
          index += 2;
          break;
        default:
          return false;
      }
    }

    if (parsed.PlanRoot.Length > 0)
    {
      if (parsed.Baseline.Length > 0 || parsed.Scores.Length > 0 || parsed.Previous.Length > 0)
      {
        return false;
      }

      options = new Options(string.Empty, string.Empty, string.Empty, parsed.PlanRoot, parsed.ChangedFiles);
      return true;
    }

    if (parsed.Baseline.Length == 0 || parsed.Scores.Length == 0 || parsed.ChangedFiles.Length > 0)
    {
      return false;
    }

    options = new Options(parsed.Baseline, parsed.Scores, parsed.Previous, string.Empty, string.Empty);
    return true;
  }

  private static bool TryReadBaseline(string path, out Dictionary<string, int> baseline, out string error)
  {
    baseline = [with(StringComparer.Ordinal)];
    error = string.Empty;
    if (!File.Exists(path))
    {
      error = $"mutation baseline not found: {path}";
      return false;
    }

    try
    {
      BaselineFile? file = JsonSerializer.Deserialize<BaselineFile>(File.ReadAllText(path), BaselineJson);
      if (file is null)
      {
        error = $"mutation baseline is not readable: {path}";
        return false;
      }

      foreach (KeyValuePair<string, int> entry in file.Projects)
      {
        baseline[entry.Key] = entry.Value;
      }
    }
    catch (Exception exception) when (exception is JsonException or NotSupportedException)
    {
      error = $"mutation baseline is not readable: {path}: {exception.Message}";
      return false;
    }

    return true;
  }

  /// <summary>Reads every score file in <paramref name="directory" />. A directory the run did
  ///     not produce is empty when <paramref name="required" /> is false and an error when it is
  ///     true.</summary>
  private static bool TryReadScores(
      string directory,
      bool required,
      out Dictionary<string, double> scores,
      out string error)
  {
    scores = [with(StringComparer.Ordinal)];
    error = string.Empty;
    if (!Directory.Exists(directory))
    {
      if (required)
      {
        error = $"mutation scores not found: {directory}";
        return false;
      }

      return true;
    }

    foreach (string path in Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
    {
      ScoreFile? file;
      try
      {
        file = JsonSerializer.Deserialize<ScoreFile>(File.ReadAllText(path), BaselineJson);
      }
      catch (Exception exception) when (exception is JsonException or NotSupportedException)
      {
        error = $"mutation score is not readable: {path}: {exception.Message}";
        return false;
      }

      if (file is null || file.Project.Length == 0)
      {
        error = $"mutation score names no project: {path}";
        return false;
      }

      if (!scores.TryAdd(file.Project, file.Score))
      {
        error = $"mutation score names {file.Project} more than once: {path}";
        return false;
      }
    }

    return true;
  }

  private static void Write(string text) => Console.WriteLine(text);

  private static void WriteError(string text) => Console.Error.WriteLine(text);

  private static void WriteBaseline(string path, Dictionary<string, int> baseline)
  {
    BaselineFile file = new(new Dictionary<string, int>(baseline, StringComparer.Ordinal));
    File.WriteAllText(path, JsonSerializer.Serialize(file, BaselineJson) + Environment.NewLine);
  }

  private sealed record Options(string Baseline, string Scores, string Previous, string PlanRoot, string ChangedFiles);

  private sealed record MatrixFile(IReadOnlyList<MatrixEntry> Include);

  private sealed record MatrixEntry(string Project, string TestDirectory);

  private sealed record BaselineFile(Dictionary<string, int> Projects);

  // Named decision (CA1812): JsonSerializer materializes ScoreFile instances during
  // deserialization; the analyzer cannot see the call.
#pragma warning disable CA1812 // Avoid uninstantiated internal classes
  private sealed record ScoreFile(string Project, double Score);
#pragma warning restore CA1812 // Avoid uninstantiated internal classes

  private sealed class Parsed
  {
    public string Baseline { get; set; } = string.Empty;

    public string Scores { get; set; } = string.Empty;

    public string Previous { get; set; } = string.Empty;

    public string PlanRoot { get; set; } = string.Empty;

    public string ChangedFiles { get; set; } = string.Empty;
  }
}
