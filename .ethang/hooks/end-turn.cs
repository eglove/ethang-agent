// The workspace test gate. After a successful settled turn, a diff since the session baseline
// that touches production code (src/**/*.cs, tools/**/*.cs) must carry unit, integration, e2e
// (mock provider + mock database), property and mutation-coverage tests. Missing tiers are
// posted and the gate stops without building. With every tier present the gate runs the changed
// test classes, the changed projects' property tests, and scoped Stryker runs held to the
// project minimum in mutation-baseline.json, and posts the failing output. A passing gate
// records the verified file hashes and advances the base commit. A problem already posted for
// an unchanged change set is not posted again.

using System.Globalization;
using eThangAgent.Roslyn.ACL;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

bool Refused(ShellResult result) =>
    result.ExitCode == -1
    && (result.Stderr.Contains("Error [PlanMode]") || result.Stderr.Contains("Error [HandoffTurn]"));

bool TryGetGitDir(out string gitDir)
{
  gitDir = "";
  ShellResult result = Shell("git", "rev-parse", "--absolute-git-dir");
  if (result.ExitCode != 0)
  {
    return false;
  }
  gitDir = result.Stdout.Trim();
  return gitDir.Length > 0 && Directory.Exists(gitDir);
}

string HeadCommit()
{
  ShellResult result = Shell("git", "rev-parse", "HEAD");
  return result.ExitCode == 0 ? result.Stdout.Trim() : "";
}

void AddNullSeparated(string text, SortedSet<string> paths)
{
  foreach (string part in text.Split('\0'))
  {
    string path = part.Trim().Replace('\\', '/');
    if (path.Length > 0)
    {
      paths.Add(path);
    }
  }
}

List<string> ChangedPaths(string baseCommit)
{
  SortedSet<string> paths = new SortedSet<string>(StringComparer.Ordinal);
  AddNullSeparated(Shell("git", "diff", "--name-only", "-z", baseCommit).Stdout, paths);
  AddNullSeparated(Shell("git", "ls-files", "--others", "--exclude-standard", "-z").Stdout, paths);
  return new List<string>(paths);
}

string WorkspaceFile(string relativePath) =>
    Path.Combine(Workspace, relativePath.Replace('/', Path.DirectorySeparatorChar));

string FileHash(string relativePath)
{
  string fullPath = WorkspaceFile(relativePath);
  if (!File.Exists(fullPath))
  {
    return "deleted";
  }
  using FileStream stream = File.OpenRead(fullPath);
  return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
}

string HashText(string text) =>
    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

bool TryReadState(string path, out string baseCommit, out Dictionary<string, string> verified, out string posted)
{
  baseCommit = "";
  posted = "";
  verified = new Dictionary<string, string>(StringComparer.Ordinal);
  try
  {
    using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
    JsonElement root = document.RootElement;
    if (root.ValueKind != JsonValueKind.Object)
    {
      return false;
    }
    if (!root.TryGetProperty("base", out JsonElement baseElement)
        || baseElement.ValueKind != JsonValueKind.String)
    {
      return false;
    }
    baseCommit = baseElement.GetString();
    if (root.TryGetProperty("posted", out JsonElement postedElement)
        && postedElement.ValueKind == JsonValueKind.String)
    {
      posted = postedElement.GetString();
    }
    if (root.TryGetProperty("verified", out JsonElement verifiedElement)
        && verifiedElement.ValueKind == JsonValueKind.Object)
    {
      foreach (JsonProperty property in verifiedElement.EnumerateObject())
      {
        if (property.Value.ValueKind == JsonValueKind.String)
        {
          verified[property.Name] = property.Value.GetString();
        }
      }
    }
  }
  catch (Exception)
  {
    return false;
  }
  return baseCommit.Length > 0;
}

void WriteState(string path, string baseCommit, Dictionary<string, string> verified, string posted)
{
  using MemoryStream stream = new MemoryStream();
  using (Utf8JsonWriter writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
  {
    writer.WriteStartObject();
    writer.WriteString("base", baseCommit);
    writer.WriteString("posted", posted);
    writer.WriteStartObject("verified");
    foreach (KeyValuePair<string, string> pair in verified.OrderBy(p => p.Key, StringComparer.Ordinal))
    {
      writer.WriteString(pair.Key, pair.Value);
    }
    writer.WriteEndObject();
    writer.WriteEndObject();
  }
  File.WriteAllText(path, Encoding.UTF8.GetString(stream.ToArray()));
}

void ReadStringArray(JsonElement root, string name, List<string> target)
{
  if (root.TryGetProperty(name, out JsonElement array) && array.ValueKind == JsonValueKind.Array)
  {
    foreach (JsonElement item in array.EnumerateArray())
    {
      if (item.ValueKind == JsonValueKind.String)
      {
        string value = item.GetString();
        if (!string.IsNullOrWhiteSpace(value))
        {
          target.Add(value);
        }
      }
    }
  }
}

bool TryReadConfig(string path, out List<string> productionRoots, out string testRoot,
    out List<string> integrationSuffixes, out List<string> integrationProjects, out string error)
{
  productionRoots = new List<string>();
  integrationSuffixes = new List<string>();
  integrationProjects = new List<string>();
  testRoot = "tests";
  error = "";
  if (!File.Exists(path))
  {
    error = ".ethang/hooks/test-gate.json is missing";
    return false;
  }
  try
  {
    using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
    JsonElement root = document.RootElement;
    if (root.ValueKind != JsonValueKind.Object)
    {
      error = ".ethang/hooks/test-gate.json must be a JSON object";
      return false;
    }
    ReadStringArray(root, "productionRoots", productionRoots);
    ReadStringArray(root, "integrationProjectSuffixes", integrationSuffixes);
    ReadStringArray(root, "integrationProjects", integrationProjects);
    if (root.TryGetProperty("testRoot", out JsonElement testRootElement)
        && testRootElement.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(testRootElement.GetString()))
    {
      testRoot = testRootElement.GetString();
    }
    if (productionRoots.Count == 0)
    {
      error = ".ethang/hooks/test-gate.json declares no productionRoots";
      return false;
    }
  }
  catch (Exception ex)
  {
    error = ".ethang/hooks/test-gate.json is not readable: " + ex.Message;
    return false;
  }
  return true;
}

bool IsProduction(string relativePath, List<string> productionRoots)
{
  if (!relativePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
  {
    return false;
  }
  bool underRoot = false;
  foreach (string productionRoot in productionRoots)
  {
    if (relativePath.StartsWith(productionRoot.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase))
    {
      underRoot = true;
      break;
    }
  }
  if (!underRoot)
  {
    return false;
  }
  foreach (string segment in relativePath.Split('/'))
  {
    if (segment.Equals("bin", StringComparison.OrdinalIgnoreCase)
        || segment.Equals("obj", StringComparison.OrdinalIgnoreCase))
    {
      return false;
    }
  }
  return true;
}

bool TryResolveProject(string relativePath, out string projectFile, out string projectName, out string projectDir)
{
  projectFile = "";
  projectName = "";
  projectDir = "";
  string workspaceFull = Path.GetFullPath(Workspace);
  string directory = Path.GetDirectoryName(WorkspaceFile(relativePath));
  while (!string.IsNullOrEmpty(directory))
  {
    string normalized = Path.GetFullPath(directory);
    if (normalized.Equals(workspaceFull, StringComparison.OrdinalIgnoreCase)
        || !normalized.StartsWith(workspaceFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
    {
      return false;
    }
    string[] projects = Directory.GetFiles(normalized, "*.csproj");
    if (projects.Length > 0)
    {
      Array.Sort(projects, StringComparer.Ordinal);
      string chosen = projects[0];
      string directoryName = Path.GetFileName(normalized);
      foreach (string candidate in projects)
      {
        if (string.Equals(Path.GetFileNameWithoutExtension(candidate), directoryName, StringComparison.OrdinalIgnoreCase))
        {
          chosen = candidate;
          break;
        }
      }
      projectFile = Path.GetFullPath(chosen);
      projectName = Path.GetFileNameWithoutExtension(chosen);
      projectDir = Path.GetRelativePath(workspaceFull, normalized).Replace('\\', '/');
      return true;
    }
    directory = Path.GetDirectoryName(normalized);
  }
  return false;
}

bool IsTestSource(string relativePath, string testRoot, out string projectFile, out string projectName,
    out string projectDir)
{
  projectFile = "";
  projectName = "";
  projectDir = "";
  if (!relativePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
  {
    return false;
  }
  if (!relativePath.StartsWith(testRoot.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase))
  {
    return false;
  }
  if (!TryResolveProject(relativePath, out projectFile, out projectName, out projectDir))
  {
    return false;
  }
  return projectName.EndsWith(".Tests", StringComparison.Ordinal);
}

bool HasTestAttribute(string text) =>
    text.Contains("[Fact") || text.Contains("[Theory")
    || text.Contains("[AvaloniaFact") || text.Contains("[AvaloniaTheory");

string Classify(string text, string projectName, List<string> integrationSuffixes,
    List<string> integrationProjects)
{
  bool propertyTrait = Regex.IsMatch(
      text, "\\[Trait\\s*\\(\\s*\"Category\"\\s*,\\s*\"Property\"\\s*\\)\\]");
  bool propertyLibrary = text.Contains("using CsCheck;")
      || text.Contains("using FsCheck;")
      || text.Contains("Prop.ForAll(")
      || text.Contains("QuickCheckThrowOnFailure");
  if (propertyTrait && propertyLibrary)
  {
    return "property";
  }
  bool e2e = text.Contains("E2E.")
      || text.Contains("MockOpenRouterServer")
      || text.Contains("ComposedHostHarness")
      || text.Contains("MockProviderServer");
  if (e2e)
  {
    return "e2e";
  }
  foreach (string suffix in integrationSuffixes)
  {
    if (projectName.EndsWith(suffix, StringComparison.Ordinal))
    {
      return "integration";
    }
  }
  if (integrationProjects.Contains(projectName, StringComparer.Ordinal))
  {
    return "integration";
  }
  return "unit";
}

List<string> ExtractTestClasses(string text)
{
  Match namespaceMatch = Regex.Match(text, "\\bnamespace\\s+([A-Za-z_]\\w*(?:\\.[A-Za-z_]\\w*)*)");
  string namespaceName = namespaceMatch.Success ? namespaceMatch.Groups[1].Value : "";
  List<string> names = new List<string>();
  foreach (Match match in Regex.Matches(text, "\\b(?:class|record(?:\\s+struct)?)\\s+([A-Za-z_]\\w*)"))
  {
    string name = match.Groups[1].Value;
    if (!names.Contains(name))
    {
      names.Add(name);
    }
  }
  List<string> fullNames = new List<string>();
  foreach (string name in names)
  {
    fullNames.Add(namespaceName.Length > 0 ? namespaceName + "." + name : name);
  }
  return fullNames;
}

bool ReferencesProject(string testProjectFile, string productionProjectFile)
{
  try
  {
    XDocument document = XDocument.Load(testProjectFile);
    string directory = Path.GetDirectoryName(testProjectFile);
    foreach (XElement element in document.Descendants("ProjectReference"))
    {
      string include = (string)element.Attribute("Include");
      if (string.IsNullOrWhiteSpace(include))
      {
        continue;
      }
      string resolved = Path.GetFullPath(Path.Combine(directory,
          include.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar)));
      if (string.Equals(resolved, productionProjectFile, StringComparison.OrdinalIgnoreCase))
      {
        return true;
      }
    }
  }
  catch (Exception)
  {
    return false;
  }
  return false;
}

string TierHint(string tier) => tier switch
{
  "unit" => "add a changed test file in a unit test project under tests/<Project>.Tests (not property, e2e or integration).",
  "integration" => "add a changed test file in a *.ACL.Tests, *.Infrastructure.Tests, *.Host.Tests, eThangAgent.Composition.Tests, eThangAgent.Api.Tests or eThangAgent.Cli.Tests project.",
  "e2e" => "add a changed e2e test file using E2E.HostHarness / MockOpenRouterServer (mock provider, temp SQLite via ETHANG_AGENT_DB) or ComposedHostHarness / MockProviderServer (mock provider, temp SQLite via TestAppDatabase).",
  "property" => "add a changed test file carrying [Trait(\"Category\", \"Property\")] that uses CsCheck or FsCheck.",
  _ => "add the missing test."
};

string Signature(string baseCommit, List<string> changed, Dictionary<string, string> hashes)
{
  StringBuilder builder = new StringBuilder();
  builder.Append(baseCommit).Append('\n');
  foreach (string path in changed)
  {
    builder.Append(path).Append(':').Append(hashes[path]).Append('\n');
  }
  return HashText(builder.ToString());
}

string Excerpt(ShellResult result)
{
  string output = (result.Stdout + "\n" + result.Stderr).Trim();
  return output.Length > 1800 ? output.Substring(output.Length - 1800) : output;
}

void PostFailure(string stage, string commandText, ShellResult result, string statePath,
    string baseCommit, Dictionary<string, string> verified, string signature, string posted)
{
  if (posted == signature)
  {
    return;
  }
  StringBuilder message = new StringBuilder();
  message.AppendLine("Test gate failed: " + stage + " did not pass (exit code "
      + result.ExitCode.ToString(CultureInfo.InvariantCulture) + ").");
  message.AppendLine("Command: " + commandText);
  message.AppendLine("Output (last lines):");
  message.Append(Excerpt(result));
  WriteState(statePath, baseCommit, verified, signature);
  Hook.User(message.ToString());
}

string EscapeXml(string text) => text
    .Replace("&", "&amp;")
    .Replace("<", "&lt;")
    .Replace(">", "&gt;")
    .Replace("\"", "&quot;");

ShellResult RunStryker(string productionProjectFile, string testProjectFile, string baseCommit,
    int minimum, out string commandText)
{
  string tempRoot = Temp;
  string tempDir = Path.Combine(tempRoot, "ethang-test-gate-" + Guid.NewGuid().ToString("N"));
  try
  {
    _ = Directory.CreateDirectory(tempDir);
    string solution = Path.Combine(tempDir, "gate.slnx");
    File.WriteAllText(solution,
        "<Solution>\n"
        + "  <Project Path=\"" + EscapeXml(productionProjectFile) + "\" />\n"
        + "  <Project Path=\"" + EscapeXml(testProjectFile) + "\" />\n"
        + "</Solution>\n");
    string config = Path.Combine(Workspace, "stryker-config.json");
    if (!File.Exists(config))
    {
      config = Path.Combine(tempDir, "stryker-config.json");
      File.WriteAllText(config,
          "{\"stryker-config\":{\"since\":{\"ignore-changes-in\":"
          + "[\"**/*.csproj\",\"**/*.props\",\"**/*.targets\",\"**/*.json\"]}}}");
    }
    string outputDir = Path.Combine(tempDir, "out");
    int high = Math.Max(80, minimum);
    string minimumText = minimum.ToString(CultureInfo.InvariantCulture);
    List<string> args = new List<string>
    {
      "stryker",
      "--project", Path.GetFileName(productionProjectFile),
      "-tp", testProjectFile,
      "--solution", solution,
      "-t", "mtp",
      "-r", "ClearText",
      "-O", outputDir,
      "--skip-version-check",
      "--break-on-initial-test-failure",
      "-f", config,
      "--since:" + baseCommit,
      "--break-at", minimumText,
      "--threshold-low", minimumText,
      "--threshold-high", high.ToString(CultureInfo.InvariantCulture)
    };
    commandText = "dotnet " + string.Join(" ", args);
    string variable = "ETHANG_EXCLUDED_TEST_CATEGORIES";
    string previous = Environment.GetEnvironmentVariable(variable);
    string desired = "Process";
    if (!string.IsNullOrWhiteSpace(previous))
    {
      List<string> categories = previous.Split(',')
          .Select(part => part.Trim())
          .Where(part => part.Length > 0)
          .ToList();
      if (!categories.Contains("Process", StringComparer.Ordinal))
      {
        categories.Add("Process");
      }
      desired = string.Join(",", categories);
    }
    Environment.SetEnvironmentVariable(variable, desired);
    try
    {
      return Shell("dotnet", args.ToArray());
    }
    finally
    {
      Environment.SetEnvironmentVariable(variable, previous);
    }
  }
  finally
  {
    try
    {
      Directory.Delete(tempDir, true);
    }
    catch (Exception)
    {
    }
  }
}

void Run()
{
  if (Hook.Turn.Outcome != "success")
  {
    return;
  }
  if (!TryGetGitDir(out string gitDir))
  {
    return;
  }
  string statePath = Path.Combine(gitDir, "ethang-test-gate-state.json");
  if (!File.Exists(statePath))
  {
    return;
  }
  if (!TryReadState(statePath, out string baseCommit, out Dictionary<string, string> verified, out string posted))
  {
    return;
  }
  string configPath = WorkspaceFile(".ethang/hooks/test-gate.json");
  if (!TryReadConfig(configPath, out List<string> productionRoots, out string testRoot,
      out List<string> integrationSuffixes, out List<string> integrationProjects, out string configError))
  {
    string configSignature = HashText("config:" + configError);
    if (posted != configSignature)
    {
      WriteState(statePath, baseCommit, verified, configSignature);
      Hook.User("Test gate cannot run: " + configError);
    }
    return;
  }

  List<string> changed = ChangedPaths(baseCommit);
  if (changed.Count == 0)
  {
    if (posted.Length > 0)
    {
      WriteState(statePath, baseCommit, verified, "");
    }
    return;
  }
  Dictionary<string, string> hashes = new Dictionary<string, string>(StringComparer.Ordinal);
  foreach (string path in changed)
  {
    hashes[path] = FileHash(path);
  }
  List<string> pendingProduction = new List<string>();
  foreach (string path in changed)
  {
    if (IsProduction(path, productionRoots)
        && (!verified.TryGetValue(path, out string prior) || prior != hashes[path]))
    {
      pendingProduction.Add(path);
    }
  }
  if (pendingProduction.Count == 0)
  {
    if (posted.Length > 0)
    {
      WriteState(statePath, baseCommit, verified, "");
    }
    return;
  }

  List<string> productionPaths = new List<string>();
  Dictionary<string, string> productionProjectFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
  foreach (string path in changed)
  {
    if (!IsProduction(path, productionRoots))
    {
      continue;
    }
    productionPaths.Add(path);
    if (TryResolveProject(path, out string projectFile, out string projectName, out string unusedDir))
    {
      if (!productionProjectFiles.ContainsKey(projectName))
      {
        productionProjectFiles[projectName] = projectFile;
      }
    }
    else
    {
      string[] parts = path.Split('/');
      string fallbackName = parts.Length > 2 ? parts[1] : path;
      if (!productionProjectFiles.ContainsKey(fallbackName))
      {
        productionProjectFiles[fallbackName] = Path.Combine(Workspace, parts[0], fallbackName, fallbackName + ".csproj");
      }
    }
  }
  List<string> productionNames = productionProjectFiles.Keys.OrderBy(name => name, StringComparer.Ordinal).ToList();

  Dictionary<string, string> changedTestProjectFiles = new Dictionary<string, string>(StringComparer.Ordinal);
  Dictionary<string, string> changedTestProjectNames = new Dictionary<string, string>(StringComparer.Ordinal);
  List<string> presentTiers = new List<string>();
  Dictionary<string, List<string>> classFilters = new Dictionary<string, List<string>>(StringComparer.Ordinal);
  HashSet<string> fullRunProjects = new HashSet<string>(StringComparer.Ordinal);
  HashSet<string> propertyProjects = new HashSet<string>(StringComparer.Ordinal);
  string testPrefix = testRoot.TrimEnd('/') + "/";
  foreach (string path in changed)
  {
    if (path.StartsWith(testPrefix, StringComparison.OrdinalIgnoreCase)
        && path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
        && Path.GetFileNameWithoutExtension(path).EndsWith(".Tests", StringComparison.Ordinal))
    {
      string full = Path.GetFullPath(WorkspaceFile(path));
      if (File.Exists(full))
      {
        string dir = Path.GetRelativePath(Path.GetFullPath(Workspace), Path.GetDirectoryName(full)).Replace('\\', '/');
        changedTestProjectFiles[dir] = full;
        changedTestProjectNames[dir] = Path.GetFileNameWithoutExtension(full);
      }
      continue;
    }
    if (!IsTestSource(path, testRoot, out string projectFile, out string projectName, out string projectDir))
    {
      continue;
    }
    if (!changedTestProjectFiles.ContainsKey(projectDir))
    {
      changedTestProjectFiles[projectDir] = projectFile;
      changedTestProjectNames[projectDir] = projectName;
    }
    string fullPath = WorkspaceFile(path);
    if (!File.Exists(fullPath))
    {
      continue;
    }
    string text = File.ReadAllText(fullPath);
    if (!HasTestAttribute(text))
    {
      continue;
    }
    string tier = Classify(text, projectName, integrationSuffixes, integrationProjects);
    if (!presentTiers.Contains(tier))
    {
      presentTiers.Add(tier);
    }
    if (tier == "property")
    {
      _ = propertyProjects.Add(projectDir);
      continue;
    }
    List<string> classes = ExtractTestClasses(text);
    if (classes.Count == 0)
    {
      _ = fullRunProjects.Add(projectDir);
    }
    else
    {
      if (!classFilters.TryGetValue(projectDir, out List<string> filters))
      {
        filters = new List<string>();
        classFilters[projectDir] = filters;
      }
      foreach (string className in classes)
      {
        if (!filters.Contains(className))
        {
          filters.Add(className);
        }
      }
    }
  }

  string[] requiredTiers = { "unit", "integration", "e2e", "property" };
  List<string> missingTiers = new List<string>();
  foreach (string tier in requiredTiers)
  {
    if (!presentTiers.Contains(tier))
    {
      missingTiers.Add(tier);
    }
  }

  Dictionary<string, int> baseline = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
  string baselineError = "";
  string baselinePath = Path.Combine(Workspace, "mutation-baseline.json");
  if (!File.Exists(baselinePath))
  {
    baselineError = "mutation-baseline.json is missing";
  }
  else
  {
    try
    {
      using JsonDocument document = JsonDocument.Parse(File.ReadAllText(baselinePath));
      if (document.RootElement.TryGetProperty("projects", out JsonElement projects)
          && projects.ValueKind == JsonValueKind.Object)
      {
        foreach (JsonProperty property in projects.EnumerateObject())
        {
          if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out int minimum))
          {
            baseline[property.Name] = minimum;
          }
        }
      }
      else
      {
        baselineError = "mutation-baseline.json has no projects object";
      }
    }
    catch (Exception ex)
    {
      baselineError = "mutation-baseline.json is not readable: " + ex.Message;
    }
  }

  List<string> mutationGaps = new List<string>();
  if (baselineError.Length > 0)
  {
    mutationGaps.Add("mutation coverage baseline: " + baselineError);
  }
  List<string> sortedTestProjectDirs = changedTestProjectFiles.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList();
  foreach (string productionName in productionNames)
  {
    string productionProjectFile = productionProjectFiles[productionName];
    bool referenced = false;
    foreach (string testProjectDir in sortedTestProjectDirs)
    {
      if (ReferencesProject(changedTestProjectFiles[testProjectDir], productionProjectFile))
      {
        referenced = true;
        break;
      }
    }
    if (!referenced)
    {
      mutationGaps.Add("production project " + productionName
          + " is not referenced by any changed test project (add tests in a test project that references it)");
    }
    if (baselineError.Length == 0 && !baseline.ContainsKey(productionName))
    {
      mutationGaps.Add("mutation-baseline.json has no minimum for " + productionName);
    }
  }

  string signature = Signature(baseCommit, changed, hashes);
  if (posted == signature)
  {
    return;
  }
  if (missingTiers.Count > 0 || mutationGaps.Count > 0)
  {
    if (posted == signature)
    {
      return;
    }
    StringBuilder message = new StringBuilder();
    message.AppendLine("Test gate: production code changed without the required five-tier coverage "
        + "(unit, integration, e2e with a mock provider and mock database, property, mutation coverage).");
    message.AppendLine("Changed production files: " + string.Join(", ", productionPaths));
    message.AppendLine("Changed production projects: " + string.Join(", ", productionNames));
    if (missingTiers.Count > 0)
    {
      message.AppendLine("Missing test tiers:");
      foreach (string tier in missingTiers)
      {
        message.AppendLine("- " + tier + ": " + TierHint(tier));
      }
    }
    if (mutationGaps.Count > 0)
    {
      message.AppendLine("Mutation coverage gaps:");
      foreach (string gap in mutationGaps)
      {
        message.AppendLine("- " + gap);
      }
    }
    message.Append("Add the missing tests; the gate runs again when the next turn settles.");
    WriteState(statePath, baseCommit, verified, signature);
    Hook.User(message.ToString());
    return;
  }

  string simulate = Environment.GetEnvironmentVariable("ETHANG_TEST_GATE_SIMULATE");
  if (simulate == "fail")
  {
    PostFailure("the targeted tests and mutation runs (simulated with ETHANG_TEST_GATE_SIMULATE=fail)",
        "ETHANG_TEST_GATE_SIMULATE=fail",
        new ShellResult(1, "simulated failure of the test gate: tests and mutation run not executed", ""),
        statePath, baseCommit, verified, signature, posted);
    return;
  }
  if (simulate != "pass")
  {
    SortedSet<string> sliceProjects = new SortedSet<string>(StringComparer.Ordinal);
    foreach (string projectDir in classFilters.Keys)
    {
      _ = sliceProjects.Add(projectDir);
    }
    foreach (string projectDir in fullRunProjects)
    {
      _ = sliceProjects.Add(projectDir);
    }
    foreach (string projectDir in propertyProjects)
    {
      _ = sliceProjects.Add(projectDir);
    }
    foreach (string projectDir in sliceProjects)
    {
      bool fullRun = fullRunProjects.Contains(projectDir);
      bool hasClasses = classFilters.TryGetValue(projectDir, out List<string> filters) && filters.Count > 0;
      if (fullRun || hasClasses)
      {
        List<string> args = new List<string>
        {
          "test", "--project", projectDir, "-c", "Release", "--retry-failed-tests", "2"
        };
        if (!fullRun)
        {
          foreach (string className in filters.OrderBy(name => name, StringComparer.Ordinal))
          {
            args.Add("--filter-class");
            args.Add(className);
          }
        }
        args.Add("--output");
        args.Add("Minimal");
        ShellResult result = Shell("dotnet", args.ToArray());
        if (Refused(result))
        {
          return;
        }
        if (result.ExitCode != 0)
        {
          PostFailure("targeted tests in " + projectDir, "dotnet " + string.Join(" ", args), result,
              statePath, baseCommit, verified, signature, posted);
          return;
        }
      }
      if (propertyProjects.Contains(projectDir))
      {
        string[] args =
        {
          "test", "--project", projectDir, "-c", "Release", "--retry-failed-tests", "2",
          "--filter-trait", "Category=Property", "--output", "Minimal"
        };
        ShellResult result = Shell("dotnet", args);
        if (Refused(result))
        {
          return;
        }
        if (result.ExitCode != 0)
        {
          PostFailure("property tests in " + projectDir, "dotnet " + string.Join(" ", args), result,
              statePath, baseCommit, verified, signature, posted);
          return;
        }
      }
    }

    foreach (string productionName in productionNames)
    {
      string productionProjectFile = productionProjectFiles[productionName];
      string chosenTestProject = "";
      foreach (string testProjectDir in sortedTestProjectDirs)
      {
        if (!ReferencesProject(changedTestProjectFiles[testProjectDir], productionProjectFile))
        {
          continue;
        }
        if (chosenTestProject.Length == 0)
        {
          chosenTestProject = changedTestProjectFiles[testProjectDir];
        }
        if (changedTestProjectNames[testProjectDir] == productionName + ".Tests")
        {
          chosenTestProject = changedTestProjectFiles[testProjectDir];
          break;
        }
      }
      if (chosenTestProject.Length == 0)
      {
        PostFailure("mutation coverage for " + productionName + " (no changed test project references it)",
            "", new ShellResult(1, "no changed test project references " + productionName, ""),
            statePath, baseCommit, verified, signature, posted);
        return;
      }
      int minimum = baseline[productionName];
      ShellResult result = RunStryker(productionProjectFile, chosenTestProject, baseCommit, minimum,
          out string strykerCommand);
      if (Refused(result))
      {
        return;
      }
      if (result.ExitCode != 0)
      {
        PostFailure("mutation coverage for " + productionName + " (minimum "
            + minimum.ToString(CultureInfo.InvariantCulture) + ")", strykerCommand, result,
            statePath, baseCommit, verified, signature, posted);
        return;
      }
    }
  }

  string head = HeadCommit();
  WriteState(statePath, head.Length > 0 ? head : baseCommit,
      new Dictionary<string, string>(hashes, StringComparer.Ordinal), "");
}

Run();
