namespace eThangAgent.CapabilityDomain.Tests;

/// <summary>Plan mode's action classification: read-only actions pass, mutating actions and
///     unclassified names are refused, and multi-verb tools allow only their read-only verbs.
///     The expected names are written out literally in <see cref="PlanModeInventory"/> so a
///     mutation of the policy's own names cannot move the input and the expectation
///     together.</summary>
public class PlanModePolicyTests
{
  [Fact]
  public void ReadOnlyActions_AreAllowed_WithNoRefusal_AndClassifiedReadOnly()
  {
    foreach (string action in PlanModeInventory.ReadOnly)
    {
      Assert.True(PlanModePolicy.IsAllowed(action, "{}"), action);
      Assert.Null(PlanModePolicy.Refusal(action, "{}"));
      Assert.Equal(PlanModeAccess.ReadOnly, PlanModePolicy.Classify(action));
    }
  }

  [Fact]
  public void MutatingActions_AreRefused_WithRefusal_AndClassifiedMutating()
  {
    foreach (string action in PlanModeInventory.Mutating)
    {
      Assert.False(PlanModePolicy.IsAllowed(action, "{}"), action);
      Assert.NotNull(PlanModePolicy.Refusal(action, "{}"));
      Assert.Equal(PlanModeAccess.Mutating, PlanModePolicy.Classify(action));
    }
  }

  [Fact]
  public void MultiVerbActions_AreClassifiedReadOnly()
  {
    foreach ((string tool, _) in PlanModeInventory.MultiVerb)
    {
      Assert.Equal(PlanModeAccess.ReadOnly, PlanModePolicy.Classify(tool));
    }
  }

  [Fact]
  public void MultiVerbActions_AllowEveryListedReadOnlyVerb_AndRefuseEveryOtherVerb()
  {
    foreach ((string tool, IReadOnlyList<string> verbs) in PlanModeInventory.MultiVerb)
    {
      foreach (string verb in verbs)
      {
        string arguments = $"{{\"action\":\"{verb}\"}}";
        Assert.True(PlanModePolicy.IsAllowed(tool, arguments), tool + " " + verb);
        Assert.Null(PlanModePolicy.Refusal(tool, arguments));
      }

      Assert.False(PlanModePolicy.IsAllowed(tool, /*lang=json,strict*/ "{\"action\":\"__unlisted_verb__\"}"), tool);
    }
  }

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
  public void MultiVerbAction_NonObjectArguments_IsRefused()
  {
    Assert.False(PlanModePolicy.IsAllowed("lsp", "[]"));
    Assert.False(PlanModePolicy.IsAllowed("lsp", "\"hover\""));
    Assert.False(PlanModePolicy.IsAllowed("lsp", "null"));
  }

  [Fact]
  public void MultiVerbAction_NonStringActionArgument_IsRefused()
      => Assert.False(PlanModePolicy.IsAllowed("lsp", /*lang=json,strict*/ "{\"action\":5}"));

  [Fact]
  public void MultiVerbAction_VerbComparisonIsOrdinal()
  {
    Assert.False(PlanModePolicy.IsAllowed("lsp", /*lang=json,strict*/ "{\"action\":\"Hover\"}"));
    Assert.False(PlanModePolicy.IsAllowed("lsp", /*lang=json,strict*/ "{\"action\":\" hover\"}"));
  }

  [Fact]
  public void UnclassifiedAction_IsRefusedByDefault()
  {
    Assert.False(PlanModePolicy.IsAllowed("some_new_action", "{}"));
    Assert.False(PlanModePolicy.IsAllowed("", "{}"));
    Assert.False(PlanModePolicy.IsAllowed("Read", "{}"));
    Assert.Null(PlanModePolicy.Classify("some_new_action"));
    Assert.Null(PlanModePolicy.Classify(""));
    Assert.Null(PlanModePolicy.Classify("Read"));
  }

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

  [Fact]
  public void IsAllowed_NullActionName_Throws()
  {
    ArgumentNullException ex = Assert.Throws<ArgumentNullException>(
        () => PlanModePolicy.IsAllowed(null!, "{}"));
    Assert.Equal("actionName", ex.ParamName);
  }

  [Fact]
  public void IsAllowed_NullArguments_Throws()
  {
    ArgumentNullException ex = Assert.Throws<ArgumentNullException>(
        () => PlanModePolicy.IsAllowed("write", null!));
    Assert.Equal("jsonArguments", ex.ParamName);
  }

  [Fact]
  public void Refusal_NullActionName_Throws()
  {
    ArgumentNullException ex = Assert.Throws<ArgumentNullException>(
        () => PlanModePolicy.Refusal(null!, "{}"));
    Assert.Equal("actionName", ex.ParamName);
  }

  [Fact]
  public void Refusal_NullArguments_Throws()
  {
    ArgumentNullException ex = Assert.Throws<ArgumentNullException>(
        () => PlanModePolicy.Refusal("write", null!));
    Assert.Equal("jsonArguments", ex.ParamName);
  }

  [Fact]
  public void Classify_NullActionName_Throws()
  {
    ArgumentNullException ex = Assert.Throws<ArgumentNullException>(
        () => PlanModePolicy.Classify(null!));
    Assert.Equal("actionName", ex.ParamName);
  }
}
