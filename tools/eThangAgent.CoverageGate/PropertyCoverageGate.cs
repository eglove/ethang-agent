using System.Globalization;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace eThangAgent.CoverageGate;

/// <summary>Compares the property run's cobertura report against a line-coverage baseline:
///     one percentage over the production assemblies the baseline names. A run below the
///     baseline fails; the baseline rises only to a total two consecutive runs both reached.
///     Production assemblies the report measures that the baseline does not name are not
///     counted toward the total.</summary>
internal static class PropertyCoverageGate
{
  /// <summary>Covered lines a run may lose and still match the baseline: the run-to-run spread
  ///     of generated-input coverage, which measured 33 lines between runs on unchanged
  ///     production code (1094 to 1127 covered lines of 40358).</summary>
  private const double LineTolerance = 40.0;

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
      JsonElement root = document.RootElement;
      double total = root.GetProperty("total").GetDouble();
      List<string> assemblies = [];
      foreach (JsonElement entry in root.GetProperty("assemblies").EnumerateArray())
      {
        string name = entry.GetString() ?? string.Empty;
        if (name.Length == 0 || assemblies.Contains(name, StringComparer.Ordinal))
        {
          error = $"property coverage baseline names an empty or repeated assembly: {path}";
          return false;
        }

        assemblies.Add(name);
      }

      if (assemblies.Count == 0)
      {
        error = $"property coverage baseline names no assembly: {path}";
        return false;
      }

      baseline = new PropertyBaseline(total, assemblies);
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
    Dictionary<(string Assembly, string File, string Line), int> hits = [];
    foreach (string report in reports)
    {
      if (!TryReadReport(report, hits, out error))
      {
        return false;
      }
    }

    error = string.Empty;
    foreach (KeyValuePair<(string Assembly, string File, string Line), int> entry in hits)
    {
      FileCoverage current = coverage.TryGetValue(entry.Key.Assembly, out FileCoverage? seen) ? seen : new FileCoverage();
      current.Add(entry.Value > 0);
      coverage[entry.Key.Assembly] = current;
    }

    if (coverage.Count > 0)
    {
      return true;
    }

    error = "no production source file appears in the coverage report";
    return false;
  }

  private static bool TryReadReport(
      string report,
      Dictionary<(string Assembly, string File, string Line), int> hits,
      out string error)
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
        ReadPackage(package, name, hits);
      }
    }

    return true;
  }

  private static void ReadPackage(
      XElement package,
      string assembly,
      Dictionary<(string Assembly, string File, string Line), int> hits)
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
        (string Assembly, string File, string Line) key = (assembly, file, number);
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

  public static bool TryMeasure(
      Dictionary<string, FileCoverage> coverage,
      IReadOnlyList<string> assemblies,
      out FileCoverage measured,
      out string error)
  {
    measured = new FileCoverage();
    error = string.Empty;
    string[] missing = [.. assemblies.Where(name => !coverage.ContainsKey(name)).Order(StringComparer.Ordinal)];
    if (missing.Length > 0)
    {
      error = $"property coverage report does not measure the baseline's assemblies: {string.Join(", ", missing)}";
      return false;
    }

    measured = new FileCoverage(
        assemblies.Sum(name => coverage[name].Covered),
        assemblies.Sum(name => coverage[name].Valid));
    return true;
  }

  public static void PrintRow(FileCoverage now, PropertyBaseline baseline)
  {
    string was = baseline.Total.ToString("F2", CultureInfo.InvariantCulture);
    string delta = (now.Percent - baseline.Total).ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);
    Write($"{"all production files",-20} {now.Covered,8} {now.Valid,7} {now.Percent,7:F2} {was,7} {delta,7}");
  }

  public static List<string> Regressions(FileCoverage now, PropertyBaseline baseline) =>
      IsRegression(baseline.Total, now.Percent, now.Valid)
          ? [$"property coverage: {Format(baseline.Total)}% -> {Format(now.Percent)}%"]
          : [];

  public static PropertyBaseline Update(FileCoverage now, IReadOnlyList<string> assemblies) =>
      new(Math.Round(now.Percent, 2), assemblies);

  /// <summary>Raises the baseline to the lower of this run's total and the previous run's,
  ///     and only when that total clears the improvement bound: a total one run reached alone
  ///     never raises the gate.</summary>
  public static PropertyBaseline Ratchet(
      FileCoverage measured,
      FileCoverage previous,
      PropertyBaseline baseline,
      out bool changed)
  {
    double reached = Math.Round(Math.Min(measured.Percent, previous.Percent), 2);
    changed = IsImprovement(baseline.Total, reached, measured.Valid);
    return changed ? new PropertyBaseline(reached, baseline.Assemblies) : baseline;
  }

  public static void WriteBaseline(string path, PropertyBaseline baseline)
  {
    string[] assemblies = [.. baseline.Assemblies.Order(StringComparer.Ordinal)];
    string json = JsonSerializer.Serialize(new PropertyBaselineFile(baseline.Total, assemblies), BaselineJson);
    File.WriteAllText(path, json + "\n");
  }

  /// <summary>Writes one run's measured totals as the measurement the ratchet compares with
  ///     the previous run's measurement.</summary>
  public static void WriteMeasurement(string path, FileCoverage measured)
  {
    string json = JsonSerializer.Serialize(new MeasurementFile(measured.Covered, measured.Valid), BaselineJson);
    File.WriteAllText(path, json + "\n");
  }

  public static bool TryReadMeasurement(string path, out FileCoverage measurement, out string error)
  {
    measurement = new FileCoverage();
    error = string.Empty;
    if (!File.Exists(path))
    {
      error = $"property coverage measurement not found: {path}";
      return false;
    }

    try
    {
      using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
      JsonElement root = document.RootElement;
      int covered = root.GetProperty("covered").GetInt32();
      int valid = root.GetProperty("valid").GetInt32();
      if (covered < 0 || valid < 0 || covered > valid)
      {
        error = string.Create(
            CultureInfo.InvariantCulture,
            $"property coverage measurement is not valid: {path}: {covered} covered of {valid} valid lines");
        return false;
      }

      measurement = new FileCoverage(covered, valid);
    }
    catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
    {
      error = $"property coverage measurement is not readable: {path}: {exception.Message}";
      return false;
    }

    return true;
  }

  /// <summary>Reads the previous run's measurement from the directory the ratchet job
  ///     downloaded it into. A directory holding no measurement yields no previous run.</summary>
  public static bool TryReadPreviousMeasurement(string directory, out FileCoverage? previous, out string error)
  {
    previous = null;
    error = string.Empty;
    if (directory.Length == 0 || !Directory.Exists(directory))
    {
      return true;
    }

    string[] files = [.. Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];
    if (files.Length == 0)
    {
      return true;
    }

    if (files.Length > 1)
    {
      error = $"property coverage measurement directory holds more than one measurement: {directory}";
      return false;
    }

    if (!TryReadMeasurement(files[0], out FileCoverage measurement, out string readError))
    {
      error = readError;
      return false;
    }

    previous = measurement;
    return true;
  }

  private static string Format(double value) => value.ToString("F2", CultureInfo.InvariantCulture);

  private static bool IsRegression(double was, double now, int valid) =>
      was - now > 0 && (was - now) / 100.0 * valid > LineTolerance;

  private static bool IsImprovement(double was, double now, int valid) =>
      now - was > 0 && (now - was) / 100.0 * valid > LineTolerance;

  private sealed record PropertyBaselineFile(double Total, IReadOnlyList<string> Assemblies);

  private sealed record MeasurementFile(int Covered, int Valid);
}

/// <summary>The property coverage baseline: one percentage over the production assemblies
///     it names.</summary>
internal sealed record PropertyBaseline(double Total, IReadOnlyList<string> Assemblies);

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
