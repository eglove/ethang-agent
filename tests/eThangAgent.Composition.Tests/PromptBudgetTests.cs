using eThangAgent.AgentDomain;
using eThangAgent.CapabilityDomain;
using eThangAgent.ModelDomain;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition.Tests;

/// <summary>The always-on system prompt is a budget, not a habit: every session pays for it
///     before the user's first word. This is the ratchet - it measures the prompt a real
///     composition builds and fails when it grows past the ceiling, so a new paragraph has to
///     displace an old one instead of quietly adding to every session.</summary>
[Trait("Category", "Process")]
public class PromptBudgetTests
{
  /// <summary>The ceiling in characters. Measured at 31,564 for the harness-authored prompt
  ///     (bootstrap, exec guide, action index, tools mapping, commit line, and the operating
  ///     guidance), after the guide, index, mapping and style were cut. Raise it only against a
  ///     cut of the same size.</summary>
  private const int Ceiling = 32000;

  private static string SessionPrompt()
  {
    AgentSettings settings = new(
        new OpenRouterSettings("sk-or-test", new Uri("https://openrouter.test")),
        new AgentRunOptions(null, 2));
    using TestAppDatabase db = TestAppDatabase.Create();
    using ServiceProvider services = new ServiceCollection()
        .AddEThangAgentCore(settings, Providers.OpenRouter,
            ModelConfig.Create("test/model", 512, 0.5f, 8192).Value!,
            new AgentHostOptions(FixedWorkspaceContext.ForPath("app"), new UnrootedPathResolver()),
            db.Database)
        .BuildServiceProvider();
    return services.GetRequiredService<ISystemPromptProvider>().Build();
  }

  [Fact]
  public void SessionPrompt_StaysUnderTheCeiling()
  {
    string prompt = SessionPrompt();

    Assert.True(prompt.Length <= Ceiling,
        $"the always-on system prompt is {prompt.Length} characters, over the {Ceiling}-character "
        + "ceiling. Cut what you added, or move it behind a skill or Tools.Describe.");
  }

  /// <summary>The index names what exists and leaves every parameter list and summary behind
  ///     Tools.List() and Tools.Describe(), so the detail cannot creep back into the prompt.</summary>
  [Fact]
  public void SessionPrompt_CarriesTheNameIndexNotTheActionDetail()
  {
    string prompt = SessionPrompt();

    Assert.Contains("## Available actions", prompt, StringComparison.Ordinal);
    Assert.Contains(CapabilityReferenceRenderer.DetailLine, prompt, StringComparison.Ordinal);
    Assert.DoesNotContain("startLine: Integer", prompt, StringComparison.Ordinal);
  }
}
