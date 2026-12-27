using System.Globalization;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace eThangAgent.CoverageGate;

/// <summary>Compares the property run's cobertura report against a whole-repo line-coverage
///     baseline: one percentage over every production source file the report names. A run
///     below the baseline fails, a run above it raises the baseline, and the required invariant
///     surfaces must be covered by the run at all.</summary>
internal static class PropertyCoverageGate
{
  /// <summary>Covered lines a run may lose and still match the baseline: the run-to-run spread
  ///     of generated-input coverage.</summary>
  private const double LineTolerance = 10.0;

  private const string Header = "property coverage   covered   valid    now%   base%   delta";

  private static readonly JsonSerializerOptions BaselineJson = new()
  {
    WriteIndented = true,
    NewLine = "\n",
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
  };

  public static void WriteHeader() => Write(Header);

  private static void Write(string text) => Console.WriteLine(text);

  public static bool TryReadBaseline(string path, out PropertyBaseline baseline, out string error)
  {
    baseline = new PropertyBaseline(0, []);
    error = string.Empty;
    if (!File.Exists(path))
    {
      error = $"property coverage baseline not found: {path}";
      return false;
    }

    try
    {
      using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
      double total = document.RootElement.GetProperty("total").GetDouble();
      string[] required = document.RootElement.TryGetProperty("required", out JsonElement requiredElement)
          ? [.. requiredElement.EnumerateArray().Select(item => item.GetString() ?? string.Empty)]
          : [];
      baseline = new PropertyBaseline(total, required);
    }
    catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
    {
      error = $"property coverage baseline is not readable: {path}: {exception.Message}";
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

  public static void PrintRow(Dictionary<string, FileCoverage> coverage, PropertyBaseline baseline)
  {
    FileCoverage now = Measure(coverage);
    string was = baseline.Total.ToString("F2", CultureInfo.InvariantCulture);
    string delta = (now.Percent - baseline.Total).ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);
    Write($"{"all production files",-20} {now.Covered,8} {now.Valid,7} {now.Percent,7:F2} {was,7} {delta,7}");
  }

  public static List<string> Regressions(Dictionary<string, FileCoverage> coverage, PropertyBaseline baseline)
  {
    List<string> regressions =
    [
        .. baseline.Required
            .Where(required => !coverage.ContainsKey(required))
            .OrderBy(name => name, StringComparer.Ordinal)
            .Select(required => $"{required}: not covered by the run (required invariant surface)"),
    ];
    FileCoverage now = Measure(coverage);
    if (IsRegression(baseline.Total, now.Percent, now.Valid))
    {
      regressions.Add($"property coverage: {Format(baseline.Total)}% -> {Format(now.Percent)}%");
    }

    return regressions;
  }

  public static PropertyBaseline Update(Dictionary<string, FileCoverage> coverage, PropertyBaseline baseline)
  {
    FileCoverage now = Measure(coverage);
    return new PropertyBaseline(Math.Round(now.Percent, 2), baseline.Required);
  }

  public static PropertyBaseline Ratchet(
      Dictionary<string, FileCoverage> coverage,
      PropertyBaseline baseline,
      out bool changed)
  {
    FileCoverage now = Measure(coverage);
    double measured = Math.Round(now.Percent, 2);
    changed = IsImprovement(baseline.Total, measured, now.Valid);
    return changed ? new PropertyBaseline(measured, baseline.Required) : baseline;
  }

  public static void WriteBaseline(string path, PropertyBaseline baseline)
  {
    string json = JsonSerializer.Serialize(new PropertyBaselineFile(baseline.Total, baseline.Required), BaselineJson);
    File.WriteAllText(path, json + "\n");
  }

  private static FileCoverage Measure(Dictionary<string, FileCoverage> coverage) =>
      new(coverage.Values.Sum(file => file.Covered), coverage.Values.Sum(file => file.Valid));

  private static string Format(double value) => value.ToString("F2", CultureInfo.InvariantCulture);

  private static bool IsRegression(double was, double now, int valid) =>
      was - now > 0 && (was - now) / 100.0 * valid > LineTolerance;

  private static bool IsImprovement(double was, double now, int valid) =>
      now - was > 0 && (now - was) / 100.0 * valid > LineTolerance;

  private sealed record PropertyBaselineFile(double Total, string[] Required);
}

/// <summary>The whole-repo property coverage baseline: one percentage over every production
///     source file the property run measured, plus the named invariant surfaces that must be
///     covered by it.</summary>
internal sealed record PropertyBaseline(double Total, string[] Required);

/// <summary>Line coverage of one production source file, or of the whole report.</summary>
internal sealed class FileCoverage
{
  public FileCoverage()
  {
  }

  public FileCoverage(int covered, int valid)
  {
    Covered = covered;
    Valid = valid;
  }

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
