using System.Xml.Linq;

namespace eThangAgent.MutationGate;

/// <summary>One production project the mutation job mutates and the test project directory
///     Stryker runs from.</summary>
internal sealed record MutationTarget(string Project, string TestDirectory);

/// <summary>Discovers the mutation matrix from the repository: every project under src/ that a
///     test project under tests/ references is a target, paired with its same-named test project
///     when one exists and the first referencing test project otherwise. A change list narrows
///     the matrix to the targets the change touches; a change to a shared build input or an
///     unpaired project selects every target.</summary>
internal static class MutationPlan
{
  private static readonly string[] SharedBuildInputs =
  [
    "Directory.Build.props",
    "Directory.Build.targets",
    "Directory.Packages.props",
    "global.json",
    "NuGet.config",
    "nuget.config",
  ];

  private static readonly string[] SharedTestDirectories =
  [
    "tests/eThangAgent.TestSupport",
    "tests/eThangAgent.Tests.Shared",
  ];

  public static bool TryBuild(
      string repositoryRoot,
      IReadOnlyCollection<string>? changedFiles,
      out IReadOnlyList<MutationTarget> targets,
      out IReadOnlyList<string> uncovered,
      out string error)
  {
    targets = [];
    uncovered = [];
    error = string.Empty;
    if (!Directory.Exists(repositoryRoot))
    {
      error = $"repository root not found: {repositoryRoot}";
      return false;
    }

    if (!TryListProjects(repositoryRoot, Path.Combine(repositoryRoot, "src"), out List<string> sources, out error)
        || !TryListProjects(repositoryRoot, Path.Combine(repositoryRoot, "tests"), out List<string> tests, out error))
    {
      return false;
    }

    if (!TryPair(repositoryRoot, sources, tests, out List<Candidate> candidates, out List<string> missing, out error))
    {
      return false;
    }

    IReadOnlyList<Candidate> selected = changedFiles is null
        ? candidates
        : SelectAffected(candidates, changedFiles);
    targets = [.. selected.Select(candidate => candidate.Target)
        .OrderBy(target => target.Project, StringComparer.Ordinal)];
    uncovered = [.. missing.Order(StringComparer.Ordinal)];
    return true;
  }

  private static bool TryPair(
      string repositoryRoot,
      IReadOnlyList<string> sources,
      IReadOnlyList<string> tests,
      out List<Candidate> candidates,
      out List<string> missing,
      out string error)
  {
    candidates = [];
    missing = [];
    error = string.Empty;
    Dictionary<string, List<string>> referrers = [with(StringComparer.OrdinalIgnoreCase)];
    foreach (string source in sources)
    {
      referrers[Canonical(source)] = [];
    }

    foreach (string test in tests.Where(IsTestProject))
    {
      if (!TryReadReferences(test, out List<string> references, out error))
      {
        return false;
      }

      AddReferrers(referrers, references, test);
    }

    foreach (string source in sources)
    {
      string project = Path.GetFileNameWithoutExtension(source);
      List<string> testReferrers = referrers[Canonical(source)];
      if (testReferrers.Count == 0)
      {
        missing.Add(project);
        continue;
      }

      string chosen = PreferredTest(project, testReferrers);
      candidates.Add(new Candidate(
          new MutationTarget(project, RelativeDirectory(repositoryRoot, Path.GetDirectoryName(chosen)!)),
          RelativeDirectory(repositoryRoot, Path.GetDirectoryName(source)!)));
    }

    return true;
  }

  private static bool IsTestProject(string path) =>
      Path.GetFileNameWithoutExtension(path).EndsWith(".Tests", StringComparison.Ordinal);

  private static void AddReferrers(
      Dictionary<string, List<string>> referrers,
      List<string> references,
      string test)
  {
    foreach (string reference in references)
    {
      if (referrers.TryGetValue(reference, out List<string>? list))
      {
        list.Add(test);
      }
    }
  }

  private static string PreferredTest(string project, List<string> tests)
  {
    string preferred = project + ".Tests";
    return tests.FirstOrDefault(path => Path.GetFileNameWithoutExtension(path) == preferred) ?? tests[0];
  }

  private static bool TryListProjects(
      string repositoryRoot,
      string directory,
      out List<string> projects,
      out string error)
  {
    projects = [];
    error = string.Empty;
    if (!Directory.Exists(directory))
    {
      error = $"project directory not found: {directory}";
      return false;
    }

    foreach (string project in Directory.EnumerateFiles(directory, "*.csproj", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal))
    {
      string relative = Path.GetRelativePath(repositoryRoot, project).Replace('\\', '/');
      if (relative.Split('/').Any(segment => segment is "bin" or "obj"))
      {
        continue;
      }

      projects.Add(project);
    }

    return true;
  }

  private static bool TryReadReferences(string projectPath, out List<string> references, out string error)
  {
    references = [];
    error = string.Empty;
    XDocument document;
    try
    {
      document = XDocument.Load(projectPath);
    }
    catch (Exception exception) when (exception is System.Xml.XmlException or IOException or UnauthorizedAccessException)
    {
      error = $"project file is not readable: {projectPath}: {exception.Message}";
      return false;
    }

    string directory = Path.GetDirectoryName(projectPath)!;
    foreach (XElement element in document.Descendants("ProjectReference"))
    {
      string? include = (string?)element.Attribute("Include");
      if (string.IsNullOrWhiteSpace(include))
      {
        error = $"project reference names no project: {projectPath}";
        return false;
      }

      string normalized = include.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
      references.Add(Canonical(Path.GetFullPath(Path.Combine(directory, normalized))));
    }

    return true;
  }

  private static List<Candidate> SelectAffected(
      IReadOnlyList<Candidate> candidates,
      IReadOnlyCollection<string> changedFiles)
  {
    HashSet<string> selected = [with(StringComparer.Ordinal)];
    foreach (string raw in changedFiles)
    {
      string path = raw.Replace('\\', '/').TrimStart('/');
      if (path.Length == 0)
      {
        continue;
      }

      if (SelectsEveryTarget(path))
      {
        return [.. candidates];
      }

      bool matched = AddMatching(candidates, path, selected);
      if (!matched
          && (path.StartsWith("src/", StringComparison.OrdinalIgnoreCase)
              || path.StartsWith("tests/", StringComparison.OrdinalIgnoreCase)))
      {
        return [.. candidates];
      }
    }

    return [.. candidates.Where(candidate => selected.Contains(candidate.Target.Project))];
  }

  private static bool SelectsEveryTarget(string path) =>
      SharedBuildInputs.Contains(path, StringComparer.OrdinalIgnoreCase)
      || SharedTestDirectories.Any(directory => IsUnder(path, directory));

  private static bool AddMatching(
      IReadOnlyList<Candidate> candidates,
      string path,
      HashSet<string> selected)
  {
    Candidate[] matches =
    [
      .. candidates.Where(candidate =>
          IsUnder(path, candidate.SourceDirectory) || IsUnder(path, candidate.Target.TestDirectory)),
    ];
    foreach (Candidate candidate in matches)
    {
      _ = selected.Add(candidate.Target.Project);
    }

    return matches.Length > 0;
  }

  private static bool IsUnder(string path, string directory) =>
      directory.Length > 0
      && (path.Equals(directory, StringComparison.OrdinalIgnoreCase)
          || path.StartsWith(directory + "/", StringComparison.OrdinalIgnoreCase));

  private static string RelativeDirectory(string repositoryRoot, string directory) =>
      Path.GetRelativePath(repositoryRoot, directory).Replace('\\', '/');

  private static string Canonical(string path) =>
      Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

  private sealed record Candidate(MutationTarget Target, string SourceDirectory);
}
