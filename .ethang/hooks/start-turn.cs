// Snapshots the test gate's session baseline in <git-dir>/ethang-test-gate-state.json: the base
// commit and the SHA-256 of every path already changed when the state was created. An existing
// baseline whose commit is an ancestor of HEAD is kept.

using eThangAgent.Roslyn.ACL;
using System.Security.Cryptography;
using System.Text.Json;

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

bool TryReadBase(string path, out string baseCommit)
{
  baseCommit = "";
  try
  {
    using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
    JsonElement root = document.RootElement;
    if (root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty("base", out JsonElement element)
        && element.ValueKind == JsonValueKind.String)
    {
      baseCommit = element.GetString();
    }
  }
  catch (Exception)
  {
  }
  return baseCommit.Length > 0;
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

string FileHash(string relativePath)
{
  string fullPath = Path.Combine(Workspace, relativePath.Replace('/', Path.DirectorySeparatorChar));
  if (!File.Exists(fullPath))
  {
    return "deleted";
  }
  using FileStream stream = File.OpenRead(fullPath);
  return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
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

void Run()
{
  if (!TryGetGitDir(out string gitDir))
  {
    return;
  }

  string head = HeadCommit();
  if (head.Length == 0)
  {
    return;
  }

  string statePath = Path.Combine(gitDir, "ethang-test-gate-state.json");
  if (File.Exists(statePath) && TryReadBase(statePath, out string existingBase))
  {
    ShellResult ancestor = Shell("git", "merge-base", "--is-ancestor", existingBase, "HEAD");
    if (Refused(ancestor) || ancestor.ExitCode == 0)
    {
      return;
    }
  }

  List<string> changed = ChangedPaths(head);
  Dictionary<string, string> verified = new Dictionary<string, string>(StringComparer.Ordinal);
  foreach (string path in changed)
  {
    verified[path] = FileHash(path);
  }
  WriteState(statePath, head, verified, "");
}

Run();
