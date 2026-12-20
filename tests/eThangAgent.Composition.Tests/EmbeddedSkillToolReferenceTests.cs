using System.Text.RegularExpressions;
using eThangAgent.AgentDomain;
using eThangAgent.CapabilityDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SkillDomain;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition.Tests;

/// <summary>THE MECHANICAL GUARD (issue #308 amendment): no embedded skill may name a tool the
///     harness does not have.
///     <para>WHY THIS IS A TEST AND NOT A NOTE IN A SKILL: a stale skill is worse than a missing
///     one, because the model acts on it confidently. These skills have been rewritten by hand
///     three times and drifted again each time - the last drift left <c>EthangToolsMapping.md</c>
///     teaching a spawn-and-wait surface that no longer existed. A hand-maintained list cannot
///     keep up; this reads the LIVE capability registry, so there is no copy to fall out of
///     date.</para>
///     <para>THE SURFACE IS PROJECTED FROM THE REGISTRY ON EVERY RUN, never written down. The
///     Skill Domain references no Capability Domain, so the projection happens here, where both
///     are reachable - and a provider that is added, renamed or retired changes the surface the
///     same day without anyone editing a list.</para>
///     <para>THE SCANNER'S OWN RULES ARE PINNED in the Skill Domain's tests; this file pins that
///     the REAL corpus passes against the REAL surface, which is the only assertion that can
///     catch a skill going stale.</para></summary>
[Trait("Category", "Process")]
public class EmbeddedSkillToolReferenceTests
{
  private static ServiceProvider Build()
  {
    using TestAppDatabase db = TestAppDatabase.Create();
    AgentSettings settings = new(
        new OpenRouterSettings("sk-or-test", new Uri("https://openrouter.test")),
        new AgentRunOptions(null, 2));
    return new ServiceCollection()
        .AddEThangAgentCore(settings, Providers.OpenRouter,
            ModelConfig.Create("test/model", 512, 0.5f, 8192).Value!,
            new AgentHostOptions(
                FixedWorkspaceContext.ForPath("app"), new UnrootedPathResolver()), db.Database)
        .BuildServiceProvider();
  }

  /// <summary>The live registry, projected into the shape the scanner checks against.
  ///     <para>A provider is its id and its action names, and nothing else: the guard's
  ///     question is whether a name resolves, so the surface carries exactly what answers it.
  ///     </para></summary>
  /// <param name="registry">The live registry.</param>
  private static SkillToolSurface SurfaceOf(ICapabilityRegistry registry) =>
      new([.. registry.Providers.Select(provider => new SkillToolProvider(
          provider.Id, [.. provider.Actions.Select(action => action.Name)]))]);

  /// <summary>Every embedded skill's every tool reference resolves on the live surface.</summary>
  [Fact]
  public async Task No_Embedded_Skill_Names_A_Tool_The_Harness_Does_Not_Have()
  {
    using ServiceProvider services = Build();
    SkillToolSurface surface = SurfaceOf(services.GetRequiredService<ICapabilityRegistry>());

    IReadOnlyList<SkillDefinition> skills =
        (await new EmbeddedSkillCatalog().ListAsync(TestContext.Current.CancellationToken))
        .Value!;
    Assert.NotEmpty(skills);

    List<SkillToolReferenceFinding> findings = [];
    foreach (SkillDefinition skill in skills)
    {
      findings.AddRange(SkillToolReferenceScanner.Scan(skill.Name, skill.Body, surface));
    }

    Assert.True(findings.Count == 0, Describe(findings));
  }

  /// <summary>The check is not vacuous: the corpus really does carry resolvable references,
  ///     and the scanner really does read them. Without this a corpus that lost every
  ///     reference - or a scanner that stopped matching - would pass silently.</summary>
  [Fact]
  public async Task The_Corpus_Actually_Carries_Resolvable_References()
  {
    using ServiceProvider services = Build();
    SkillToolSurface surface = SurfaceOf(services.GetRequiredService<ICapabilityRegistry>());

    IReadOnlyList<SkillDefinition> skills =
        (await new EmbeddedSkillCatalog().ListAsync(TestContext.Current.CancellationToken))
        .Value!;

    int resolvable = skills.Sum(skill => CountReferences(skill.Body, surface.ProviderIds()));

    Assert.True(resolvable >= 5,
        $"enumeration is vacuous: only {resolvable} dotted action reference(s) found across " +
        $"{skills.Count} skill(s). The scanner or the corpus is broken.");
  }

  /// <summary>The guard FAILS a retired action. This is the #316 survival test: it removes one
  ///     real action from the surface and asserts the corpus check would then report it.
  ///     <para>Written as a scanner-level assertion rather than by mutating the registry,
  ///     because the registry is immutable by design - and the property being pinned is the
  ///     scanner's, not the registry's.</para></summary>
  [Fact]
  public void A_Retired_Action_Is_Reported_Rather_Than_Ignored()
  {
    // workflow.start is real today; the surface below deliberately omits it, which is what a
    // retirement looks like from the scanner's side.
    const string body = "Begin the run: workflow.start id=1";
    SkillToolSurface surface = new([new SkillToolProvider("workflow", ["create", "show"])]);

    SkillToolReferenceFinding finding = Assert.Single(
        SkillToolReferenceScanner.Scan("sample", body, surface));

    Assert.Equal("workflow.start", finding.Reference);
    Assert.Equal(1, finding.Line);
    Assert.Contains("no action 'start'", finding.Reason, StringComparison.Ordinal);
  }

  /// <summary>A reference into a RETIRED provider is reported even though the registry has no
  ///     entry to compare it against. Without this, deleting a provider would silently bless every
  ///     skill that still names it - the provider stops being 'known', so the dotted check skips
  ///     it, and the corpus passes while teaching a surface that does not exist.</summary>
  [Fact]
  public void A_Reference_Into_A_Retired_Provider_Is_Reported()
  {
    const string body = "Save it: plan.create name=x";
    SkillToolSurface surface = new([new SkillToolProvider("workflow", ["create", "show"])]);

    SkillToolReferenceFinding finding = Assert.Single(
        SkillToolReferenceScanner.Scan("sample", body, surface));

    Assert.Equal("plan.create", finding.Reference);
    Assert.Contains("retired", finding.Reason, StringComparison.Ordinal);
    Assert.Equal("workflow.create", finding.Suggestion);
  }

  /// <summary>THE CHECK READS THE REGISTRY RATHER THAN A LIST. A provider registered at runtime
  ///     is on the surface its skills are checked against, so an action nobody hardcoded passes
  ///     and a name the harness does not have fails. This is the acceptance criterion that keeps
  ///     the guard from becoming the defect it exists to catch.</summary>
  [Fact]
  public void A_Skill_Naming_A_Newly_Registered_Action_Passes_And_A_Misspelled_One_Does_Not()
  {
    // A provider that exists only here: the registry is built from it, and the surface is
    // projected from that registry exactly as the corpus check projects the real one.
    CapabilityRegistry registry = CapabilityRegistry.Create([new FakeProvider("invented",
        [new ActionDescriptor("invent_thing", "Invent one thing.", "Invent one thing, at length.", [], [])])]);
    SkillToolSurface surface = SurfaceOf(registry);

    Assert.Empty(SkillToolReferenceScanner.Scan("sample", "invented.invent_thing now", surface));

    SkillToolReferenceFinding finding = Assert.Single(
        SkillToolReferenceScanner.Scan("sample", "invented.invent_thng now", surface));
    Assert.Equal("invented.invent_thing", finding.Suggestion);
  }

  /// <summary>A capability provider that exists only for one test, so the surface it is projected
  ///     into cannot be a copy of the real one.</summary>
  private sealed class FakeProvider(string id, IReadOnlyList<ActionDescriptor> actions)
      : ICapabilityProvider
  {
    public string Id { get; } = id;

    public IReadOnlyList<ActionDescriptor> Actions { get; } = actions;

    public Task<CapabilityInvocationResult> InvokeAsync(string actionName, string jsonArguments,
        CancellationToken ct = default) =>
        Task.FromResult(CapabilityInvocationResult.Ok("nothing to do"));
  }

  private static int CountReferences(string body, IReadOnlyList<string> providers)
  {
    int count = 0;
    foreach (string provider in providers)
    {
      count += Regex.Count(body, Regex.Escape(provider) + @"\.[a-z]");
    }

    return count;
  }

  private static string Describe(List<SkillToolReferenceFinding> findings) =>
      findings.Count == 0
          ? "no findings"
          : $"{findings.Count} stale tool reference(s) in the embedded skills:" + Environment.NewLine +
            string.Join(Environment.NewLine,
                findings.Select(f => $"  {f.Skill}:{f.Line} - {f.Reference}: {f.Reason}"));
}
