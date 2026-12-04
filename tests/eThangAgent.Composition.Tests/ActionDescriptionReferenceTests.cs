using eThangAgent.AgentDomain;
using eThangAgent.CapabilityDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SkillDomain;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition.Tests;

/// <summary>Every action reference a description makes must resolve on the LIVE surface.
///     <para>WHY THIS IS A GATE AND NOT CAREFUL WRITING: a description is the model's map of
///     the machinery, so a stale one is worse than none - the model calls the action it was
///     told about, gets an error, and spends iterations rediscovering a surface that moved.
///     Hand-written assertions cannot hold this line: each retired action needed its own
///     literal, and the literals are exactly what goes stale. This test keeps no copy of the
///     surface, so it has nothing to fall out of date with.</para>
///     <para>IT READS THE COMPOSED REGISTRY, so an action retired anywhere in the harness is
///     caught in every description that still names it - including descriptions written after
///     this test.</para></summary>
[Trait("Category", "Process")]
public class ActionDescriptionReferenceTests
{
  [Fact]
  public void EveryReferenceInAnActionDescription_ResolvesOnTheLiveSurface()
  {
    LiveSurface live = LiveSurface.Load();

    List<string> findings = [];
    int examined = 0;
    foreach ((string key, string text) in live.Descriptions)
    {
      examined += live.Surface.ReferenceCount(text);
      findings.AddRange(SkillToolReferenceScanner.Scan(key, text, live.Surface)
          .Select(f => f.Skill + ": " + f.Reference + " - " + f.Reason));
    }

    Assert.True(findings.Count == 0,
        "a model-facing description names an action that does not resolve:" + Environment.NewLine
        + string.Join(Environment.NewLine, findings));

    // NON-VACUITY: a scan that examined no reference passes no matter what the descriptions
    // say, which is how a guard over an empty corpus fails silently. The surface documents
    // itself, so the scan must have seen references.
    Assert.True(examined > 0, "the scan examined no action reference - the guard is inspecting nothing.");
  }

  /// <summary>The control: the same scan, over text naming a RETIRED action, must report it.
  ///     Without this the test above is satisfied by a scanner that never matches, so a green
  ///     run would prove nothing about stale references.</summary>
  [Fact]
  public void Scan_ReportsATextThatNamesARetiredAction()
  {
    LiveSurface live = LiveSurface.Load();

    SkillToolReferenceFinding finding = Assert.Single(SkillToolReferenceScanner.Scan(
        "probe", "steer the child with agent.send, then read agent.status.", live.Surface));

    Assert.Equal("agent.send", finding.Reference);
  }

  /// <summary>The composed registry, projected into the shape the scanner checks against, with
  ///     every action's model-facing text keyed the way a finding is labelled.</summary>
  private sealed record LiveSurface(SkillToolSurface Surface, IReadOnlyDictionary<string, string> Descriptions)
  {
    public static LiveSurface Load()
    {
      using TestAppDatabase db = TestAppDatabase.Create();
      AgentSettings settings = new(
          new OpenRouterSettings("sk-or-test", new Uri("https://openrouter.test")),
          new AgentRunOptions(null, 2));
      using ServiceProvider services = new ServiceCollection()
          .AddEThangAgentCore(settings, Providers.OpenRouter,
              ModelConfig.Create("test/model", 512, 0.5f, 8192).Value!,
              new AgentHostOptions(
                  FixedWorkspaceContext.ForPath("app"), new UnrootedPathResolver()), db.Database)
          .BuildServiceProvider();
      ICapabilityRegistry registry = services.GetRequiredService<Func<ICapabilityRegistry>>()();

      return new LiveSurface(
          new SkillToolSurface([.. registry.Providers.Select(provider => new SkillToolProvider(
              provider.Id, [.. provider.Actions.Select(action => action.Name)]))]),
          registry.Providers
              .SelectMany(provider => provider.Actions.Select(action =>
                  (Key: provider.Id + "." + action.Name,
                   Text: action.Summary + "\n" + action.Description)))
              .ToDictionary(entry => entry.Key, entry => entry.Text, StringComparer.Ordinal));
    }
  }
}
