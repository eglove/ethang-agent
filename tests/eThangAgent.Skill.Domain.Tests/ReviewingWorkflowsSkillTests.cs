using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;

namespace eThangAgent.Skill.Domain.Tests;

/// <summary>The <c>reviewing-workflows</c> skill (issue #217): the reviewer's prompt, rubric, and
///     verdict contract, shipped as an embedded skill.
///     <para>WHY THE CONTRACT IS PINNED RATHER THAN DESCRIBED: the brief a review step is
///     seeded with (#306) tells the reviewer to load this skill and apply its rubric, so the
///     skill IS the instruction the reviewer follows. A rubric that drifted, a verdict token
///     that changed spelling, or a citation rule that softened would each be invisible in the
///     brief and wrong in the verdict.</para>
///     <para>THE TOKEN CROSS-CHECK LIVES ELSEWHERE (Composition.Tests), because it needs the
///     Workflow Domain's codec and this project references only the Skill Domain. What is pinned
///     here is the skill's own text; what is pinned there is that the text and the record
///     agree.</para></summary>
public class ReviewingWorkflowsSkillTests
{
  private const string SkillName = "reviewing-workflows";

  private static async Task<SkillDefinition> LoadAsync()
  {
    Result<SkillDefinition> r = await new EmbeddedSkillCatalog()
        .GetAsync(SkillName, ct: TestContext.Current.CancellationToken).ConfigureAwait(false);
    Assert.True(r.IsSuccess, r.Error?.Message);
    return r.Value;
  }

  [Fact]
  public async Task TheSkill_ShipsAsAnEmbeddedSkill_WithAReviewDescription()
  {
    // B1: no build-system change is needed because skills/** is already an embedded-resource
    // glob - so the only thing to prove is that the resource IS one and loads by name.
    SkillDefinition skill = await LoadAsync();

    Assert.Equal(SkillSource.BuiltIn, skill.Source);
    Assert.Contains("review a workflow before implementation", skill.Description,
        StringComparison.OrdinalIgnoreCase);
    Assert.False(skill.Manual);
  }

  [Fact]
  public async Task TheOpening_NamesTheLoopLeg_BeforeTheInstructions()
  {
    // B6/D6: a review skill that does not say which loop leg it carries reads as another
    // checklist, and the router's table (scientific-method) would name a leg no skill claims.
    SkillDefinition skill = await LoadAsync();

    int leg = skill.Body.IndexOf("external-verdict leg", StringComparison.Ordinal);
    int firstHeading = skill.Body.IndexOf("## ", StringComparison.Ordinal);

    Assert.True(leg >= 0, "the opening must name the loop leg it carries");
    Assert.True(firstHeading > leg, "the leg must be stated in the opening, not buried below a heading");
  }

  [Fact]
  public async Task TheInputs_AreTheWorkflowTheRequirementsAndTheRubric_AndNeverTheAuthorsHistory()
  {
    // B2/D2: the code-review skill's rule, applied harder here. A reviewer that reads the
    // planner's reasoning inherits the planner's framing, which is the self-grading the
    // external verdict exists to prevent.
    SkillDefinition skill = await LoadAsync();

    Assert.Contains("**The workflow**", skill.Body, StringComparison.Ordinal);
    Assert.Contains("**The requirements**", skill.Body, StringComparison.Ordinal);
    Assert.Contains("**The rubric**", skill.Body, StringComparison.Ordinal);
    Assert.Contains("Never read the author's session history", skill.Body, StringComparison.Ordinal);
  }

  [Fact]
  public async Task TheOutputContract_PutsTheVerdictLineFirst_WithExactlyThreeTokens()
  {
    // B3/D3: the chain cursor parses the verdict before anything else, so a machine-readable
    // first line is what keeps the contract cheap. The three spellings are the record's
    // (WorkflowReviewVerdictCodec.Tokens); this pins that the skill publishes them.
    string contract = Contract(await LoadAsync());

    Assert.StartsWith("verdict:", contract, StringComparison.Ordinal);
    Assert.Contains("approve | deny | approve-with-conditions", contract, StringComparison.Ordinal);
  }

  [Fact]
  public async Task TheRubric_ScoresExactlyFourDimensions_EachWithAJustification()
  {
    // B4/D4: four named dimensions are enough to compare reviews and few enough to score
    // consistently; an unjustified score is an opinion with a number attached.
    // The sequences are asserted EXACTLY rather than one label at a time, so dropping a
    // dimension from either the table or the contract fails here instead of silently
    // publishing a rubric the review record refuses a score for.
    SkillDefinition skill = await LoadAsync();
    string contract = Contract(skill);

    Assert.Equal(
        ["Requirement coverage", "Testability", "Blast radius", "Step design"],
        RubricDimensions(skill));
    Assert.Equal(
        ["requirement-coverage", "testability", "blast-radius", "step-design"],
        ScoredDimensions(contract));
    Assert.Contains("one-line justification", skill.Body, StringComparison.Ordinal);
    // The scale is the skill's, and the skill must SAY so: the review record enforces only
    // non-negativity, so a reviewer that invents a scale produces an incomparable review.
    Assert.Contains("The scale is this skill's, not the record's", skill.Body, StringComparison.Ordinal);
  }

  [Fact]
  public async Task TheStepDesignRow_StatesItsFiveAndOneAnchors_AndItsRedFlag()
  {
    // The dimension exists to keep the design with the session doing the work: a step that
    // names the test to write or the type to add has taken it away. Both anchors and the red
    // flag are what a reviewer reads to decide the score.
    SkillDefinition skill = await LoadAsync();
    string row = Assert.Single(RubricRows(skill), r => r.StartsWith("Step design", StringComparison.Ordinal));

    Assert.Contains("every step states its behaviors, examples, and acceptance criteria", row,
        StringComparison.Ordinal);
    Assert.Contains("a step dictates the implementation", row, StringComparison.Ordinal);
    Assert.Contains("**A step that dictates the implementation.**", skill.Body, StringComparison.Ordinal);
  }

  /// <summary>The skill speaks the vocabulary a workflow actually has: a script whose steps are
  ///     its calls, and a journal that is the only record of what it did.
  ///     <para>THE OLD VOCABULARY IS REFUSED BY NAME. A reviewer told to check 'every node' in a
  ///     'declared graph' looks for a node list that no longer exists, and reports the absence as
  ///     a finding against the author.</para></summary>
  [Fact]
  public async Task TheSkill_DescribesAScriptWhoseStepsAreItsCalls_AndAJournalAsItsRecord()
  {
    SkillDefinition skill = await LoadAsync();

    Assert.Contains("A workflow is a script, and its steps are its calls", skill.Body,
        StringComparison.Ordinal);
    Assert.Contains("The journal is the only record of what it did", skill.Body,
        StringComparison.Ordinal);
    Assert.Contains("value preview", skill.Body, StringComparison.Ordinal);
    // THE OLD VOCABULARY APPEARS ONLY WHERE IT IS REFUSED. 'There is no node list' is the
    // sentence a reviewer needs; 'every node states its criteria' is the one that sends it
    // looking for a list. So the phrases are checked, not the word.
    Assert.DoesNotContain("every node", skill.Body, StringComparison.OrdinalIgnoreCase);
    Assert.DoesNotContain("node action id", skill.Body, StringComparison.OrdinalIgnoreCase);
    Assert.DoesNotContain("YAML", skill.Body, StringComparison.OrdinalIgnoreCase);
    Assert.DoesNotContain("declares its nodes", skill.Body, StringComparison.OrdinalIgnoreCase);
    Assert.DoesNotContain("node states", skill.Body, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public async Task TheCitationRule_IsStated_AndAnUncitedFindingIsARedFlag()
  {
    // B5/D5: 'the plan is vague' cannot be acted on or audited; 'step 3 has no acceptance
    // criterion for requirement R2' can. The rule is enforced at write time by the record
    // (#216), so the skill has to state it or a conforming reviewer is refused.
    SkillDefinition skill = await LoadAsync();

    Assert.Contains("**Every finding cites a requirement id or a step id.**", skill.Body,
        StringComparison.Ordinal);
    Assert.Contains("**A finding with no citation.**", skill.Body, StringComparison.Ordinal);
  }

  [Fact]
  public async Task TheSkill_StatesWhatEachVerdictDoes_BecauseTheVerdictDecidesWhatHappensNext()
  {
    // B7/D7: a reviewer that does not know its verdict has consequences writes a verdict
    // shaped for a human instead of for the harness.
    SkillDefinition skill = await LoadAsync();

    Assert.Contains("The workflow is executed as written.", skill.Body, StringComparison.Ordinal);
    Assert.Contains("The workflow is revised against your findings and their citations", skill.Body,
        StringComparison.Ordinal);
    Assert.Contains("the conditions travel into the prompts the steps are handed off with", skill.Body,
        StringComparison.Ordinal);
  }

  [Fact]
  public async Task TheSkill_ForbidsFixingWhatItReviews()
  {
    // The review brief (#306) states this too, and the duplication is deliberate: the brief
    // is a seeded message a prune can evict, while the skill is loaded on demand.
    SkillDefinition skill = await LoadAsync();

    Assert.Contains("**Fixing what you review.**", skill.Body, StringComparison.Ordinal);
  }

  /// <summary>The rubric table's data rows, under the rubric heading, header and separator
  ///     excluded.</summary>
  private static string[] RubricRows(SkillDefinition skill)
  {
    const string heading = "## The rubric";
    int at = skill.Body.IndexOf(heading, StringComparison.Ordinal);
    Assert.True(at >= 0, "missing the rubric section");
    int next = skill.Body.IndexOf("\n## ", at + heading.Length, StringComparison.Ordinal);
    string section = next < 0 ? skill.Body[at..] : skill.Body[at..next];

    return [.. section.Split('\n')
        .Where(line => line.StartsWith("| ", StringComparison.Ordinal))
        .Select(line => line.Trim('|', ' '))
        .Where(cells => cells.Length > 0 && !cells.StartsWith("Dimension", StringComparison.Ordinal)
            && !cells.StartsWith("---", StringComparison.Ordinal))];
  }

  /// <summary>The first cell of every rubric data row - the dimension names, in order.</summary>
  private static string[] RubricDimensions(SkillDefinition skill)
      => [.. RubricRows(skill).Select(row => row.Split('|')[0].Trim())];

  /// <summary>The dimension names the output contract's scores block carries, in order.</summary>
  private static string[] ScoredDimensions(string contract)
  {
    string[] lines = contract.Split('\n');
    int start = Array.FindIndex(lines, line => line.StartsWith("scores:", StringComparison.Ordinal));
    Assert.True(start >= 0, "missing the scores line");
    int end = Array.FindIndex(lines, start, line => line.StartsWith("findings:", StringComparison.Ordinal));
    Assert.True(end > start, "missing the findings line after the scores block");

    return [.. lines[start..end]
        .Select(line => line.Trim())
        .Select(line => line.StartsWith("scores:", StringComparison.Ordinal)
            ? line["scores:".Length..].Trim()
            : line)
        .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0])];
  }

  /// <summary>The fenced <c>text</c> block under the output-contract heading, fences
  ///     excluded, so an assertion cannot be satisfied by prose in another section.</summary>
  private static string Contract(SkillDefinition skill)
  {
    const string heading = "## The output contract";
    int at = skill.Body.IndexOf(heading, StringComparison.Ordinal);
    Assert.True(at >= 0, "missing the output-contract section");
    int open = skill.Body.IndexOf("```text\n", at, StringComparison.Ordinal);
    Assert.True(open >= 0, "missing the fenced contract block");
    int start = open + "```text\n".Length;
    int close = skill.Body.IndexOf("\n```", start, StringComparison.Ordinal);
    Assert.True(close >= 0, "unclosed contract fence");
    return skill.Body[start..close];
  }
}
