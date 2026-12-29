using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;

namespace eThangAgent.Skill.Domain.Tests;

/// <summary>The plan skill describes plan mode: the session is read-only while it is on, the
///     model may explore before proposing, approval is the user's own exit action, and a
///     correction leaves the mode on. </summary>
public class PlanSkillModeTests
{
  [Fact]
  public async Task TheSkill_DescribesPlanModeAndUserOnlyExit()
  {
    Result<SkillDefinition> result = await new EmbeddedSkillCatalog()
        .GetAsync("plan", ct: TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(result.IsSuccess, result.Error?.Message);
    string body = result.Value.Body;

    Assert.Contains("## Plan mode", body, StringComparison.Ordinal);
    Assert.Contains("Error [PlanMode]", body, StringComparison.Ordinal);
    Assert.Contains("tool can exit plan mode for you", body, StringComparison.Ordinal);
    Assert.Contains("leaves plan mode ON", body, StringComparison.Ordinal);
  }
}
