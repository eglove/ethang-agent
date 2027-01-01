using System.Text.RegularExpressions;
using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Composition.Tests;

/// <summary>The exec-guide skill carries the long-form contract the always-on prompt no longer
///     pays for. Every assertion that used to guard the prompt text now guards the skill body,
///     so moving detail out of the prompt cannot quietly drop it. The skill must also stay
///     discoverable: the listing advertises it by name and description, and the compact contract
///     points at skill_view(\"exec-guide\").</summary>
public partial class ExecGuideSkillTests
{
  private static readonly string Guide = LoadGuide();

  private static string LoadGuide()
  {
    Result<SkillDefinition> result = new EmbeddedSkillCatalog()
        .GetAsync("exec-guide").GetAwaiter().GetResult();
    Assert.True(result.IsSuccess, "the embedded exec-guide skill is missing from the catalog");
    return result.Value.Body;
  }

  [Fact]
  public void Guide_IsSubstantial_AndTeachesSearchDiscovery()
  {
    Assert.True(Guide.Length >= 500);
    Assert.Contains("Tools.Search(", Guide, StringComparison.Ordinal);
    Assert.Contains("Tools.Describe(", Guide, StringComparison.Ordinal);
    Assert.Contains("Tools.List()", Guide, StringComparison.Ordinal);
    Assert.Contains("## Tasks and their actions", Guide, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_TeachesTheMarkdownTemplate_ForTheExecCall()
  {
    Assert.Contains("Write the call arguments as a markdown template", Guide, StringComparison.Ordinal);
    Assert.Contains("no JSON escaping", Guide, StringComparison.Ordinal);
    Assert.Contains("```csharp", Guide, StringComparison.Ordinal);
    Assert.Contains("title: <short imperative label", Guide, StringComparison.Ordinal);
    Assert.Contains("timeoutSeconds: <whole seconds, 1..3600>", Guide, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_DocumentsWorkflowCapabilityProvider()
  {
    int calling = Guide.IndexOf("### Calling tools", StringComparison.Ordinal);
    int shell = Guide.IndexOf("### Running external commands", StringComparison.Ordinal);
    Assert.True(calling >= 0 && shell > calling, "Calling tools section missing");
    string section = Guide[calling..shell];

    Assert.Contains("workflow.create", section, StringComparison.Ordinal);
    Assert.Contains("[workflow] created #", section, StringComparison.Ordinal);
    Assert.Contains("Workflow.Step", section, StringComparison.Ordinal);
    Assert.DoesNotContain("beginDialog", section, StringComparison.Ordinal);
    Assert.DoesNotContain("yaml", section, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public void Guide_TeachesTheChangeReport()
  {
    Assert.Contains("[exec: modified 0 workspace files", Guide, StringComparison.Ordinal);
    Assert.Contains("[exec: modified 1 workspace file", Guide, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_TeachesThatARefusedWriteIsReportedAndFailsTheRun()
  {
    Assert.Contains("[exec: write was refused (Error [FileExists]:", Guide, StringComparison.Ordinal);
    Assert.Contains("That run is an ERROR", Guide, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_NoLongerAsksTheModelToWatchTheZeroCase()
  {
    Assert.DoesNotContain("the zero case is the one to watch", Guide, StringComparison.Ordinal);
    Assert.DoesNotContain("re-read the file and retry with the `edit` tool", Guide, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_DoesNotTeachRemovedSearchFilesTool() =>
      Assert.DoesNotContain("search_files", Guide, StringComparison.Ordinal);

  [Fact]
  public void Guide_TeachesThatRelativePathsNeedTheWorkspace()
  {
    Assert.Contains("ResolvePath", Guide, StringComparison.Ordinal);
    Assert.Contains("Path.Combine(Workspace", Guide, StringComparison.Ordinal);
    Assert.DoesNotContain("use relative paths or Workspace", Guide, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_DocumentsWorkspaceVsLaunchDirectoryAnnotation()
  {
    Assert.Contains("Directory.GetCurrentDirectory() is", Guide, StringComparison.Ordinal);
    Assert.Contains("APP's launch directory", Guide, StringComparison.Ordinal);
    Assert.Contains("[exec: workspace note", Guide, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_TeachesRunningAgentProgressOnStatus()
  {
    string section = OutcomeSection();

    Assert.Contains("progress phase=model-call|tool-exec|draining", section, StringComparison.Ordinal);
    Assert.Contains("never content", section, StringComparison.Ordinal);
    Assert.Contains("PULL surface", section, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_DocumentsDurableState()
  {
    Assert.Contains("Tools.Invoke(\"state.set\", new {", Guide, StringComparison.Ordinal);
    Assert.Contains("Tools.Invoke(\"state.verify\", new { timeoutSeconds = 30 })", Guide, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_StatesTheWaysAnAgentExists_AndTeachesNoSpawnTool()
  {
    string section = ExistenceSection();

    Assert.Contains("An agent IS a session", section, StringComparison.Ordinal);
    Assert.Contains("the user's \"+\"", section, StringComparison.Ordinal);
    Assert.Contains("agent.launch", section, StringComparison.Ordinal);
    Assert.Contains("no spawn tool and no fan-out", section, StringComparison.Ordinal);
    Assert.Contains("nothing caps an agent by nesting", section, StringComparison.Ordinal);
    Assert.Contains("CREATES AN AGENT", section, StringComparison.Ordinal);
    string claims = Collapse(section);
    Assert.Contains("each launch is a session and its own host process", claims, StringComparison.Ordinal);
    Assert.Contains("start the ones you need", claims, StringComparison.Ordinal);
    Assert.Contains("no parked state for this action", claims, StringComparison.Ordinal);

    int[] markers =
    [
      IndexOf(section, "An agent IS a session"),
      IndexOf(section, "agent.launch      you start a SIBLING"),
      IndexOf(section, "no spawn tool"),
      IndexOf(section, "WHAT A LAUNCH COSTS"),
    ];
    Assert.All(markers, m => Assert.True(m >= 0, "teaching marker missing"));
    Assert.Equal(markers.OrderBy(m => m), markers);
  }

  [Fact]
  public void Guide_TeachesAgentLaunchAsASibling_WithNoNesting()
  {
    string section = ExistenceSection();

    Assert.Contains("agent.launch", section, StringComparison.Ordinal);
    Assert.Contains("SIBLING, NOT A SUBORDINATE", section, StringComparison.Ordinal);
    Assert.Contains("carries no owner and no nesting fact", section, StringComparison.Ordinal);
    Assert.Contains("indistinguishable from a cell the user opened by hand", section, StringComparison.Ordinal);
    Assert.Contains("RETURNS the new agent's id and returns", section, StringComparison.Ordinal);
    Assert.Contains("not a join the launch performs", section, StringComparison.Ordinal);
    Assert.Contains("use agent.result and agent.status", Collapse(section), StringComparison.Ordinal);
    Assert.Contains("cannot address the host a launched agent runs in yet", Collapse(section), StringComparison.Ordinal);
    foreach (string retired in new[]
    {
      "spawn a child", "subagent", "grandchild", "depth limit", "nesting limit",
      "children may spawn", "delegate the work to",
    })
    {
      Assert.True(section.IndexOf(retired, StringComparison.OrdinalIgnoreCase) < 0,
          "the existence section still reads as delegation: '" + retired + "'");
    }
  }

  [Fact]
  public void Guide_NamesOnlyAgentActionsThatExist()
  {
    string[] exposed =
        ["agent.status", "agent.result", "agent.resume", "agent.cancel", "agent.launch"];

    string[] named =
    [
      .. AgentActionPattern().Matches(Guide)
          .Select(match => match.Value)
          .Distinct(StringComparer.Ordinal),
    ];

    Assert.NotEmpty(named);
    foreach (string action in named)
    {
      Assert.True(exposed.Contains(action),
          "the guide teaches '" + action + "', which is not an action the agent provider exposes. "
          + "Exposed: " + string.Join(", ", exposed) + ".");
    }
  }

  [Fact]
  public void Guide_TeachesNoRetiredSpawnVocabulary_Anywhere()
  {
    foreach (string retired in new[]
    {
      "agent.spawn", "agent.fanout", "agent.wait", "depth limit", "spawn a child", "subagent",
      "children may spawn", "grandchild", "child agent", "spawns",
    })
    {
      Assert.True(Guide.IndexOf(retired, StringComparison.OrdinalIgnoreCase) < 0,
          "the guide still teaches the retired vocabulary '" + retired + "'");
    }
  }

  [Fact]
  public void Guide_TeachesThatAgentsDoNotMessageEachOther()
  {
    int delegationStart = Guide.IndexOf("### How an agent comes into existence", StringComparison.Ordinal);
    int errorsStart = Guide.IndexOf("### Errors", StringComparison.Ordinal);
    Assert.True(delegationStart >= 0 && errorsStart > delegationStart, "section anchors missing");
    string section = Guide[delegationStart..errorsStart];

    Assert.Contains("AGENTS DO NOT MESSAGE EACH OTHER", section, StringComparison.Ordinal);
    Assert.Contains("agents communicate by STATUS only", section, StringComparison.Ordinal);
    Assert.Contains("Steering a running agent is the HUMAN's channel", section, StringComparison.Ordinal);

    foreach (string retired in new[]
    {
      "agent.send", "agent.receipts", "agent.route", "agent.escalate",
      "agent.notify-subtree", "agent.notify-ancestors",
    })
    {
      Assert.True(Guide.IndexOf(retired, StringComparison.Ordinal) < 0,
          "the guide still teaches the retired action '" + retired + "'");
    }
  }

  [Fact]
  public void Guide_CarriesHelperAndReservedWordRules()
  {
    Assert.Contains("Only these script-level helpers exist", Guide, StringComparison.Ordinal);
    Assert.Contains("there is no `Head`", Guide, StringComparison.Ordinal);
    Assert.Contains("`new` is a reserved word", Guide, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_Headings_AppearExactlyOnce()
  {
    foreach (string heading in new[] { "### Calling tools", "### Rules", "### Errors", "### Writing output", "### How an agent comes into existence", "### Reading another agent's outcome" })
    {
      int count = Regex.Count(Guide, "^" + Regex.Escape(heading) + "\\s*$", RegexOptions.Multiline);
      Assert.True(count == 1, $"'{heading}' appears {count} times, expected exactly once.");
    }
  }

  private static string ExistenceSection()
  {
    int start = Guide.IndexOf("### How an agent comes into existence", StringComparison.Ordinal);
    int end = Guide.IndexOf("### Reading another agent's outcome", StringComparison.Ordinal);
    Assert.True(start >= 0, "How an agent comes into existence section missing");
    Assert.True(end > start, "Reading another agent's outcome section missing after it");
    return Guide[start..end];
  }

  private static string OutcomeSection()
  {
    int start = Guide.IndexOf("### Reading another agent's outcome", StringComparison.Ordinal);
    int end = Guide.IndexOf("### Errors", StringComparison.Ordinal);
    Assert.True(start >= 0, "Reading another agent's outcome section missing");
    Assert.True(end > start, "Errors section missing after it");
    return Guide[start..end];
  }

  private static int IndexOf(string text, string marker)
      => text.IndexOf(marker, StringComparison.Ordinal);

  [Fact]
  public void Guide_DocumentsShell_NativeSpawnAndTokenSemantics()
  {
    int start = Guide.IndexOf("### Running external commands", StringComparison.Ordinal);
    int end = Guide.IndexOf("### File system", StringComparison.Ordinal);
    Assert.True(start >= 0 && end > start, "Running external commands section missing");
    string section = Guide[start..end];

    Assert.DoesNotContain("powershell", section, StringComparison.OrdinalIgnoreCase);
    Assert.Contains("spawned directly", section, StringComparison.Ordinal);
    Assert.Contains("ONE native argument", section, StringComparison.Ordinal);
    Assert.Contains("no join-and-re-split", section, StringComparison.Ordinal);
    Assert.Contains("exit code propagates", section, StringComparison.Ordinal);
    Assert.Contains("Shell(\"git\", \"status\", \"--short\")", section, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_SaysThereIsNoShell()
  {
    int start = Guide.IndexOf("### Running external commands", StringComparison.Ordinal);
    int end = Guide.IndexOf("### File system", StringComparison.Ordinal);
    Assert.True(start >= 0 && end > start, "Running external commands section missing");
    string section = Guide[start..end];

    Assert.Contains("THERE IS NO SHELL", section, StringComparison.OrdinalIgnoreCase);
    Assert.Contains("literal argument, never interpreted", section, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_DirectsFindingThingsToTools_NotARecursiveWalk()
  {
    int start = Guide.IndexOf("### File system", StringComparison.Ordinal);
    int end = Guide.IndexOf("### How an agent comes into existence", StringComparison.Ordinal);
    Assert.True(start >= 0 && end > start, "File system section missing");
    string section = Guide[start..end];

    Assert.Contains("Tools.grep(", section, StringComparison.Ordinal);
    Assert.Contains("Tools.find_files(", section, StringComparison.Ordinal);
    Assert.Contains("Never return an unfiltered listing", section, StringComparison.Ordinal);
    Assert.DoesNotContain("var files = Directory.EnumerateFiles(Workspace, \"*.cs\", SearchOption.AllDirectories);", section, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_DocumentsIntrospectionAndCoreCallPatterns()
  {
    Assert.Contains("Tools.List()", Guide, StringComparison.Ordinal);
    Assert.Contains("Tools.Describe(", Guide, StringComparison.Ordinal);
    Assert.Contains("Tools.Search(", Guide, StringComparison.Ordinal);
    Assert.Contains("Tools.read(new {", Guide, StringComparison.Ordinal);
    Assert.Contains("Tools.Invoke(", Guide, StringComparison.Ordinal);
    Assert.Contains("try/catch", Guide, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_TeachesCapturingNestedCallResults()
  {
    Assert.Contains("Tools.read(new { path = \"notes.txt\" });", Guide, StringComparison.Ordinal);
    Assert.Contains("var r = Tools.read(new { path = \"notes.txt\" });", Guide, StringComparison.Ordinal);
    Assert.Contains("[exec: empty output", Guide, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_Names_Lines_As_The_RawString_Remedy()
  {
    string section = SafeWritingSection();

    Assert.Contains("`lines`", section, StringComparison.Ordinal);
    Assert.Contains("Tools.write(new {", section, StringComparison.Ordinal);
    Assert.Contains("lines = new[] {", section, StringComparison.Ordinal);
    int remedy = section.IndexOf("pass `lines` to the write tool", StringComparison.Ordinal);
    int workaround = section.IndexOf("string array joined with newlines", StringComparison.Ordinal);
    Assert.True(remedy >= 0, "the `lines` remedy is not named in the safe-writing section");
    Assert.True(workaround > remedy, "the in-script array workaround must follow the `lines` remedy");
  }

  [Fact]
  public void Guide_Scopes_The_Staging_File_Route_To_External_Content()
  {
    string section = SafeWritingSection();
    Assert.Contains("ORIGINATES OUTSIDE the script", section, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_And_WriteTool_Agree_On_The_Lines_Contract()
  {
    string section = Collapse(SafeWritingSection());
    WriteTool tool = new(new WorkspacePathResolver(TestTempRoot.Root), new NoopFileWriteAccess());
    string description = Collapse(tool.Definition.Description + " " +
        string.Join(' ', tool.Definition.Parameters.Where(p => p.Name == "lines").Select(p => p.Description)));

    foreach (string claim in new[] { "empty element", "empty array", "line-ending", "carried verbatim" })
    {
      Assert.Contains(claim, section, StringComparison.OrdinalIgnoreCase);
      Assert.Contains(claim, description, StringComparison.OrdinalIgnoreCase);
    }
  }

  [Fact]
  public void Guide_DocumentsHunksModeAsThePatchSurface()
  {
    Assert.Contains("### Editing files", Guide, StringComparison.Ordinal);
    Assert.Contains("`edit` is the patch surface", Guide, StringComparison.Ordinal);
    Assert.Contains("hunks", Guide, StringComparison.Ordinal);
    Assert.Contains("ATOMICALLY", Guide, StringComparison.Ordinal);
    Assert.Contains("NOTHING is applied", Guide, StringComparison.Ordinal);
    Assert.Contains("HunksOverlap", Guide, StringComparison.Ordinal);
    Assert.Contains("ready-to-use 'old'", Guide, StringComparison.Ordinal);
    Assert.Contains("Never rewrite a whole file to change several lines", Guide, StringComparison.Ordinal);
    Assert.Contains("File.ReadAllLines", Guide, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_TimeoutSection_NamesPerCallBudgetAsSoleBudget_NoHardCap()
  {
    Assert.DoesNotContain("hard cap", Guide, StringComparison.Ordinal);
    Assert.Contains("timeoutSeconds is the only execution budget", Guide, StringComparison.Ordinal);
    Assert.Contains("Error [ToolTimeout]", Guide, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_CostGuidance_RejectsGenerousBudgets_AndNamesTheNarrowestCommand()
  {
    Assert.DoesNotContain("Choose generously", Guide, StringComparison.Ordinal);
    Assert.DoesNotContain("re-issue with a larger budget", Guide, StringComparison.OrdinalIgnoreCase);
    Assert.DoesNotContain("increase the budget", Guide, StringComparison.OrdinalIgnoreCase);
    Assert.DoesNotContain("raise the budget", Guide, StringComparison.OrdinalIgnoreCase);
    Assert.Contains("[exec: 1.2s of 600s budget]", Guide, StringComparison.Ordinal);
    Assert.Contains("[budget]", Guide, StringComparison.Ordinal);
    Assert.Contains("narrowest command that answers the question", Guide, StringComparison.Ordinal);
    Assert.Contains("a principle, not a list", Guide, StringComparison.Ordinal);
    Assert.DoesNotContain("test class", Guide, StringComparison.OrdinalIgnoreCase);
    Assert.DoesNotContain("whole solution", Guide, StringComparison.OrdinalIgnoreCase);
    Assert.DoesNotContain("project file", Guide, StringComparison.OrdinalIgnoreCase);
  }

  private static string Collapse(string text) =>
      string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

  private static string SafeWritingSection()
  {
    int start = Guide.IndexOf("### Writing C# safely", StringComparison.Ordinal);
    int end = Guide.IndexOf("### Rules", StringComparison.Ordinal);
    Assert.True(start >= 0, "Writing C# safely section missing");
    Assert.True(end > start, "Rules section missing after the safe-writing section");
    return Guide[start..end];
  }

  [GeneratedRegex(@"agent\.[a-z_]+")]
  private static partial Regex AgentActionPattern();

  private sealed class NoopFileWriteAccess : IFileWriteAccess
  {
    public Task<Result<FileWriteOutcome>> WriteFileAsync(string path, string content, bool overwrite, CancellationToken ct = default) =>
        throw new NotSupportedException();
    public Task<Result<FileWriteOutcome>> WriteFileLinesAsync(string path, IReadOnlyList<string> lines, bool overwrite, CancellationToken ct = default) =>
        throw new NotSupportedException();
    public Task<Result<FileWriteOutcome>> WriteFileBytesAsync(string path, byte[] bytes, bool overwrite, CancellationToken ct = default) =>
        throw new NotSupportedException();
  }
}
