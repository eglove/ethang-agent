using System.Globalization;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace eThangAgent.CoverageGate;

/// <summary>Compares a merged cobertura report against the checked-in line-coverage baseline.
///     A production assembly that drops below its baseline, or a new assembly below the
///     documented minimum, fails the run.</summary>
internal static class Program
{
  private const string Usage =
      "usage: eThangAgent.CoverageGate --baseline <file> --report <cobertura.xml> [--report <file>] [--update]";

  private const double MinimumForNewAssembly = 80.0;
  private const double Tolerance = 0.005;
  private const string Header = "assembly                                       covered   valid    now%   base%   delta";
  private const string Clean = "coverage gate: no regression";
  private const string Written = "baseline written";

  private static readonly JsonSerializerOptions BaselineJson = new()
  {
    WriteIndented = true,
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
  };

  private static int Main(string[] args)
  {
    if (!TryParse(args, out Options options))
    {
      Console.Error.WriteLine(Usage);
      return 2;
    }

    if (!TryReadCoverage(options.Reports, out Dictionary<string, Coverage> coverage, out string readError))
    {
      Console.Error.WriteLine(readError);
      return 1;
    }

    if (options.Update)
    {
      WriteBaseline(options.Baseline, coverage);
      Console.WriteLine($"{Written}: {options.Baseline} ({coverage.Count} assemblies)");
      return 0;
    }

    if (!TryReadBaseline(options.Baseline, out Dictionary<string, double> baseline, out string baselineError))
    {
      Console.Error.WriteLine(baselineError);
      return 1;
    }

    Write(Header);
    PrintRows(coverage, baseline);
    List<string> regressions = Regressions(coverage, baseline);
    if (regressions.Count == 0)
    {
      Write(Clean);
      return 0;
    }

    foreach (string regression in regressions)
    {
      Console.Error.WriteLine($"coverage regression: {regression}");
    }

    return 1;
  }

  private static void PrintRows(Dictionary<string, Coverage> coverage, Dictionary<string, double> baseline)
  {
    foreach (KeyValuePair<string, Coverage> entry in coverage.OrderBy(pair => pair.Key, StringComparer.Ordinal))
    {
      double now = entry.Value.Percent;
      string was = baseline.TryGetValue(entry.Key, out double known)
          ? known.ToString("F2", CultureInfo.InvariantCulture)
          : "-";
      string delta = baseline.TryGetValue(entry.Key, out double previous)
          ? (now - previous).ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)
          : "-";
      string note = Note(entry.Key, now, baseline);
      Console.WriteLine(
          $"{entry.Key,-46} {entry.Value.Covered,8} {entry.Value.Valid,7} {now,7:F2} {was,7} {delta,7}{note}");
    }

    foreach (string missing in baseline.Keys.Where(name => !coverage.ContainsKey(name)).OrderBy(name => name, StringComparer.Ordinal))
    {
      Console.WriteLine($"{missing,-46} {"-",8} {"-",7} {"-",7} {baseline[missing],7:F2} {"-",7}  not in the report");
    }
  }

  private static void Write(string text) => Console.WriteLine(text);

  private static string Note(string assembly, double now, Dictionary<string, double> baseline)
  {
    string note = string.Empty;
    if (!baseline.TryGetValue(assembly, out double was))
    {
      note = now < MinimumForNewAssembly ? "  BELOW MINIMUM" : "  new";
    }
    else if (now - was < -Tolerance)
    {
      note = "  REGRESSION";
    }

    return note;
  }

  private static List<string> Regressions(Dictionary<string, Coverage> coverage, Dictionary<string, double> baseline)
  {
    List<string> regressions = [];
    foreach (KeyValuePair<string, Coverage> entry in coverage.OrderBy(pair => pair.Key, StringComparer.Ordinal))
    {
      double now = entry.Value.Percent;
      if (baseline.TryGetValue(entry.Key, out double was))
      {
        if (now - was < -Tolerance)
        {
          regressions.Add($"{entry.Key}: {Format(was)}% -> {Format(now)}%");
        }

        continue;
      }

      if (now < MinimumForNewAssembly)
      {
        regressions.Add($"{entry.Key}: new assembly at {Format(now)}%, minimum {Format(MinimumForNewAssembly)}%");
      }
    }

    return regressions;
  }

  private static string Format(double value) => value.ToString("F2", CultureInfo.InvariantCulture);

  private static bool TryParse(string[] args, out Options options)
  {
    options = new Options(string.Empty, [], false);
    string baseline = string.Empty;
    List<string> reports = [];
    bool update = false;
    int index = 0;
    while (index < args.Length)
    {
      string argument = args[index];
      bool hasValue = index + 1 < args.Length;
      if (string.Equals(argument, "--baseline", StringComparison.Ordinal) && hasValue)
      {
        baseline = args[index + 1];
        index += 2;
        continue;
      }

      if (string.Equals(argument, "--report", StringComparison.Ordinal) && hasValue)
      {
        reports.Add(args[index + 1]);
        index += 2;
        continue;
      }

      if (string.Equals(argument, "--update", StringComparison.Ordinal))
      {
        update = true;
        index++;
        continue;
      }

      return false;
    }

    if (baseline.Length == 0 || (!update && reports.Count == 0))
    {
      return false;
    }

    options = new Options(baseline, reports, update);
    return true;
  }

  private static bool TryReadCoverage(
      IReadOnlyList<string> reports,
      out Dictionary<string, Coverage> coverage,
      out string error)
  {
    coverage = [with(StringComparer.Ordinal)];
    Dictionary<(string File, string Line), int> hits = [];
    Dictionary<string, string> assemblyOf = [with(StringComparer.Ordinal)];
    foreach (string report in reports)
    {
      if (!TryReadReport(report, hits, assemblyOf, out error))
      {
        return false;
      }
    }

    error = string.Empty;
    foreach (KeyValuePair<(string File, string Line), int> entry in hits)
    {
      string assembly = assemblyOf[entry.Key.File];
      Coverage current = coverage.TryGetValue(assembly, out Coverage? seen) ? seen : new Coverage();
      current.Add(entry.Value > 0);
      coverage[assembly] = current;
    }

    if (coverage.Count > 0)
    {
      return true;
    }

    error = "no production assembly appears in the coverage report";
    return false;
  }

  private static bool TryReadReport(
      string report,
      Dictionary<(string File, string Line), int> hits,
      Dictionary<string, string> assemblyOf,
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
        ReadPackage(package, name, hits, assemblyOf);
      }
    }

    return true;
  }

  private static void ReadPackage(
      XElement package,
      string assembly,
      Dictionary<(string File, string Line), int> hits,
      Dictionary<string, string> assemblyOf)
  {
    foreach (XElement type in package.Descendants("class"))
    {
      string? filename = (string?)type.Attribute("filename");
      if (filename is null || !IsProductionSource(filename))
      {
        continue;
      }

      string file = filename.Replace('\\', '/');
      assemblyOf[file] = assembly;
      ReadLines(type, file, hits);
    }
  }

  private static void ReadLines(XElement type, string file, Dictionary<(string File, string Line), int> hits)
  {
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

  private static bool IsProductionPackage(string name) =>
      name.StartsWith("eThangAgent.", StringComparison.Ordinal)
      && !name.EndsWith(".Tests", StringComparison.Ordinal)
      && !string.Equals(name, "eThangAgent.TestSupport", StringComparison.Ordinal)
      && !string.Equals(name, "eThangAgent.Tests.Shared", StringComparison.Ordinal);

  private static bool IsProductionSource(string filename) =>
      filename.Replace('\\', '/').Contains("/src/", StringComparison.OrdinalIgnoreCase);

  private static bool TryReadBaseline(
      string path,
      out Dictionary<string, double> baseline,
      out string error)
  {
    baseline = [with(StringComparer.Ordinal)];
    error = string.Empty;
    if (!File.Exists(path))
    {
      error = $"coverage baseline not found: {path}";
      return false;
    }

    try
    {
      using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
      foreach (JsonProperty property in document.RootElement.GetProperty("assemblies").EnumerateObject())
      {
        baseline[property.Name] = property.Value.GetDouble();
      }
    }
    catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
    {
      error = $"coverage baseline is not readable: {path}: {exception.Message}";
      return false;
    }

    return true;
  }

  private static void WriteBaseline(string path, Dictionary<string, Coverage> coverage)
  {
    Dictionary<string, double> assemblies = coverage
        .OrderBy(pair => pair.Key, StringComparer.Ordinal)
        .ToDictionary(pair => pair.Key, pair => Math.Round(pair.Value.Percent, 2), StringComparer.Ordinal);
    string json = JsonSerializer.Serialize(new BaselineFile(assemblies), BaselineJson);
    File.WriteAllText(path, json + Environment.NewLine);
  }

  private sealed record Options(string Baseline, IReadOnlyList<string> Reports, bool Update);

  private sealed record BaselineFile(Dictionary<string, double> Assemblies);

  private sealed class Coverage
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
}
