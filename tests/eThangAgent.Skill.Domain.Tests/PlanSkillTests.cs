using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;

namespace eThangAgent.Skill.Domain.Tests;

/// <summary>The plan skill is guidance only: it says to present the plan and stop, and describes
///     no session mode, no read-only lock, and no approve action.</summary>
public class PlanSkillTests
{
  [Fact]
  public async Task TheSkill_PresentsThePlanAndDescribesNoPlanMode()
  {
    Result<SkillDefinition> result = await new EmbeddedSkillCatalog()
        .GetAsync("plan", ct: TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(result.IsSuccess, result.Error?.Message);
    string body = result.Value.Body;

    Assert.Contains("Before starting work, present the user with what you will do. Then stop.", body, StringComparison.Ordinal);
    Assert.DoesNotContain("Plan mode", body, StringComparison.Ordinal);
    Assert.DoesNotContain("plan mode", body, StringComparison.Ordinal);
    Assert.DoesNotContain("Error [PlanMode]", body, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Get_ReusesTheParsedSkillFromTheCache()
  {
    EmbeddedSkillCatalog catalog = new();
    CancellationToken ct = TestContext.Current.CancellationToken;
    Result<SkillDefinition> first = await catalog.GetAsync("plan", ct: ct);
    Result<SkillDefinition> second = await catalog.GetAsync("plan", ct: ct);
    Assert.True(first.IsSuccess, first.Error?.Message);
    Assert.True(second.IsSuccess, second.Error?.Message);
    Assert.Same(first.Value, second.Value);
  }
}
