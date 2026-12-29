using CsCheck;
using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Capability.Domain.Tests;

/// <summary>Property tests for the tool search: every action is findable by its own name and by
///     each declared keyword, the search is case-insensitive, and arbitrary query text never
///     escapes the search as an exception.</summary>
[Trait("Category", "Property")]
public class CapabilitySearchPropertyTests
{
  private static readonly Gen<string> GenWord = Gen.String[Gen.Char['a', 'z'], 1, 10];

  private static readonly Gen<char> GenQueryChar = Gen.OneOf(
      Gen.Char['a', 'z'], Gen.Char['A', 'Z'], Gen.Char['0', '9'],
      Gen.Const(' '), Gen.Const('_'), Gen.Const('-'));

  private static readonly Gen<string> GenQuery = Gen.String[GenQueryChar, 0, 24];

  private static FixedRegistry One(ActionDescriptor action) =>
      new([new ProviderCapabilities("agent", [action])]);

  private static readonly Gen<ActionDescriptor> GenAction =
      from name in GenWord
      from kind in Gen.Int[0, 3]
      from keyword in GenWord
      select new ActionDescriptor(
          name + "_" + kind.ToString(System.Globalization.CultureInfo.InvariantCulture),
          "Does things.",
          "unrelated filler text",
          [new ActionParameter("arg", "Text", "A parameter.")],
          Keywords: [keyword, name + " task"]);

  [Fact]
  public void Find_EveryAction_IsFoundByItsOwnName()
      => GenAction.Sample(action =>
      {
        IReadOnlyList<CapabilitySearchMatch> matches = CapabilitySearch.Find(One(action), action.Name);

        Assert.Contains(matches, m => m.Action.Name == action.Name && m.AllTokensMatched);
        Assert.Equal(action.Name, matches[0].Action.Name);
      });

  [Fact]
  public void Find_EveryDeclaredKeyword_FindsTheAction()
      => GenAction.Sample(action =>
      {
        foreach (string keyword in action.Keywords)
        {
          IReadOnlyList<CapabilitySearchMatch> matches = CapabilitySearch.Find(One(action), keyword);

          Assert.Contains(matches, m => m.Action.Name == action.Name && m.AllTokensMatched);
        }
      });

  [Fact]
  public void Find_IsCaseInsensitive_ForAnyQuery()
      => GenQuery.Sample(query =>
      {
        ActionDescriptor action = new("grep", "Search text files.", "Finds lines.", [],
            Keywords: ["text search"]);
        ICapabilityRegistry registry = One(action);
        bool hasToken = query.Any(char.IsAsciiLetterOrDigit);
        if (!hasToken)
        {
          return;
        }

        IReadOnlyList<string> lower = [.. CapabilitySearch.Find(registry, query).Select(m => m.Action.Name)];
        IReadOnlyList<string> upper = [.. CapabilitySearch.Find(registry, query.ToUpperInvariant()).Select(m => m.Action.Name)];

        Assert.Equal(lower, upper);
      });

  [Fact]
  public void Find_ArbitraryQueryText_ReturnsBoundedDeterministicResults()
      => GenQuery.Sample(query =>
      {
        ICapabilityRegistry registry = One(
            new ActionDescriptor("grep", "Search text files.", "Finds lines.", []));
        if (!query.Any(char.IsAsciiLetterOrDigit))
        {
          return;
        }

        IReadOnlyList<CapabilitySearchMatch> matches = CapabilitySearch.Find(registry, query, limit: 4);

        Assert.True(matches.Count <= 4);
        Assert.Equal(
            [.. matches.Select(m => m.Action.Name)],
            [.. CapabilitySearch.Find(registry, query, limit: 4).Select(m => m.Action.Name)]);
        Assert.Equal(matches.Count, matches.Select(m => m.Action.Name).Distinct(StringComparer.Ordinal).Count());
      });

  private sealed class FixedRegistry(IReadOnlyList<ProviderCapabilities> providers) : ICapabilityRegistry
  {
    public IReadOnlyList<ProviderCapabilities> Providers { get; } = providers;

    public Result<ResolvedCapability> Resolve(string nameOrRef)
        => Result.Failure<ResolvedCapability>(new DomainError("UnknownAction", "stub"));

    public Task<CapabilityInvocationResult> InvokeAsync(
        ResolvedCapability capability, string jsonArguments, CancellationToken ct = default)
        => Task.FromResult(CapabilityInvocationResult.Fail("stub"));
  }
}
