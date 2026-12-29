namespace eThangAgent.CapabilityDomain.Tests;

/// <summary>Plan mode's action classification: read-only actions pass, mutating actions and
///     unclassified names are refused, and multi-verb tools allow only their read-only verbs.
///     </summary>
public class PlanModePolicyTests
{
  [Theory]
  [InlineData("read")]
  [InlineData("grep")]
  [InlineData("find_files")]
  [InlineData("git_status")]
  [InlineData("skill_view")]
  [InlineData("experiment")]
  [InlineData("context_edit")]
  [InlineData("get")]
  [InlineData("list")]
  [InlineData("status")]
  [InlineData("launch")]
  [InlineData("show")]
  public void ReadOnlyAction_IsAllowed(string action)
      => Assert.True(PlanModePolicy.IsAllowed(action, "{}"));

  [Theory]
  [InlineData("write")]
  [InlineData("edit")]
  [InlineData("git_commit")]
  [InlineData("workflow_start")]
  [InlineData("create")]
  [InlineData("set")]
  [InlineData("settings")]
  [InlineData("mcp_call")]
  public void MutatingAction_IsRefused(string action)
  {
    Assert.False(PlanModePolicy.IsAllowed(action, "{}"));
    Assert.NotNull(PlanModePolicy.Refusal(action, "{}"));
  }

  [Fact]
  public void UnclassifiedAction_IsRefusedByDefault()
      => Assert.False(PlanModePolicy.IsAllowed("some_new_action", "{}"));

  [Fact]
  public void Refusal_NamesPlanModeAndTheAction()
  {
    string? refusal = PlanModePolicy.Refusal("write", "{}");

    Assert.NotNull(refusal);
    Assert.StartsWith("Error [PlanMode]:", refusal, StringComparison.Ordinal);
    Assert.Contains("'write'", refusal, StringComparison.Ordinal);
  }

  [Fact]
  public void AllowedAction_HasNoRefusal()
      => Assert.Null(PlanModePolicy.Refusal("read", "{}"));

  [Theory]
  [InlineData("lsp", "definition")]
  [InlineData("lsp", "hover")]
  [InlineData("mcp", "list")]
  [InlineData("computer", "observe")]
  [InlineData("docx", "read")]
  [InlineData("pdf", "render")]
  [InlineData("pptx", "extract")]
  public void MultiVerbAction_ReadOnlyVerb_IsAllowed(string action, string verb)
      => Assert.True(PlanModePolicy.IsAllowed(action, $"{{\"action\":\"{verb}\"}}"));

  [Theory]
  [InlineData("lsp", "rename")]
  [InlineData("mcp", "call")]
  [InlineData("mcp", "add")]
  [InlineData("computer", "click")]
  [InlineData("computer", "type")]
  [InlineData("docx", "create")]
  [InlineData("pdf", "create")]
  [InlineData("pptx", "edit")]
  public void MultiVerbAction_MutatingVerb_IsRefused(string action, string verb)
      => Assert.False(PlanModePolicy.IsAllowed(action, $"{{\"action\":\"{verb}\"}}"));

  [Fact]
  public void MultiVerbAction_MissingActionArgument_IsRefused()
      => Assert.False(PlanModePolicy.IsAllowed("lsp", "{}"));

  [Fact]
  public void MultiVerbAction_NonJsonArguments_IsRefused()
      => Assert.False(PlanModePolicy.IsAllowed("lsp", "not json"));

  [Fact]
  public void Classify_CoversTheExplicitTables()
  {
    foreach (string name in PlanModePolicy.ReadOnlyActions)
    {
      Assert.Equal(PlanModeAccess.ReadOnly, PlanModePolicy.Classify(name));
    }

    foreach (string name in PlanModePolicy.MutatingActions)
    {
      Assert.Equal(PlanModeAccess.Mutating, PlanModePolicy.Classify(name));
    }

    Assert.Null(PlanModePolicy.Classify("some_unclassified_name"));
  }
}
