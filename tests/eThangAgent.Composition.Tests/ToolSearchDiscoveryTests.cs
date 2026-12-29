using eThangAgent.AgentDomain;
using eThangAgent.CapabilityDomain;
using eThangAgent.ModelDomain;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition.Tests;

/// <summary>The tool search is the model's discovery surface, so it is only as good as the live
///     registry behind it: every action must declare search keywords, must rank first for its
///     own name, and must be found by each keyword it declares. These guards read the COMPOSED
///     surface so a new tool with no keywords fails here rather than going unfound in a session.</summary>
[Trait("Category", "Process")]
public class ToolSearchDiscoveryTests
{
  private static ServiceProvider Build()
  {
    using TestAppDatabase db = TestAppDatabase.Create();
    AgentSettings settings = new(
        new OpenRouterSettings("sk-or-test", new Uri("https://openrouter.test")),
        new AgentRunOptions(null, 2),
        ComputerUse: true);
    return new ServiceCollection()
        .AddEThangAgentCore(settings, Providers.OpenRouter,
            ModelConfig.Create("test/model", 512, 0.5f, 8192).Value!,
            new AgentHostOptions(
                FixedWorkspaceContext.ForPath("app"), new UnrootedPathResolver()), db.Database)
        .BuildServiceProvider();
  }

  private static ICapabilityRegistry Registry(ServiceProvider services) =>
      services.GetRequiredService<Func<ICapabilityRegistry>>()();

  [Fact]
  public void EveryAction_DeclaresAtLeastOneKeyword()
  {
    using ServiceProvider services = Build();
    ICapabilityRegistry registry = Registry(services);
    IReadOnlyList<ActionDescriptor> actions = [.. registry.Providers.SelectMany(p => p.Actions)];

    Assert.True(actions.Count > 20,
        $"enumeration is vacuous: only {actions.Count} action(s) discovered.");

    List<string> missing = [.. actions
        .Where(a => a.Keywords.Count == 0)
        .Select(a => a.Name)
        .Order(StringComparer.Ordinal)];

    Assert.True(missing.Count == 0,
        "actions declaring no search keywords (Tools.Search cannot find them by task word): "
        + string.Join(", ", missing));
  }

  [Fact]
  public void EveryAction_IsTheFirstHitForItsOwnName()
  {
    using ServiceProvider services = Build();
    ICapabilityRegistry registry = Registry(services);
    IReadOnlyList<ActionDescriptor> actions = [.. registry.Providers.SelectMany(p => p.Actions)];

    Assert.True(actions.Count > 20,
        $"enumeration is vacuous: only {actions.Count} action(s) discovered.");

    List<string> wrong = [];
    foreach (ActionDescriptor action in actions)
    {
      IReadOnlyList<CapabilitySearchMatch> matches = CapabilitySearch.Find(registry, action.Name);
      string? first = matches.Count > 0 ? matches[0].Action.Name : null;
      if (first != action.Name)
      {
        wrong.Add($"{action.Name} -> {first ?? "(no match)"}");
      }
    }

    Assert.True(wrong.Count == 0,
        "actions that do not rank first for their own name: " + string.Join("; ", wrong));
  }

  [Fact]
  public void EveryDeclaredKeyword_FindsItsAction()
  {
    using ServiceProvider services = Build();
    ICapabilityRegistry registry = Registry(services);
    IReadOnlyList<ActionDescriptor> actions = [.. registry.Providers.SelectMany(p => p.Actions)];

    Assert.True(actions.Count > 20,
        $"enumeration is vacuous: only {actions.Count} action(s) discovered.");

    List<string> unfound = [];
    foreach (ActionDescriptor action in actions)
    {
      foreach (string keyword in action.Keywords)
      {
        IReadOnlyList<CapabilitySearchMatch> matches = CapabilitySearch.Find(registry, keyword);
        if (!matches.Any(m => m.Action.Name == action.Name && m.AllTokensMatched))
        {
          unfound.Add($"{keyword} -> {action.Name}");
        }
      }
    }

    Assert.True(unfound.Count == 0,
        "declared keywords that do not surface their own action: " + string.Join("; ", unfound));
  }

  [Fact]
  public void Render_ListsMatchingActionsWithSummaryOnly()
  {
    using ServiceProvider services = Build();
    ICapabilityRegistry registry = Registry(services);

    string text = CapabilitySearch.Render(registry, "read a file");

    Assert.Contains("read — ", text, StringComparison.Ordinal);
    Assert.Contains(CapabilitySearch.DescribeHint, text, StringComparison.Ordinal);
    Assert.True(text.Length < 1200, $"search output is {text.Length} characters; it must stay a short list.");
  }
}
