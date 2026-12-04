using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;

namespace eThangAgent.Skill.Domain.Tests;

/// <summary>The <c>writing-workflows</c> skill: what a model reads before it authors a workflow.
///     <para>WHY EACH PARAGRAPH IS PINNED: a skill is the model's only instruction, so a section
///     that quietly disappeared would not fail anything — the model would simply author a
///     document the runtime refuses, or one that cannot re-run. These assertions are the
///     difference between a skill that teaches and one that used to.
///     </para>
///     <para>THE DOCUMENT SHAPE IS NOT RE-DERIVED HERE. Its block-scalar behaviour was measured
///     against the real runtime when it was written; what is pinned is that the shape and the
///     validate-before-save rule are still taught.</para></summary>
public class WritingWorkflowsSkillTests
{
  private static async Task<SkillDefinition> LoadAsync()
  {
    Result<SkillDefinition> r = await new EmbeddedSkillCatalog()
        .GetAsync("writing-workflows", ct: TestContext.Current.CancellationToken).ConfigureAwait(false);
    Assert.True(r.IsSuccess, r.Error?.Message);
    return r.Value;
  }

  [Fact]
  public async Task TheSkill_TeachesTheClosedNodeVocabulary()
  {
    // A model that does not know the kinds invents one, and the validator refuses the document
    // with a message about a kind it could not resolve - which is a fix the model then has to
    // guess at.
    string body = (await LoadAsync()).Body;

    Assert.Contains("## The node vocabulary is closed", body, StringComparison.Ordinal);
    foreach (string kind in (string[])["SetVariable", "SendActivity", "ConditionGroup", "Foreach",
        "InvokeAzureAgent", "InvokeMcpTool"])
    {
      Assert.Contains("`" + kind + "`", body, StringComparison.Ordinal);
    }

    // The two properties a model gets wrong without being told: there is no parallel branch,
    // and an id is a node's identity rather than a label.
    Assert.Contains("There is no parallel branch", body, StringComparison.Ordinal);
    Assert.Contains("A checkpoint addresses a node by its id", body, StringComparison.Ordinal);
  }

  [Fact]
  public async Task TheSkill_SaysHowAHarnessCapabilityEntersANode()
  {
    // The brief's three forms, each answered the way the runtime actually behaves.
    string body = (await LoadAsync()).Body;

    Assert.Contains("## How a harness capability enters a node", body, StringComparison.Ordinal);
    Assert.Contains("**A registered function**", body, StringComparison.Ordinal);
    Assert.Contains("**An MCP tool**", body, StringComparison.Ordinal);
    Assert.Contains("**An agent call**", body, StringComparison.Ordinal);
    Assert.Contains("`serverLabel`", body, StringComparison.Ordinal);
    Assert.Contains("the one kind that launches a harness session", body, StringComparison.Ordinal);
  }

  [Fact]
  public async Task TheSkill_SaysANodeMayBeAsCoarseAsOneSentence()
  {
    string body = (await LoadAsync()).Body;

    Assert.Contains("**A node may be as coarse as one sentence.**", body, StringComparison.Ordinal);
  }

  [Fact]
  public async Task TheSkill_StatesTheRepeatabilityContract()
  {
    // D8, and the one contract a session node cannot discover for itself: an interrupted node
    // re-runs from scratch, so a node that assumed its partial work survived resumes into a
    // state that does not exist.
    string body = (await LoadAsync()).Body;

    Assert.Contains("## A session node must be repeatable", body, StringComparison.Ordinal);
    Assert.Contains("An interrupted node re-runs from scratch", body, StringComparison.Ordinal);
    Assert.Contains("safe to do twice", body, StringComparison.Ordinal);
  }

  [Fact]
  public async Task TheSkill_KeepsTheDocumentShapeAndTheValidateBeforeSaveRule()
  {
    // Measured when it was written: a block scalar delivers every line verbatim, a bare '='
    // makes the runtime evaluate the detail as PowerFx instead. Both facts are what make the
    // taught document build, so neither may be lost.
    string body = (await LoadAsync()).Body;

    Assert.Contains("messages: |", body, StringComparison.Ordinal);
    Assert.Contains("a bare `=` makes the", body, StringComparison.Ordinal);
    Assert.Contains("`workflow.validate`", body, StringComparison.Ordinal);
    Assert.Contains("it saves nothing", body, StringComparison.Ordinal);
    Assert.Contains("must declare its actions under `beginDialog`", body, StringComparison.Ordinal);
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
