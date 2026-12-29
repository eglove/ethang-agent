using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;

namespace eThangAgent.Composition.Tests;

/// <summary>The bootstrap and the exec-guide skill must name their actions as exec-bridge
///     calls: the loop's tool registry carries only exec, so a model that calls skill_view
///     directly gets Error [UnknownTool] and burns a turn recovering through Tools.Invoke
///     (observed in the field, 2026-09-26).</summary>
public class BridgeCallWordingTests
{
  [Fact]
  public void Bootstrap_NamesSkillViewAsAnExecBridgeCall()
  {
    string output = new SkillsBootstrapPromptProvider(new EmbeddedSkillCatalog()).Build();

    Assert.Contains("Tools.Invoke(\"skill_view\"", output, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ExecGuideSkill_NamesItsActionsAsExecBridgeCalls()
  {
    Result<SkillDefinition> result = await new EmbeddedSkillCatalog().GetAsync(
        "exec-guide", ct: TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess);
    string body = result.Value.Body;

    Assert.Contains("Tools.Search(", body, StringComparison.Ordinal);
    Assert.Contains("Tools.List()", body, StringComparison.Ordinal);
    Assert.Contains("Tools.Invoke(", body, StringComparison.Ordinal);
  }
}
