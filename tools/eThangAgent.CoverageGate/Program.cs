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
      "usage: eThangAgent.CoverageGate (--baseline <file> | --property-baseline <file>) --report <cobertura.xml> [--report <file>] [--update] [--ratchet]\n"
      + "       eThangAgent.CoverageGate --property-baseline <file> --report <cobertura.xml> [--measurement <file>] [--source-root <dir>]\n"
      + "       eThangAgent.CoverageGate --property-baseline <file> --measured <file> [--previous <dir>] --ratchet";

  private const double MinimumForNewAssembly = 80.0;
  private const double Tolerance = 5.0;
  private const double LineTolerance = 5.0;
  private const string Header = "assembly                                       covered   valid    now%   base%   delta";
  private const string Clean = "coverage gate: no regression";
  private const string Written = "baseline written";

  private static readonly JsonSerializerOptions BaselineJson = new()
  {
    WriteIndented = true,
    NewLine = "\n",
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
  };

  private static int Main(string[] args)
  {
    if (!TryParse(args, out Options options))
    {
      Console.Error.WriteLine(Usage);
      return 2;
    }

    if (options.PropertyBaseline.Length > 0)
    {
      return RunPropertyGate(options);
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
    if (regressions.Count > 0)
    {
      foreach (string regression in regressions)
      {
        Console.Error.WriteLine($"coverage regression: {regression}");
      }

      return 1;
    }

    if (options.Ratchet)
    {
      return ApplyRatchet(options.Baseline, coverage, baseline);
    }

    Write(Clean);
    return 0;
  }

  private static int RunPropertyGate(Options options)
  {
    if (!PropertyCoverageGate.TryReadBaseline(options.PropertyBaseline, out PropertyBaseline baseline, out string baselineError))
    {
      Console.Error.WriteLine(baselineError);
      return 1;
    }

    if (options.Measured.Length > 0)
    {
      return RunPropertyRatchet(options, baseline);
    }

    if (!TryMeasurePropertyReport(options, out FileCoverage measured, out string measureError))
    {
      Console.Error.WriteLine(measureError);
      return 1;
    }

    if (options.Update)
    {
      PropertyBaseline updated = PropertyCoverageGate.Update(measured);
      PropertyCoverageGate.WriteBaseline(options.PropertyBaseline, updated);
      Console.WriteLine($"{Written}: {options.PropertyBaseline} ({Format(updated.Total)}%)");
      return 0;
    }

    if (options.Measurement.Length > 0)
    {
      PropertyCoverageGate.WriteMeasurement(options.Measurement, measured);
    }

    PropertyCoverageGate.WriteHeader();
    PropertyCoverageGate.PrintRow(measured, baseline);
    List<string> regressions = PropertyCoverageGate.Regressions(measured, baseline);
    if (regressions.Count > 0)
    {
      foreach (string regression in regressions)
      {
        Console.Error.WriteLine($"property coverage regression: {regression}");
      }

      return 1;
    }

    Write(Clean);
    return 0;
  }

  /// <summary>Measures the property report over the production assemblies the source tree builds:
  ///     the report must name every one of them, so no assembly leaves the denominator.</summary>
  private static bool TryMeasurePropertyReport(Options options, out FileCoverage measured, out string error)
  {
    measured = new FileCoverage();
    string sourceRoot = options.SourceRoot.Length > 0 ? options.SourceRoot : Directory.GetCurrentDirectory();
    if (!ProductionAssemblies.TryList(sourceRoot, out IReadOnlyList<ProductionAssembly> production, out error))
    {
      return false;
    }

    HashSet<string> expected = [.. production.Select(assembly => assembly.Name)];
    return PropertyCoverageGate.TryReadCoverage(options.Reports, expected, out Dictionary<string, FileCoverage> coverage, out error)
        && PropertyCoverageGate.TryMeasure(coverage, [.. expected], out measured, out error);
  }

  /// <summary>Raises the property baseline to the lower of this run's measurement and the
  ///     previous run's, leaving it untouched when the previous run left no measurement.</summary>
  private static int RunPropertyRatchet(Options options, PropertyBaseline baseline)
  {
    if (!PropertyCoverageGate.TryReadMeasurement(options.Measured, out FileCoverage measured, out string measuredError))
    {
      Console.Error.WriteLine(measuredError);
      return 1;
    }

    if (!PropertyCoverageGate.TryReadPreviousMeasurement(options.Previous, out FileCoverage? previous, out string previousError))
    {
      Console.Error.WriteLine(previousError);
      return 1;
    }

    if (previous is null)
    {
      Write("property coverage ratchet: no previous measurement; baseline unchanged");
      return 0;
    }

    PropertyCoverageGate.WriteHeader();
    PropertyCoverageGate.PrintRow(measured, baseline);
    PropertyBaseline raised = PropertyCoverageGate.Ratchet(measured, previous, baseline, out bool changed);
    if (!changed)
    {
      Write(Clean);
      return 0;
    }

    PropertyCoverageGate.WriteBaseline(options.PropertyBaseline, raised);
    Console.WriteLine($"{Written}: {options.PropertyBaseline} ({Format(raised.Total)}%)");
    return 0;
  }

  /// <summary>Raises each assembly's baseline to the measured value when the measurement is
  ///     higher, leaving assemblies the report does not name as they are. Writes nothing when
  ///     no baseline rises.</summary>
  private static int ApplyRatchet(
      string path,
      Dictionary<string, Coverage> coverage,
      Dictionary<string, double> baseline)
  {
    Dictionary<string, double> raised = new(baseline, StringComparer.Ordinal);
    bool changed = false;
    foreach (KeyValuePair<string, Coverage> entry in coverage)
    {
      double now = Math.Round(entry.Value.Percent, 2);
      if (!raised.TryGetValue(entry.Key, out double was) || IsImprovement(was, now, entry.Value.Valid))
      {
        raised[entry.Key] = now;
        changed = true;
      }
    }

    if (!changed)
    {
      Write(Clean);
      return 0;
    }

    WriteBaseline(path, raised);
    Console.WriteLine($"{Written}: {path} ({raised.Count} assemblies)");
    return 0;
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
      string note = Note(entry.Key, now, entry.Value.Valid, baseline);
      Console.WriteLine(
          $"{entry.Key,-46} {entry.Value.Covered,8} {entry.Value.Valid,7} {now,7:F2} {was,7} {delta,7}{note}");
    }

    foreach (string missing in baseline.Keys.Where(name => !coverage.ContainsKey(name)).OrderBy(name => name, StringComparer.Ordinal))
    {
      Console.WriteLine($"{missing,-46} {"-",8} {"-",7} {"-",7} {baseline[missing],7:F2} {"-",7}  not in the report");
    }
  }

  private static void Write(string text) => Console.WriteLine(text);

  private static string Note(string assembly, double now, int valid, Dictionary<string, double> baseline)
  {
    string note = string.Empty;
    if (!baseline.TryGetValue(assembly, out double was))
    {
      note = now < MinimumForNewAssembly ? "  BELOW MINIMUM" : "  new";
    }
    else if (IsRegression(was, now, valid))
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
        if (IsRegression(was, now, entry.Value.Valid))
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

  /// <summary>A drop counts as a regression only when it is both more than
  ///     <see cref="Tolerance"/> percentage points and more than <see cref="LineTolerance"/>
  ///     covered lines: a small assembly moves several points on a line or two of
  ///     instrumentation noise.</summary>
  private static bool IsRegression(double was, double now, int valid) =>
      was - now > Tolerance && (was - now) / 100.0 * valid > LineTolerance;

  /// <summary>An improvement raises the baseline only when it clears the same two bounds.</summary>
  private static bool IsImprovement(double was, double now, int valid) =>
      now - was > Tolerance && (now - was) / 100.0 * valid > LineTolerance;

  private static bool TryParse(string[] args, out Options options)
  {
    options = new Options(string.Empty, string.Empty, [], false, false, string.Empty, string.Empty, string.Empty, string.Empty);
    Parsed parsed = new();
    int index = 0;
    while (index < args.Length)
    {
      if (!TryTake(args, ref index, parsed))
      {
        return false;
      }
    }

    if (!IsValid(parsed))
    {
      return false;
    }

    options = new Options(
        parsed.Baseline,
        parsed.PropertyBaseline,
        parsed.Reports,
        parsed.Update,
        parsed.Ratchet,
        parsed.Measurement,
        parsed.Measured,
        parsed.Previous,
        parsed.SourceRoot);
    return true;
  }

  private static bool IsValid(Parsed parsed)
  {
    bool property = parsed.PropertyBaseline.Length > 0;
    bool assembly = parsed.Baseline.Length > 0;
    return property != assembly
        && (property ? IsValidPropertyMode(parsed) : IsValidAssemblyMode(parsed));
  }

  private static bool IsValidAssemblyMode(Parsed parsed) =>
      parsed.Measurement.Length == 0
      && parsed.Measured.Length == 0
      && parsed.Previous.Length == 0
      && (parsed.Update || parsed.Reports.Count > 0);

  private static bool IsValidPropertyMode(Parsed parsed)
  {
    bool gate = parsed.Reports.Count > 0;
    bool ratchet = parsed.Measured.Length > 0;
    return gate != ratchet
        && (!parsed.Update || gate)
        && (parsed.Measurement.Length == 0 || gate)
        && (parsed.SourceRoot.Length == 0 || gate)
        && parsed.Ratchet == ratchet
        && (parsed.Previous.Length == 0 || ratchet);
  }

  private static bool TryTake(string[] args, ref int index, Parsed parsed)
  {
    string argument = args[index];
    bool hasValue = index + 1 < args.Length;
    switch (argument)
    {
      case "--baseline" when hasValue:
        parsed.Baseline = args[index + 1];
        index += 2;
        return true;
      case "--property-baseline" when hasValue:
        parsed.PropertyBaseline = args[index + 1];
        index += 2;
        return true;
      case "--report" when hasValue:
        parsed.Reports.Add(args[index + 1]);
        index += 2;
        return true;
      case "--update":
        parsed.Update = true;
        index++;
        return true;
      case "--ratchet":
        parsed.Ratchet = true;
        index++;
        return true;
      case "--measurement" when hasValue:
        parsed.Measurement = args[index + 1];
        index += 2;
        return true;
      case "--measured" when hasValue:
        parsed.Measured = args[index + 1];
        index += 2;
        return true;
      case "--previous" when hasValue:
        parsed.Previous = args[index + 1];
        index += 2;
        return true;
      case "--source-root" when hasValue:
        parsed.SourceRoot = args[index + 1];
        index += 2;
        return true;
      default:
        return false;
    }
  }

  private sealed class Parsed
  {
    public string Baseline { get; set; } = string.Empty;

    public string PropertyBaseline { get; set; } = string.Empty;

    public List<string> Reports { get; } = [];

    public bool Update { get; set; }

    public bool Ratchet { get; set; }

    public string Measurement { get; set; } = string.Empty;

    public string Measured { get; set; } = string.Empty;

    public string Previous { get; set; } = string.Empty;

    public string SourceRoot { get; set; } = string.Empty;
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
      => WriteBaseline(
          path,
          coverage
              .OrderBy(pair => pair.Key, StringComparer.Ordinal)
              .ToDictionary(pair => pair.Key, pair => Math.Round(pair.Value.Percent, 2), StringComparer.Ordinal));

  private static void WriteBaseline(string path, Dictionary<string, double> assemblies)
  {
    string json = JsonSerializer.Serialize(new BaselineFile(assemblies), BaselineJson);
    File.WriteAllText(path, json + "\n");
  }

  private sealed record Options(
      string Baseline,
      string PropertyBaseline,
      IReadOnlyList<string> Reports,
      bool Update,
      bool Ratchet,
      string Measurement,
      string Measured,
      string Previous,
      string SourceRoot);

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
