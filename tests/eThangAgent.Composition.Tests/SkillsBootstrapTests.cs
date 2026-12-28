using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;
using eThangAgent.ToolDomain;

namespace eThangAgent.Composition.Tests;

/// <summary>Ten contract cases for SkillsBootstrapPromptProvider: the output
/// renders the verbatim using-skills skill (frontmatter header + body) plus the
/// verbatim ethang-tools-mapping skill body — BOTH read from the skill catalog —
/// the selected commit-style guidance, and the already-active notice as a PLAIN
/// session contract: no emphasis tags anywhere. The always-on skill listing is a
/// separate provider; this one injects the contract skill, tools mapping, and
/// commit style. A
/// catalog missing a built-in skill is a packaging defect that throws.</summary>
public class SkillsBootstrapTests
{
  // Distinctive sentence lifted from the body of the embedded
  // src/eThangAgent.Skill.Domain/skills/using-skills/SKILL.md (the general session contract).
  private const string StableBodyPhrase =
      "current task is better than improvising the same procedure from scratch";

  private static string Build() =>
      new SkillsBootstrapPromptProvider(new EmbeddedSkillCatalog()).Build();

  [Fact]
  public void Build_ContainsNoExtremelyImportantEmphasisTags()
  {
    string output = Build();

    Assert.DoesNotContain("EXTREMELY_IMPORTANT", output, StringComparison.Ordinal);
  }

  [Fact]
  public void Build_ContainsVerbatimUsingSkillsSkill()
  {
    string output = Build();

    Assert.Contains("name: using-skills", output, StringComparison.Ordinal);
    Assert.Contains(StableBodyPhrase, output, StringComparison.Ordinal);
  }

  [Fact]
  public void Build_ContainsEveryMappingKey()
  {
    string output = Build();

    // Every mapping key names an action the harness HAS (issue #308). "spawn" used to be
    // in this list, and its removal is the point of the rewrite — a key that no longer
    // resolves would pin the staleness the mechanical guard exists to catch.
    foreach (string? key in new[]
             {
                     "read", "write", "edit", "exec",
                     "agent.launch", "workflow.start", "skill_view", "skill_list", "lsp",
                 })
    {
      Assert.Contains(key, output, StringComparison.Ordinal);
    }
  }

  [Fact]
  public void Build_MarksSkillAsAlreadyActive() => Assert.Contains("ALREADY ACTIVE", Build(), StringComparison.Ordinal);

  [Fact]
  public void Build_LeadsWithSkillsFrontmatter_AndEndsWithAlreadyActiveNotice()
  {
    string output = Build();

    Assert.StartsWith("---\nname: using-skills", Body(output), StringComparison.Ordinal);
    Assert.EndsWith("This bootstrap is injected once per session.", Body(output), StringComparison.Ordinal);
  }

  // The bootstrap is the harness's OWN text, and it used to arrive as an untitled run of
  // markdown directly above the user's session files - so a file's own H1 read as the
  // title of the harness text that preceded it. It now states what it is and where it
  // came from.
  [Fact]
  public void Build_IsDelimitedAsTheHarnessBootstrap()
  {
    string output = Build();

    Assert.StartsWith("<harness-bootstrap source=\"built in", output, StringComparison.Ordinal);
    Assert.EndsWith("</harness-bootstrap>", output.TrimEnd(), StringComparison.Ordinal);
    Assert.Contains("not a file in this workspace", output, StringComparison.Ordinal);
  }

  /// <summary>The section body: the text between the opening tag's line and the closing
  ///     tag, which is what the once-only structural assertions are about.</summary>
  private static string Body(string output)
  {
    int start = output.IndexOf('\n', StringComparison.Ordinal);
    int end = output.LastIndexOf("</harness-bootstrap>", StringComparison.Ordinal);
    return start < 0 || end <= start ? output : output[(start + 1)..end].TrimEnd();
  }

  [Fact]
  public void Build_CatalogMissingUsingSkills_ThrowsInvalidOperationException()
  {
    SkillsBootstrapPromptProvider provider = new(new CatalogWithoutBootstrapSkill());

    _ = Assert.Throws<InvalidOperationException>(provider.Build);
  }

  [Fact]
  public void Build_DefaultConventional_InjectsConventionalStyleSkill()
  {
    // No style provider wired (e.g. hosts without a preference store) — the
    // documented Conventional default applies.
    string output = Build();

    Assert.Contains("Conventional Commits", output, StringComparison.Ordinal);
    Assert.Contains("commit-style-conventional", output, StringComparison.Ordinal);
    // The style's RULES live in its skill, not in the always-on prompt: git_commit validates
    // every message and names the rule it refused.
    Assert.DoesNotContain("from the fixed set", output, StringComparison.Ordinal);
  }

  [Fact]
  public void Build_SelectedGitmoji_InjectsGitmojiStyleSkill()
  {
    SkillsBootstrapPromptProvider provider = new(
        new EmbeddedSkillCatalog(), new FixedStyle(CommitStyle.Gitmoji));

    string output = provider.Build();

    Assert.Contains("Gitmoji", output, StringComparison.Ordinal);
    Assert.Contains("commit-style-gitmoji", output, StringComparison.Ordinal);
  }

  [Fact]
  public void Build_SelectedStyle_NeverInjectsTheOtherStyleSkills()
  {
    SkillsBootstrapPromptProvider provider = new(
        new EmbeddedSkillCatalog(), new FixedStyle(CommitStyle.Gitmoji));

    string output = provider.Build();

    Assert.DoesNotContain("commit-style-conventional", output, StringComparison.Ordinal);
    Assert.DoesNotContain("the description stands alone", output, StringComparison.Ordinal);
  }


  [Fact]
  public void Build_MissingSelectedStyleSkill_ThrowsInvalidOperationException()
  {
    // A selected style whose built-in skill is absent is a packaging defect,
    // same rule as a missing using-skills.
    SkillsBootstrapPromptProvider provider = new(
        new CatalogWithoutBootstrapSkill(), new FixedStyle(CommitStyle.None));

    _ = Assert.Throws<InvalidOperationException>(provider.Build);
  }

  [Fact]
  public void Build_NamesTheHarnessOriginRepository()
  {
    string output = Build();

    Assert.Contains("Harness origin: ", output, StringComparison.Ordinal);
    Assert.Contains("https://github.com/eThang-Org/ethang-agent", output, StringComparison.Ordinal);
    Assert.Contains(HarnessOrigin.RepositoryUrl, output, StringComparison.Ordinal);
  }

  [Fact]
  public void Build_OriginNoticePrecedesTheAlreadyActiveNotice()
  {
    string output = Build();

    int origin = output.IndexOf("Harness origin: ", StringComparison.Ordinal);
    int notice = output.LastIndexOf("ALREADY ACTIVE", StringComparison.Ordinal);
    Assert.True(origin >= 0 && notice > origin);
  }

  private sealed class FixedStyle(CommitStyle style) : ICommitStyleProvider
  {
    public Task<Result<CommitStyle>> GetAsync(CancellationToken ct = default)
        => Task.FromResult(Result.Success(style));
  }

  private sealed class CatalogWithoutBootstrapSkill : ISkillCatalog
  {
    public Task<Result<IReadOnlyList<SkillDefinition>>> ListAsync(CancellationToken ct = default)
        => Task.FromResult(Result.Success<IReadOnlyList<SkillDefinition>>([]));

    public Task<Result<SkillDefinition>> GetAsync(string name, CancellationToken ct = default)
        => Task.FromResult(Result.Failure<SkillDefinition>(
            new DomainError("SkillNotFound",
                $"No built-in skill named '{name}'. Use skill_list to see available skills.")));
  }
}
