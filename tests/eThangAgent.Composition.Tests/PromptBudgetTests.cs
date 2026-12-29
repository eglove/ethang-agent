using eThangAgent.AgentDomain;
using eThangAgent.ModelDomain;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition.Tests;

/// <summary>The always-on system prompt is a budget, not a habit: every session pays for it
///     before the user's first word. This is the ratchet - it measures the prompt a real
///     composition builds and fails when it grows past the ceiling, so a new paragraph has to
///     displace an old one instead of quietly adding to every session. The tool instructions
///     and action index moved behind Tools.Search, Tools.Describe and the exec-guide skill, so
///     the ceiling ratchets down with them and the prompt carries no per-action detail.</summary>
[Trait("Category", "Process")]
public class PromptBudgetTests
{
  /// <summary>The ceiling in characters. Measured at 9,449 for the harness-authored prompt
  ///     (bootstrap, compact exec contract, commit line, and the operating guidance) after
  ///     the exec guide and the action index moved behind Tools.Search/Describe and the
  ///     exec-guide skill; raise it only against a cut of the same size.</summary>
  private const int Ceiling = 9500;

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

  /// <summary>The prompt carries the compact exec contract and the discovery route; the action
  ///     index and the long-form guide live behind Tools.Search, Tools.Describe and the
  ///     exec-guide skill, so neither can creep back into the prompt.</summary>
  [Fact]
  public void SessionPrompt_CarriesTheSearchRoute_NotTheActionIndexOrLongGuide()
  {
    string prompt = SessionPrompt();

    Assert.Contains("Tools.Search(", prompt, StringComparison.Ordinal);
    Assert.Contains("Tools.Describe(", prompt, StringComparison.Ordinal);
    Assert.Contains("exec-guide", prompt, StringComparison.Ordinal);
    Assert.DoesNotContain("## Available actions", prompt, StringComparison.Ordinal);
    Assert.DoesNotContain("startLine: Integer", prompt, StringComparison.Ordinal);
    Assert.DoesNotContain("### How an agent comes into existence", prompt, StringComparison.Ordinal);
    Assert.DoesNotContain("ethang-tools-mapping", prompt, StringComparison.Ordinal);
  }
}
