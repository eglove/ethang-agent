using System.Globalization;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace eThangAgent.CoverageGate;

/// <summary>Compares a cobertura report against a per-file baseline of every production source
///     file. A file that drops below its baseline fails the run; the baseline ratchets up when a
///     run beats it and takes in files the report names for the first time. The required surfaces
///     are the named invariants that must be covered by the run at all.</summary>
internal static class FileCoverageGate
{
  private const double Tolerance = 5.0;
  private const double LineTolerance = 5.0;
  private const string Header = "file                                           covered   valid    now%   base%   delta";

  private static readonly JsonSerializerOptions BaselineJson = new()
  {
    WriteIndented = true,
    NewLine = "\n",
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
  };

  public static void WriteHeader() => Write(Header);

  private static void Write(string text) => Console.WriteLine(text);

  public static bool TryReadBaseline(string path, out FileBaseline baseline, out string error)
  {
    baseline = new FileBaseline([with(StringComparer.Ordinal)], []);
    error = string.Empty;
    if (!File.Exists(path))
    {
      error = $"file coverage baseline not found: {path}";
      return false;
    }

    try
    {
      using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
      Dictionary<string, double> files = [with(StringComparer.Ordinal)];
      foreach (JsonProperty property in document.RootElement.GetProperty("files").EnumerateObject())
      {
        files[property.Name] = property.Value.GetDouble();
      }

      string[] required = document.RootElement.TryGetProperty("required", out JsonElement requiredElement)
          ? [.. requiredElement.EnumerateArray().Select(item => item.GetString() ?? string.Empty)]
          : [];
      baseline = new FileBaseline(files, required);
    }
    catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
    {
      error = $"file coverage baseline is not readable: {path}: {exception.Message}";
      return false;
    }

    return true;
  }

  public static bool TryReadCoverage(
      IReadOnlyList<string> reports,
      out Dictionary<string, FileCoverage> coverage,
      out string error)
  {
    coverage = [with(StringComparer.Ordinal)];
    Dictionary<(string File, string Line), int> hits = [];
    foreach (string report in reports)
    {
      if (!TryReadReport(report, hits, out error))
      {
        return false;
      }
    }

    error = string.Empty;
    foreach (KeyValuePair<(string File, string Line), int> entry in hits)
    {
      FileCoverage current = coverage.TryGetValue(entry.Key.File, out FileCoverage? seen) ? seen : new FileCoverage();
      current.Add(entry.Value > 0);
      coverage[entry.Key.File] = current;
    }

    if (coverage.Count > 0)
    {
      return true;
    }

    error = "no production source file appears in the coverage report";
    return false;
  }

  private static bool TryReadReport(string report, Dictionary<(string File, string Line), int> hits, out string error)
  {
    error = string.Empty;
    if (!File.Exists(report))
    {
      error = $"coverage report not found: {report}";
      return false;
    }

    XDocument document;
    try
    {
      document = XDocument.Load(report);
    }
    catch (XmlException exception)
    {
      error = $"coverage report is not valid XML: {report}: {exception.Message}";
      return false;
    }

    foreach (XElement package in document.Descendants("package"))
    {
      string name = (string?)package.Attribute("name") ?? string.Empty;
      if (name.Length > 0 && IsProductionPackage(name))
      {
        ReadPackage(package, hits);
      }
    }

    return true;
  }

  private static void ReadPackage(XElement package, Dictionary<(string File, string Line), int> hits)
  {
    foreach (XElement type in package.Descendants("class"))
    {
      string? filename = (string?)type.Attribute("filename");
      string? file = filename is null ? null : NormalizeSourcePath(filename);
      if (file is null)
      {
        continue;
      }

      foreach (XElement line in type.Descendants("line"))
      {
        string? number = (string?)line.Attribute("number");
        if (number is null)
        {
          continue;
        }

        _ = int.TryParse(
            (string?)line.Attribute("hits"),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out int count);
        (string File, string Line) key = (file, number);
        if (!hits.TryGetValue(key, out int seen) || count > seen)
        {
          hits[key] = count;
        }
      }
    }
  }

  public static string? NormalizeSourcePath(string filename)
  {
    string normalized = filename.Replace('\\', '/');
    int index = normalized.IndexOf("/src/", StringComparison.OrdinalIgnoreCase);
    if (index < 0)
    {
      return null;
    }

    string relative = normalized[(index + 1)..];
    return relative.Contains("/obj/", StringComparison.OrdinalIgnoreCase)
        || relative.Contains("/bin/", StringComparison.OrdinalIgnoreCase)
        ? null
        : relative;
  }

  private static bool IsProductionPackage(string name) =>
      name.StartsWith("eThangAgent.", StringComparison.Ordinal)
      && !name.EndsWith(".Tests", StringComparison.Ordinal)
      && !string.Equals(name, "eThangAgent.TestSupport", StringComparison.Ordinal)
      && !string.Equals(name, "eThangAgent.Tests.Shared", StringComparison.Ordinal);

  public static void PrintRows(Dictionary<string, FileCoverage> coverage, FileBaseline baseline)
  {
    SortedSet<string> keys = new(baseline.Required, StringComparer.Ordinal);
    foreach (string file in baseline.Files
        .Where(entry => coverage.TryGetValue(entry.Key, out FileCoverage? now)
            && Math.Abs(Math.Round(now.Percent, 2) - entry.Value) > 0.001)
        .Select(entry => entry.Key))
    {
      _ = keys.Add(file);
    }

    foreach (string key in keys)
    {
      if (!coverage.TryGetValue(key, out FileCoverage? now))
      {
        string baselineText = baseline.Files.TryGetValue(key, out double known)
            ? known.ToString("F2", CultureInfo.InvariantCulture)
            : "-";
        Write($"{key,-46} {"-",8} {"-",7} {"-",7} {baselineText,7} {"-",7}  not in the report");
        continue;
      }

      double measured = now.Percent;
      string was = baseline.Files.TryGetValue(key, out double previous)
          ? previous.ToString("F2", CultureInfo.InvariantCulture)
          : "-";
      string delta = baseline.Files.TryGetValue(key, out double before)
          ? (measured - before).ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)
          : "-";
      Write($"{key,-46} {now.Covered,8} {now.Valid,7} {measured,7:F2} {was,7} {delta,7}");
    }
  }

  public static List<string> Regressions(Dictionary<string, FileCoverage> coverage, FileBaseline baseline)
  {
    List<string> regressions = [];
    regressions.AddRange(baseline.Required
        .Where(required => !coverage.ContainsKey(required))
        .OrderBy(name => name, StringComparer.Ordinal)
        .Select(required => $"{required}: not covered by the run (required invariant surface)"));
    regressions.AddRange(baseline.Files
        .Where(entry => coverage.TryGetValue(entry.Key, out FileCoverage? now)
            && IsRegression(entry.Value, now.Percent, now.Valid))
        .OrderBy(entry => entry.Key, StringComparer.Ordinal)
        .Select(entry => $"{entry.Key}: {Format(entry.Value)}% -> {Format(coverage[entry.Key].Percent)}%"));
    return regressions;
  }

  public static FileBaseline Update(Dictionary<string, FileCoverage> coverage, FileBaseline baseline) =>
      new(Measure(coverage), baseline.Required);

  public static FileBaseline Ratchet(
      Dictionary<string, FileCoverage> coverage,
      FileBaseline baseline,
      out bool changed)
  {
    Dictionary<string, double> files = new(baseline.Files, StringComparer.Ordinal);
    changed = false;
    foreach (KeyValuePair<string, FileCoverage> entry in coverage)
    {
      double measured = Math.Round(entry.Value.Percent, 2);
      bool known = files.TryGetValue(entry.Key, out double was);
      if (!known || IsImprovement(was, measured, entry.Value.Valid))
      {
        files[entry.Key] = measured;
        changed = true;
      }
    }

    return new FileBaseline(files, baseline.Required);
  }

  private static Dictionary<string, double> Measure(Dictionary<string, FileCoverage> coverage) =>
      coverage.OrderBy(pair => pair.Key, StringComparer.Ordinal)
          .ToDictionary(pair => pair.Key, pair => Math.Round(pair.Value.Percent, 2), StringComparer.Ordinal);

  public static void WriteBaseline(string path, FileBaseline baseline)
  {
    string json = JsonSerializer.Serialize(new FileBaselineFile(baseline.Files, baseline.Required), BaselineJson);
    File.WriteAllText(path, json + "\n");
  }

  private static string Format(double value) => value.ToString("F2", CultureInfo.InvariantCulture);

  private static bool IsRegression(double was, double now, int valid) =>
      was - now > Tolerance && (was - now) / 100.0 * valid > LineTolerance;

  private static bool IsImprovement(double was, double now, int valid) =>
      now - was > Tolerance && (now - was) / 100.0 * valid > LineTolerance;

  private sealed record FileBaselineFile(Dictionary<string, double> Files, string[] Required);
}

/// <summary>One production source file's baseline: every file the property run measured, plus the
///     named invariant surfaces that must be covered by it.</summary>
internal sealed record FileBaseline(Dictionary<string, double> Files, string[] Required);

/// <summary>Line coverage of one production source file.</summary>
internal sealed class FileCoverage
{
  public int Covered { get; private set; }

  public int Valid { get; private set; }

  public double Percent => Valid == 0 ? 0 : 100.0 * Covered / Valid;

  public void Add(bool covered)
  {
    Valid++;
    if (covered)
    {
      Covered++;
    }
  }
}
