using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Capability.Domain.Tests;

public class CapabilitySearchTests
{
  private static ActionDescriptor Action(string name, string summary = "sum",
      string description = "desc", IReadOnlyList<ActionParameter>? parameters = null,
      IReadOnlyList<string>? keywords = null) =>
      new(name, summary, description, parameters ?? [], Keywords: keywords);

  private static StubRegistry One(string providerId, params ActionDescriptor[] actions) =>
      new(new ProviderCapabilities(providerId, actions));

  [Fact]
  public void Find_KeywordMatch_SurfacesActionWhoseTextNeverSaysTheQueryWord()
  {
    ICapabilityRegistry registry = One("agent",
        Action("edit", "Replace exact text in a file.", "Apply hunks atomically.",
            keywords: ["delete file", "remove lines"]),
        Action("read", "Read a range of lines.", "Reads text.", keywords: ["view"]));

    CapabilitySearchMatch match = Assert.Single(CapabilitySearch.Find(registry, "delete"));

    Assert.Equal("edit", match.Action.Name);
    Assert.Equal("agent", match.ProviderId);
    Assert.True(match.AllTokensMatched);
  }

  [Fact]
  public void Find_WholeKeywordPhrase_RanksAboveASingleTokenHit()
  {
    ICapabilityRegistry registry = One("git",
        Action("branch_list", "List branches.", "Lists branch names."),
        Action("worktree", "Manage worktrees.", "Create a work tree.",
            keywords: ["git status", "branch"]));

    IReadOnlyList<CapabilitySearchMatch> matches = CapabilitySearch.Find(registry, "git status");

    Assert.Equal(2, matches.Count);
    Assert.Equal("worktree", matches[0].Action.Name);
    Assert.True(matches[0].AllTokensMatched);
    Assert.False(matches[1].AllTokensMatched);
  }

  [Fact]
  public void Find_NameMatch_OutranksADescriptionMention()
  {
    ICapabilityRegistry registry = One("agent",
        Action("finder", "Walk a directory.", "Ingest and grep content."),
        Action("grep", "Search text.", "Find matching lines."));

    IReadOnlyList<CapabilitySearchMatch> matches = CapabilitySearch.Find(registry, "grep");

    Assert.Equal("grep", matches[0].Action.Name);
    Assert.Equal("finder", matches[1].Action.Name);
  }

  [Fact]
  public void Find_IsCaseInsensitive()
  {
    ICapabilityRegistry registry = One("agent",
        Action("grep", "Search text files.", "Finds lines."));

    IReadOnlyList<string> lower = [.. CapabilitySearch.Find(registry, "search files").Select(m => m.Action.Name)];
    IReadOnlyList<string> upper = [.. CapabilitySearch.Find(registry, "SEARCH FILES").Select(m => m.Action.Name)];

    Assert.Equal(lower, upper);
    Assert.NotEmpty(lower);
  }

  [Fact]
  public void Find_MultiTokenQuery_RanksFullMatchesAbovePartialMatches()
  {
    ICapabilityRegistry registry = One("agent",
        Action("shell", "Run a command line.", "Spawn a process.", keywords: ["run"]),
        Action("test_runner", "Run tests.", "Runs the suite."));

    IReadOnlyList<CapabilitySearchMatch> matches = CapabilitySearch.Find(registry, "run tests");

    Assert.Equal("test_runner", matches[0].Action.Name);
    Assert.True(matches[0].AllTokensMatched);
    CapabilitySearchMatch partial = matches[1];
    Assert.Equal("shell", partial.Action.Name);
    Assert.False(partial.AllTokensMatched);
  }

  [Fact]
  public void Find_RespectsLimit_AndIsDeterministic()
  {
    ActionDescriptor[] many = [.. Enumerable.Range(0, 12)
        .Select(i => Action($"tool_{i:D2}", "Does work.", "Shared words here."))];
    ICapabilityRegistry registry = One("agent", many);

    IReadOnlyList<CapabilitySearchMatch> first = CapabilitySearch.Find(registry, "shared", limit: 3);
    IReadOnlyList<CapabilitySearchMatch> again = CapabilitySearch.Find(registry, "shared", limit: 3);

    Assert.Equal(3, first.Count);
    Assert.Equal([.. first.Select(m => m.Action.Name)], [.. again.Select(m => m.Action.Name)]);
    Assert.Equal(first.Select(m => m.Action.Name).Order(StringComparer.Ordinal), first.Select(m => m.Action.Name));
  }

  [Fact]
  public void Find_NoMatch_ReturnsEmpty()
  {
    ICapabilityRegistry registry = One("agent", Action("grep", "Search text.", "Finds lines."));

    Assert.Empty(CapabilitySearch.Find(registry, "screenshot"));
  }

  [Fact]
  public void Find_ParameterNameAndDescription_AreSearchable()
  {
    ICapabilityRegistry registry = One("agent",
        Action("read", "Read lines.", "Reads a text file.",
            [new ActionParameter("startLine", "Integer", "First line of the range.")]),
        Action("grep", "Search text.", "Finds lines."));

    CapabilitySearchMatch match = CapabilitySearch.Find(registry, "startline")[0];
    Assert.Equal("read", match.Action.Name);
  }

  [Fact]
  public void Find_NullRegistry_Throws()
      => Assert.Throws<ArgumentNullException>(() => CapabilitySearch.Find(null!, "read"));

  [Theory]
  [InlineData("")]
  [InlineData("   ")]
  [InlineData("!!")]
  public void Find_QueryWithNoSearchableToken_ThrowsArgumentException(string query)
  {
    ArgumentException exception = Assert.Throws<ArgumentException>(() => CapabilitySearch.Find(
        One("agent", Action("read")), query));

    Assert.Contains("searchable word", exception.Message, StringComparison.Ordinal);
  }

  [Theory]
  [InlineData(0)]
  [InlineData(51)]
  public void Find_LimitOutOfRange_Throws(int limit)
  {
    ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
        CapabilitySearch.Find(One("agent", Action("read")), "read", limit));

    Assert.Contains("Limit must be within 1..50", exception.Message, StringComparison.Ordinal);
  }

  [Theory]
  [InlineData(1)]
  [InlineData(50)]
  public void Find_LimitAtTheBounds_IsAccepted(int limit)
  {
    IReadOnlyList<CapabilitySearchMatch> matches = CapabilitySearch.Find(
        One("agent", Action("read")), "read", limit);

    CapabilitySearchMatch match = Assert.Single(matches);
    Assert.Equal("read", match.Action.Name);
  }

  [Fact]
  public void Render_ListsNameSummaryAndFullContractHint()
  {
    ICapabilityRegistry registry = One("agent",
        Action("grep", "Search text files.", "Finds matching lines."));

    string text = CapabilitySearch.Render(registry, "grep");

    Assert.Equal(
        "grep — Search text files.\n\nCall Tools.Describe(\"<name>\") for its parameters and contract.",
        text);
  }

  [Fact]
  public void Render_NoMatch_NamesTheListFallback()
  {
    ICapabilityRegistry registry = One("agent", Action("grep", "Search text.", "Finds lines."));

    string text = CapabilitySearch.Render(registry, "screenshot");

    Assert.Contains("screenshot", text, StringComparison.Ordinal);
    Assert.Contains("Tools.List()", text, StringComparison.Ordinal);
  }

  [Theory]
  [InlineData("")]
  [InlineData("   ")]
  [InlineData("!!")]
  public void Render_QueryWithNoSearchableToken_ReturnsInBandError(string query)
  {
    string text = CapabilitySearch.Render(One("agent", Action("read")), query);

    Assert.StartsWith("Error [InvalidParameterValue]", text, StringComparison.Ordinal);
  }

  [Fact]
  public void Find_WholeKeywordPhrase_OutranksSeparateHigherTokenHits()
  {
    ICapabilityRegistry registry = One("agent",
        Action("alpha", "Something.", "Description text.", keywords: ["beta"]),
        Action("phrase", "Something.", "Description text.", keywords: ["alpha beta"]));

    IReadOnlyList<CapabilitySearchMatch> matches = CapabilitySearch.Find(registry, "alpha beta");

    Assert.Equal(["phrase", "alpha"], matches.Select(m => m.Action.Name));
  }

  [Fact]
  public void Find_WholeKeywordToken_OutranksANameSubstring()
  {
    ICapabilityRegistry registry = One("agent",
        Action("betamax", "Something.", "Description text."),
        Action("tool", "Something.", "Description text.", keywords: ["beta tool"]));

    IReadOnlyList<CapabilitySearchMatch> matches = CapabilitySearch.Find(registry, "beta");

    Assert.Equal("tool", matches[0].Action.Name);
  }

  [Fact]
  public void Find_KeywordSubstring_OutranksADescriptionMention()
  {
    ICapabilityRegistry registry = One("agent",
        Action("mention", "Something.", "A tool that helps with apps."),
        Action("keyworded", "Something.", "Unrelated text.", keywords: ["apple pie"]));

    IReadOnlyList<CapabilitySearchMatch> matches = CapabilitySearch.Find(registry, "app");

    Assert.Equal("keyworded", matches[0].Action.Name);
  }

  [Fact]
  public void Find_NameSpanningTheQuery_AwardsTheWholeNamePhraseBonus()
  {
    ICapabilityRegistry registry = One("agent", Action("alpha_beta", "Something.", "Description text."));

    CapabilitySearchMatch match = Assert.Single(CapabilitySearch.Find(registry, "alpha beta"));

    Assert.Equal(320, match.Score);
  }

  [Fact]
  public void Find_NullQuery_ThrowsArgumentException()
      => Assert.Throws<ArgumentException>(() => CapabilitySearch.Find(One("agent", Action("read")), null!));

  [Fact]
  public void Render_NullRegistry_Throws()
      => Assert.Throws<ArgumentNullException>(() => CapabilitySearch.Render(null!, "read"));

  [Fact]
  public void Render_TwoMatches_SeparatesEachMatchWithANewline()
  {
    ICapabilityRegistry registry = One("agent",
        Action("alpha", "Find it."), Action("beta", "Find it."));

    string text = CapabilitySearch.Render(registry, "find");

    Assert.StartsWith("alpha — Find it.\nbeta — Find it.\n\n", text, StringComparison.Ordinal);
  }

  private sealed class StubRegistry(params ProviderCapabilities[] providers) : ICapabilityRegistry
  {
    public IReadOnlyList<ProviderCapabilities> Providers { get; } = providers;

    public Result<ResolvedCapability> Resolve(string nameOrRef)
        => Result.Failure<ResolvedCapability>(new DomainError("UnknownAction", "stub"));

    public Task<CapabilityInvocationResult> InvokeAsync(
        ResolvedCapability capability, string jsonArguments, CancellationToken ct = default)
        => Task.FromResult(CapabilityInvocationResult.Fail("stub"));
  }
}
