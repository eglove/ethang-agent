using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;

namespace eThangAgent.Skill.Domain.Tests;

/// <summary>The <c>writing-workflows</c> skill: what a model reads before it authors a workflow.
///     <para>WHY EACH PARAGRAPH IS PINNED: a skill is the model's only instruction, so a section
///     that quietly disappeared would not fail anything — the model would simply author a
///     script that does not compile, or one whose resume misaligns. These assertions are the
///     difference between a skill that teaches and one that used to.</para>
///     <para>THE API SURFACE IS NOT RE-DERIVED HERE. A script that calls a member the API does
///     not have fails to compile, which the runner reports by name and line; what is pinned is
///     that the skill still names the members and the determinism rule.</para></summary>
public class WritingWorkflowsSkillTests
{
  private static async Task<SkillDefinition> LoadAsync()
  {
    Result<SkillDefinition> r = await new EmbeddedSkillCatalog()
        .GetAsync("writing-workflows", ct: TestContext.Current.CancellationToken).ConfigureAwait(false);
    Assert.True(r.IsSuccess, r.Error?.Message);
    return r.Value;
  }

  /// <summary>Every checkpoint the API offers is named, because a model that does not know a
  ///     member invents one and the script fails to compile.</summary>
  [Fact]
  public async Task TheSkill_NamesEveryCheckpoint()
  {
    string body = (await LoadAsync()).Body;

    Assert.Contains("## The API", body, StringComparison.Ordinal);
    foreach (string member in (string[])["Workflow.Step", "Workflow.Agent", "Workflow.Parallel",
        "Workflow.ParallelSettled", "Workflow.Value", "Workflow.Log", "Workflow.Fail"])
    {
      Assert.Contains(member, body, StringComparison.Ordinal);
    }

    // The id is a call's identity in the journal, which is what makes a replay possible.
    Assert.Contains("used twice is refused", body, StringComparison.Ordinal);
  }

  /// <summary>The determinism rule is the one thing a script author must understand rather than
  ///     obey, so the skill states it and shows both the wrong and the right shape.</summary>
  [Fact]
  public async Task TheSkill_StatesTheDeterminismRule()
  {
    string body = (await LoadAsync()).Body;

    Assert.Contains("do not read the world outside a `Step`", body, StringComparison.Ordinal);
    Assert.Contains("re-running the script from the top and skipping the", body, StringComparison.Ordinal);
    Assert.Contains("cannot be enforced mechanically", body, StringComparison.Ordinal);
    Assert.Contains("// WRONG:", body, StringComparison.Ordinal);
    Assert.Contains("// RIGHT:", body, StringComparison.Ordinal);
  }

  /// <summary>A fan-out chooses what a failure does, and the two shapes are the whole of the
  ///     orchestration vocabulary.</summary>
  [Fact]
  public async Task TheSkill_TeachesTheTwoFanOutsAndTheirGuarantee()
  {
    string body = (await LoadAsync()).Body;

    Assert.Contains("## `Parallel` or `ParallelSettled`", body, StringComparison.Ordinal);
    Assert.Contains("fails the run on the first item that fails", body, StringComparison.Ordinal);
    Assert.Contains("captures each item's failure as that item's outcome", body, StringComparison.Ordinal);
    Assert.Contains("results in **input order**", body, StringComparison.Ordinal);
  }

  /// <summary>The two supported shapes are shown as plain code, and the ones that are not
  ///     supported are named so a reader does not look for them.</summary>
  [Fact]
  public async Task TheSkill_ShowsBothShapes_AndNamesWhatIsOutOfScope()
  {
    string body = (await LoadAsync()).Body;

    Assert.Contains("## Two shapes, and only two", body, StringComparison.Ordinal);
    Assert.Contains("**Sequential**", body, StringComparison.Ordinal);
    Assert.Contains("**Concurrent**", body, StringComparison.Ordinal);
    Assert.Contains("Handoff, group chat and magentic are out of scope", body, StringComparison.Ordinal);
  }

  /// <summary>The repeatability contract and the repair-then-resume path are the two things a
  ///     step's author cannot discover from the API alone.</summary>
  [Fact]
  public async Task TheSkill_StatesTheRepeatabilityContractAndHowToResume()
  {
    string body = (await LoadAsync()).Body;

    Assert.Contains("## When a step re-runs", body, StringComparison.Ordinal);
    Assert.Contains("safe to run twice", body, StringComparison.Ordinal);
    Assert.Contains("## Repairing a failed run, then resuming", body, StringComparison.Ordinal);
    Assert.Contains("`workflow.resume-run`", body, StringComparison.Ordinal);
    Assert.Contains("ANY run resumes that nothing is driving", body, StringComparison.Ordinal);
  }

  /// <summary>The script header, the validate-before-save rule, and the trust statement are what
  ///     make the authored artifact storable and honest.</summary>
  [Fact]
  public async Task TheSkill_TeachesTheHeaderTheValidateRuleAndTheTrustStatement()
  {
    string body = (await LoadAsync()).Body;

    Assert.Contains("## The script header", body, StringComparison.Ordinal);
    Assert.Contains("`workflow.validate`", body, StringComparison.Ordinal);
    Assert.Contains("it compiles the script", body, StringComparison.Ordinal);
    Assert.Contains("Running a workflow runs its code", body, StringComparison.Ordinal);
  }

  /// <summary>One complete worked example, so a reader has a shape to copy rather than a list
  ///     of rules to assemble.</summary>
  [Fact]
  public async Task TheSkill_CarriesOneCompleteWorkedExample()
  {
    string body = (await LoadAsync()).Body;

    Assert.Contains("## A complete worked example", body, StringComparison.Ordinal);
    Assert.Contains("var job = Workflow.Step", body, StringComparison.Ordinal);
    Assert.Contains("Workflow.ParallelSettled", body, StringComparison.Ordinal);
  }

  [Fact]
  public async Task TheSkill_NamesNoPlanAction()
  {
    // D3: the word leaves the model-facing vocabulary. The corpus-wide guard is the build check;
    // this pins the skill that replaced the plan skill.
    string body = (await LoadAsync()).Body;

    Assert.DoesNotContain("plan.", body, StringComparison.OrdinalIgnoreCase);
  }
}
