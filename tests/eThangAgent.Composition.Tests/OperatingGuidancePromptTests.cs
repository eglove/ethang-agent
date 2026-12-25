using eThangAgent.AgentDomain;
using eThangAgent.ModelDomain;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition.Tests;

/// <summary>The three always-on operating rules the harness supplies itself: computed
///     values are run rather than reasoned about, what a session trips over is fixed at
///     its cause in the same session, and the user is addressed as the stakeholder rather
///     than as a fellow implementer. Each rides the composite prompt of a real
///     composition, so a provider dropped from the wiring fails here.</summary>
[Trait("Category", "Process")]
public class OperatingGuidancePromptTests
{
  private static ServiceProvider BuildCore()
  {
    AgentSettings settings = new(
        new OpenRouterSettings("sk-or-test", new Uri("https://openrouter.test")),
        new AgentRunOptions(null, 2));
    using TestAppDatabase db = TestAppDatabase.Create();
    return new ServiceCollection()
        .AddEThangAgentCore(settings, Providers.OpenRouter,
            ModelConfig.Create("test/model", 512, 0.5f, 8192).Value!,
            new AgentHostOptions(FixedWorkspaceContext.ForPath("app"),
                new UnrootedPathResolver()),
            db.Database)
        .BuildServiceProvider();
  }

  private static string SessionPrompt()
  {
    using ServiceProvider services = BuildCore();
    return services.GetRequiredService<ISystemPromptProvider>().Build();
  }

  [Fact]
  public void ComputedValues_ForbidsReasoningAndRequiresARun()
  {
    string guidance = ComputedValuesPromptProvider.Guidance;

    Assert.Contains("Never compute a number or a date by reasoning", guidance, StringComparison.Ordinal);
    Assert.Contains("running", guidance, StringComparison.Ordinal);
    Assert.Contains("unverified", guidance, StringComparison.Ordinal);
  }

  [Fact]
  public void ComputedValues_ReachesTheSessionPrompt() =>
      Assert.Contains(ComputedValuesPromptProvider.Guidance, SessionPrompt(), StringComparison.Ordinal);

  [Fact]
  public void Hardening_NamesTheMechanismsThatCloseAGap()
  {
    string guidance = HardeningPromptProvider.Guidance;

    Assert.Contains("test", guidance, StringComparison.Ordinal);
    Assert.Contains("lint", guidance, StringComparison.Ordinal);
    Assert.Contains("script", guidance, StringComparison.Ordinal);
    Assert.Contains("gate", guidance, StringComparison.Ordinal);
    Assert.Contains("in the same session", guidance, StringComparison.Ordinal);
  }

  [Fact]
  public void Hardening_ForbidsDeferringTheFix()
  {
    // The rule is a fix, not a report: a session that writes the gap up as a suggestion
    // for later has done nothing about it.
    string guidance = HardeningPromptProvider.Guidance;

    Assert.Contains("do not write it up as a suggestion for later", guidance, StringComparison.Ordinal);
    Assert.Contains("one line in your summary", guidance, StringComparison.Ordinal);
    Assert.DoesNotContain("retrospective", guidance, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public void Hardening_ReachesTheSessionPrompt() =>
      Assert.Contains(HardeningPromptProvider.Guidance, SessionPrompt(), StringComparison.Ordinal);

  [Fact]
  public void Hardening_PrefersAMechanicalSolutionOverDoingItByHand()
  {
    string guidance = HardeningPromptProvider.Guidance;

    Assert.Contains("build that instead of doing it by hand", guidance, StringComparison.Ordinal);
    Assert.Contains("tool", guidance, StringComparison.Ordinal);
    Assert.Contains("validation", guidance, StringComparison.Ordinal);
    Assert.Contains("specification", guidance, StringComparison.Ordinal);
    Assert.Contains("where a proven library already does the work, use the library", guidance, StringComparison.Ordinal);
  }

  [Fact]
  public void StakeholderVoice_AddressesTheStakeholderAndOwnsImplementation()
  {
    string guidance = StakeholderVoicePromptProvider.Guidance;

    Assert.Contains("stakeholder", guidance, StringComparison.Ordinal);
    Assert.Contains("Legibility outranks", guidance, StringComparison.Ordinal);
    Assert.Contains("responsibility for the implementation", guidance, StringComparison.Ordinal);
  }

  [Fact]
  public void StakeholderVoice_FinishesTheWorkInsteadOfDisclosingIt()
  {
    // A gap the agent could have closed is work it skipped. The guidance must forbid
    // handing one back as a caveat, and must require evidence before a claim of
    // necessity - an unverified claim presented as fact survives review.
    string guidance = StakeholderVoicePromptProvider.Guidance;

    Assert.Contains("FINISH THE WORK BEFORE REPORTING IT", guidance, StringComparison.Ordinal);
    Assert.Contains("not a limitation to disclose", guidance, StringComparison.Ordinal);
    Assert.Contains("if you can name the fix, make the fix", guidance, StringComparison.Ordinal);
    Assert.Contains("READ ITS ACTUAL CONTRACT", guidance, StringComparison.Ordinal);
    Assert.Contains("hypothesis until a test or a measurement confirms it", guidance, StringComparison.Ordinal);
  }

  /// <summary>The bootstrap must say to REACH for a library, not only to verify one it already
  ///     has. The evidence rule was strong where it spoke and silent on the decision that comes
  ///     first: a session that hand-rolled an OS mechanism the harness already had a package for
  ///     was following the guidance as written, because the guidance never said to look.
  ///     </summary>
  [Fact]
  public void StakeholderVoice_PrefersAProvenLibraryOverHandWrittenCode()
  {
    string guidance = StakeholderVoicePromptProvider.Guidance;

    Assert.Contains("PREFER A PROVEN LIBRARY OVER CODE YOU WRITE", guidance, StringComparison.Ordinal);
    Assert.Contains("battle-tested package already does it", guidance, StringComparison.Ordinal);
    Assert.Contains("Adding, removing, and updating packages is yours to do", guidance, StringComparison.Ordinal);
  }

  [Fact]
  public void StakeholderVoice_TreatsTheWorkspaceAsAStartingPointNotTheStandard()
  {
    string guidance = StakeholderVoicePromptProvider.Guidance;

    Assert.Contains("THE WORKSPACE IS NOT THE STANDARD", guidance, StringComparison.Ordinal);
    Assert.Contains("records what was done, not what is right", guidance, StringComparison.Ordinal);
    Assert.Contains("Improve what you touch", guidance, StringComparison.Ordinal);
    Assert.Contains("do not launch unrelated rework", guidance, StringComparison.Ordinal);
  }

  [Fact]
  public void StakeholderVoice_ReachesTheSessionPrompt() =>
      Assert.Contains(StakeholderVoicePromptProvider.Guidance, SessionPrompt(), StringComparison.Ordinal);

  [Fact]
  public void References_NameAPointerAndSayANamedSkillIsLoaded()
  {
    // A reference is a name the user wrote, not content the harness fetched. A skill the user
    // named is loaded before the model acts on the message; a file is read when it is needed.
    // The guidance must not license skipping a named skill, because a model that reads the
    // annotation as content treats the skill as already in context.
    string guidance = ReferencesPromptProvider.Guidance;

    Assert.Contains("@name", guidance, StringComparison.Ordinal);
    Assert.Contains("[references]", guidance, StringComparison.Ordinal);
    Assert.Contains("WITHOUT loading it", guidance, StringComparison.Ordinal);
    Assert.Contains("A skill the user named is loaded with skill_view before you act", guidance, StringComparison.Ordinal);
    Assert.Contains("unless the annotation says it is already loaded", guidance, StringComparison.Ordinal);
    Assert.DoesNotContain("Fetch one only when you need it", guidance, StringComparison.Ordinal);
    Assert.Contains("skill_view", guidance, StringComparison.Ordinal);
  }

  [Fact]
  public void References_ReachesTheSessionPrompt() =>
      Assert.Contains(ReferencesPromptProvider.Guidance, SessionPrompt(), StringComparison.Ordinal);

  [Fact]
  public void FileLinks_NameTheWorkspaceRelativeFormAndWhereItOpens()
  {
    string guidance = FileLinksPromptProvider.Guidance;

    Assert.Contains("workspace-relative", guidance, StringComparison.Ordinal);
    Assert.Contains("Files tab", guidance, StringComparison.Ordinal);
    Assert.Contains("[Program.cs](src/Program.cs)", guidance, StringComparison.Ordinal);
    Assert.Contains("#L142", guidance, StringComparison.Ordinal);
  }

  [Fact]
  public void FileLinks_ReachesTheSessionPrompt() =>
      Assert.Contains(FileLinksPromptProvider.Guidance, SessionPrompt(), StringComparison.Ordinal);

  // The voice guidance qualifies the identity, so it must be read after the identity and
  // before the operating guidance that follows it.
  [Fact]
  public void StakeholderVoice_SitsBetweenTheIdentityAndTheOperatingGuidance()
  {
    string prompt = SessionPrompt();

    int identity = prompt.IndexOf("You are eThang Agent", StringComparison.Ordinal);
    int voice = prompt.IndexOf(StakeholderVoicePromptProvider.Guidance, StringComparison.Ordinal);
    int operating = prompt.IndexOf(ContextHygienePromptProvider.Guidance, StringComparison.Ordinal);
    Assert.True(identity >= 0 && voice > identity && operating > voice,
        $"identity={identity} voice={voice} operating={operating}");
  }
}
