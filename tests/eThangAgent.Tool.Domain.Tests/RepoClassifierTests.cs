using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>Repository classification: a repo is unpacked into the artifacts this harness
///     installs - skill folders and MCP servers - whatever packaging format it arrived in.</summary>
public sealed class RepoClassifierTests
{
  private static string Repo(params (string Path, string Content)[] files)
  {
    string root = TestTempRoot.CreateDirectory("repo-" + Guid.NewGuid().ToString("N")).FullName;
    foreach ((string path, string content) in files)
    {
      string full = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
      _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
      File.WriteAllText(full, content);
    }

    return root;
  }

  private const string SkillMd = "---\nname: demo\ndescription: d\n---\nbody";

  private const string PlaywrightMcpServerJson = /*lang=json,strict*/ """
  {
    "$schema": "https://static.modelcontextprotocol.io/schemas/2025-12-11/server.schema.json",
    "name": "io.github.microsoft/playwright-mcp",
    "version": "0.0.88",
    "packages": [
      { "registryType": "npm", "identifier": "@playwright/mcp", "version": "0.0.88",
        "transport": { "type": "stdio" } }
    ]
  }
  """;

  [Fact]
  public void RootSkillMd_WithPluginMetadata_IsOneSkill_AndAPluginNote()
  {
    string root = Repo(("SKILL.md", SkillMd), ("plugin.json", /*lang=json,strict*/ "{\"name\":\"avoid-ai-writing\",\"version\":\"2.1.0\"}"));
    Result<RepoArtifacts> r = RepoClassifier.Classify(root, null, "avoid-ai-writing");
    Assert.True(r.IsSuccess);
    Assert.Equal(["avoid-ai-writing"], r.Value.Skills.Select(s => s.Name));
    Assert.Empty(r.Value.McpServers);
    Assert.Contains(r.Value.Notes, n => n.Contains("avoid-ai-writing", StringComparison.Ordinal));
  }

  [Fact]
  public void SkillsFolder_IsOneSkill_NoServers()
  {
    string root = Repo(("skills/playwright-cli/SKILL.md", SkillMd));
    Result<RepoArtifacts> r = RepoClassifier.Classify(root, null, "playwright-cli");
    Assert.True(r.IsSuccess);
    Assert.Equal(["playwright-cli"], r.Value.Skills.Select(s => s.Name));
    Assert.Empty(r.Value.McpServers);
  }

  [Fact]
  public void ServerJson_IsOneNpxServer_WithNoSkills()
  {
    string root = Repo(("server.json", PlaywrightMcpServerJson));
    Result<RepoArtifacts> r = RepoClassifier.Classify(root, null, "playwright-mcp");
    Assert.True(r.IsSuccess);
    Assert.Empty(r.Value.Skills);
    RepoMcpServer s = Assert.Single(r.Value.McpServers);
    Assert.Equal("playwright-mcp", s.Name);
    Assert.Equal("npx", s.Command);
    Assert.Equal(["-y", "@playwright/mcp@0.0.88"], s.Args);
    Assert.Equal("0.0.88", s.PinnedVersion);
    Assert.Null(s.Problem);
  }

  [Fact]
  public void ServerJson_Wins_Over_McpJson_In_The_Same_Repo()
  {
    string root = Repo(
        ("server.json", PlaywrightMcpServerJson),
        ("mcp.json", /*lang=json,strict*/ "{\"mcpServers\":{\"other\":{\"command\":\"node\",\"args\":[\"x\"]}}}"),
        ("skills/troubleshooting/SKILL.md", SkillMd));
    Result<RepoArtifacts> r = RepoClassifier.Classify(root, null, "chrome-devtools-mcp");
    Assert.True(r.IsSuccess);
    Assert.Equal(["troubleshooting"], r.Value.Skills.Select(s => s.Name));
    RepoMcpServer s = Assert.Single(r.Value.McpServers);
    Assert.Equal("playwright-mcp", s.Name);
  }

  [Fact]
  public void McpJson_WithAPluginVariable_IsReportedUnresolvable()
  {
    string root = Repo(("mcp.json",
                             /*lang=json,strict*/
                             "{\"mcpServers\":{\"chrome-devtools\":{\"type\":\"stdio\",\"command\":\"npx\",\"args\":[\"--prefix\",\"${PLUGIN_DATA}\",\"chrome-devtools-mcp@1.17.0\"]}}}"));
    Result<RepoArtifacts> r = RepoClassifier.Classify(root, null, "chrome-devtools-mcp");
    Assert.True(r.IsSuccess);
    RepoMcpServer s = Assert.Single(r.Value.McpServers);
    Assert.Equal("chrome-devtools", s.Name);
    Assert.NotNull(s.Problem);
    Assert.Contains("PLUGIN_DATA", s.Problem, StringComparison.Ordinal);
  }

  [Fact]
  public void Repo_With_No_Artifacts_FailsInvalidLayout()
  {
    string root = Repo(("README.md", "nothing here"));
    Result<RepoArtifacts> r = RepoClassifier.Classify(root, null, "nothing");
    Assert.False(r.IsSuccess);
    Assert.Equal("InvalidLayout", r.Error.Code);
  }
}
