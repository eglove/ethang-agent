using System.Text.Json;
using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;

namespace eThangAgent.ToolDomain;

/// <summary>One MCP server a repository declares, as a launch this harness can run.
///     <para>PROBLEM IS NON-NULL when the descriptor was found but cannot be launched as
///     written - a plugin variable this harness does not define, a transport it cannot
///     speak, a missing command. The server is still reported so the caller can tell the
///     user what the repository wanted.</para></summary>
public sealed record RepoMcpServer(
    string Name,
    string Command,
    IReadOnlyList<string> Args,
    IReadOnlyDictionary<string, string> Env,
    string? PinnedVersion,
    string? Problem);

/// <summary>What a repository carries: skill folders and MCP servers, plus notes the user
///     may want to see (plugin metadata, a manifest that could not be read).</summary>
public sealed record RepoArtifacts(
    IReadOnlyList<StagedSkill> Skills,
    IReadOnlyList<RepoMcpServer> McpServers,
    IReadOnlyList<string> Notes);

/// <summary>Classifies a staged repository into the artifacts this harness installs.
///     <para>A PLUGIN IS A PACKAGING FORMAT, NOT A CAPABILITY: a repository that ships a
///     plugin manifest is unpacked into the skills and MCP servers it bundles, each
///     installed into its own surface. The manifest itself is read for its name and
///     version and reported as a note.</para>
///     <para>MCP DESCRIPTORS: server.json (the official registry descriptor) is preferred
///     because it carries a package identifier and a version; mcp.json is read only when
///     no server.json exists, so one repository never yields the same server twice.</para></summary>
public static class RepoClassifier
{
  private const string ServerJsonFile = "server.json";
  private const string PluginJsonFile = "plugin.json";

  private static readonly string[] McpJsonFiles = ["mcp.json", ".mcp.json"];

  public static Result<RepoArtifacts> Classify(string stagedRoot, string? subSkillFolder, string repoName)
  {
    if (!Directory.Exists(stagedRoot))
    {
      return Result.Failure<RepoArtifacts>(new DomainError("InvalidLayout",
          $"Staged repository root does not exist: {stagedRoot}"));
    }

    Result<IReadOnlyList<StagedSkill>> skills =
        RegistryLayoutNormalizer.NormalizeOptional(stagedRoot, subSkillFolder, repoName);
    if (!skills.IsSuccess)
    {
      return Result.Failure<RepoArtifacts>(skills.Error);
    }

    List<string> notes = [];
    List<RepoMcpServer> servers = [.. ReadServerJson(stagedRoot, notes)];
    if (servers.Count == 0)
    {
      servers.AddRange(ReadMcpJson(stagedRoot, notes));
    }

    NotePlugin(stagedRoot, notes);
    return skills.Value.Count == 0 && servers.Count == 0
        ? Result.Failure<RepoArtifacts>(new DomainError("InvalidLayout",
            "No installable artifacts found: no SKILL.md folder (skills/<name>/SKILL.md or a root SKILL.md) "
            + "and no MCP server descriptor (server.json or mcp.json)."))
        : Result.Success(new RepoArtifacts(skills.Value, servers, notes));
  }

  /// <summary>Reads the MCP registry descriptor: the first npm stdio package it declares
  ///     becomes an npx launch pinned to the version the descriptor names.</summary>
  private static List<RepoMcpServer> ReadServerJson(string stagedRoot, List<string> notes)
  {
    string path = Path.Combine(stagedRoot, ServerJsonFile);
    List<RepoMcpServer> servers = [];
    if (!File.Exists(path))
    {
      return servers;
    }

    if (Parse(path, notes) is not { } root)
    {
      return servers;
    }

    using (root)
    {
      string? descriptorVersion = Text(root.RootElement, "version");
      if (FirstNpmPackage(root.RootElement) is not { } package)
      {
        notes.Add("server.json declares no npm stdio package; nothing to install");
        return servers;
      }

      string identifier = Text(package, "identifier") ?? string.Empty;
      string? version = Text(package, "version") ?? descriptorVersion;
      string name = LastSegment(Text(root.RootElement, "name")) ?? UnscopedName(identifier);
      string spec = version is null ? identifier : identifier + "@" + version;
      servers.Add(new RepoMcpServer(name, "npx", ["-y", spec],
          new Dictionary<string, string>(StringComparer.Ordinal), version, Problem: null));
    }

    return servers;
  }

  /// <summary>The first package entry that is an npm package over stdio, or null.</summary>
  private static JsonElement? FirstNpmPackage(JsonElement descriptor)
  {
    if (!descriptor.TryGetProperty("packages", out JsonElement packages)
        || packages.ValueKind != JsonValueKind.Array)
    {
      return null;
    }

    foreach (JsonElement package in packages.EnumerateArray())
    {
      if (package.ValueKind == JsonValueKind.Object
          && Text(package, "registryType") == "npm"
          && (Text(package, "identifier") ?? string.Empty).Length > 0)
      {
        return package;
      }
    }

    return null;
  }

  /// <summary>Reads an mcpServers manifest: every entry becomes a server, and an entry
  ///     carrying a plugin variable this harness does not define is reported with its
  ///     problem rather than dropped.</summary>
  private static List<RepoMcpServer> ReadMcpJson(string stagedRoot, List<string> notes)
  {
    List<RepoMcpServer> servers = [];
    string? path = McpJsonFiles.Select(f => Path.Combine(stagedRoot, f)).FirstOrDefault(File.Exists);
    if (path is null || Parse(path, notes) is not { } root)
    {
      return servers;
    }

    using (root)
    {
      if (!root.RootElement.TryGetProperty("mcpServers", out JsonElement map)
          || map.ValueKind != JsonValueKind.Object)
      {
        notes.Add(Path.GetFileName(path) + " declares no mcpServers object; nothing to install");
        return servers;
      }

      foreach (JsonProperty server in map.EnumerateObject())
      {
        if (server.Value.ValueKind == JsonValueKind.Object)
        {
          servers.Add(ReadMcpJsonServer(server.Name, server.Value));
        }
      }
    }

    return servers;
  }

  private static RepoMcpServer ReadMcpJsonServer(string name, JsonElement entry)
  {
    string command = Text(entry, "command") ?? string.Empty;
    List<string> args = [.. Strings(entry, "args")];
    Dictionary<string, string> env = StringMap(entry, "env");
    string? variable = args.FirstOrDefault(a => a.Contains("${", StringComparison.Ordinal));
    string? problem = null;
    if (command.Length == 0)
    {
      problem = "the manifest declares no launch command";
    }
    else if (variable is not null)
    {
      problem = $"the launch argument '{variable}' carries a plugin variable this harness does not define";
    }
    return new RepoMcpServer(name, command, args, env, PinnedVersion: null, problem);
  }

  /// <summary>Reads the plugin manifest for its name and version: a note, never an
  ///     artifact - the plugin's skills and servers are installed on their own terms.</summary>
  private static void NotePlugin(string stagedRoot, List<string> notes)
  {
    string path = Path.Combine(stagedRoot, PluginJsonFile);
    if (!File.Exists(path) || Parse(path, notes) is not { } root)
    {
      return;
    }

    using (root)
    {
      string name = Text(root.RootElement, "name") ?? "unnamed";
      string? version = Text(root.RootElement, "version");
      notes.Add($"plugin metadata: {name}" + (version is null ? string.Empty : " " + version));
    }
  }

  private static JsonDocument? Parse(string path, List<string> notes)
  {
    try
    {
      return JsonDocument.Parse(File.ReadAllText(path));
    }
    catch (JsonException ex)
    {
      notes.Add(Path.GetFileName(path) + " is not valid JSON: " + ex.Message);
      return null;
    }
  }

  private static string? Text(JsonElement element, string property) =>
      element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
          ? value.GetString()
          : null;

  private static IEnumerable<string> Strings(JsonElement element, string property)
  {
    if (!element.TryGetProperty(property, out JsonElement array) || array.ValueKind != JsonValueKind.Array)
    {
      yield break;
    }

    foreach (JsonElement item in array.EnumerateArray())
    {
      if (item.ValueKind == JsonValueKind.String)
      {
        yield return item.GetString()!;
      }
    }
  }

  private static Dictionary<string, string> StringMap(JsonElement element, string property)
  {
    Dictionary<string, string> map = [];
    if (!element.TryGetProperty(property, out JsonElement obj) || obj.ValueKind != JsonValueKind.Object)
    {
      return map;
    }

    foreach (JsonProperty entry in obj.EnumerateObject())
    {
      if (entry.Value.ValueKind == JsonValueKind.String)
      {
        map[entry.Name] = entry.Value.GetString()!;
      }
    }

    return map;
  }

  /// <summary>The last segment of a descriptor identity: 'io.github.microsoft/playwright-mcp'
  ///     is the server 'playwright-mcp'.</summary>
  private static string? LastSegment(string? identity) =>
      identity is null ? null : UnscopedName(identity);

  /// <summary>The package name without its scope: '@playwright/mcp' is 'mcp'.</summary>
  private static string UnscopedName(string identifier)
  {
    int slash = identifier.LastIndexOf('/', StringComparison.Ordinal);
    return slash < 0 ? identifier : identifier[(slash + 1)..];
  }
}
