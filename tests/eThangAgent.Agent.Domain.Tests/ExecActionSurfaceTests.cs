namespace eThangAgent.AgentDomain.Tests;

/// <summary>The exec surface's action names are a contract: every action an exec program can
///     reach is recognized as an exec action, and reaching for one as a top-level tool is
///     refused with the route inside exec rather than as an unknown tool.</summary>
public class ExecActionSurfaceTests
{
  /// <summary>Every action the exec surface binds.</summary>
  public static readonly string[] ExecActions =
  [
    "read", "write", "edit", "find_files", "grep", "web_fetch", "mcp", "lsp", "docx", "pdf", "pptx",
    "compose_image", "db_schema", "db_query", "sqlite_query", "skill_view", "skill_list", "skill_search",
    "skill_lint", "skill_registry", "skill_invoke", "experiment", "context_edit", "git_status",
    "working_diff", "git_commit", "worktree", "command_output", "openrouter_management", "cycle_check",
    "state", "plan", "chain", "telemetry", "computer", "agent",
  ];

  [Fact]
  public void EveryExecAction_IsRecognized()
  {
    foreach (string name in ExecActions)
    {
      Assert.True(ToolInvocationPolicy.IsExecAction(name), name + " must be an exec action");
    }
  }

  [Fact]
  public void EveryExecAction_Refusal_NamesTheRouteInsideExec()
  {
    foreach (string name in ExecActions)
    {
      string refusal = ToolInvocationPolicy.UnknownTool(name);

      Assert.StartsWith(ToolInvocationPolicy.UnknownToolPrefix, refusal, StringComparison.Ordinal);
      Assert.Contains("Tools." + name + "(...)", refusal, StringComparison.Ordinal);
    }
  }

  [Fact]
  public void ANonExecAction_IsNotRecognized() =>
      Assert.False(ToolInvocationPolicy.IsExecAction("probe"));

  [Fact]
  public void ANonExecAction_Refusal_IsThePlainUnknownToolLine()
  {
    string refusal = ToolInvocationPolicy.UnknownTool("probe");

    Assert.Equal(ToolInvocationPolicy.UnknownToolPrefix + "Unknown tool: probe.", refusal);
  }
}
