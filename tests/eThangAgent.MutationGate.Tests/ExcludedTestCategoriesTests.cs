using eThangAgent.TestSupport;

namespace eThangAgent.MutationGate.Tests;

/// <summary>The category exclusion the mutation job sets: a comma-separated list of category
///     names, matched against the Category trait a test carries.</summary>
public sealed class ExcludedTestCategoriesTests
{
  [Fact]
  public void Parse_UnsetOrBlank_ExcludesNothing()
  {
    Assert.Empty(ExcludedTestCategories.Parse(null));
    Assert.Empty(ExcludedTestCategories.Parse("  "));
  }

  [Fact]
  public void Parse_CommaSeparatedNames_TrimsAndSplits()
  {
    IReadOnlySet<string> parsed = ExcludedTestCategories.Parse(" Process , OptIn ");
    Assert.Equal(2, parsed.Count);
    Assert.Contains("Process", parsed);
    Assert.Contains("OptIn", parsed);
  }

  [Fact]
  public void Parse_EmptyEntry_IsRejected()
  {
    InvalidOperationException error = Assert.Throws<InvalidOperationException>(
        () => ExcludedTestCategories.Parse("Process,,OptIn"));
    Assert.Contains(ExcludedTestCategories.Variable, error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Excludes_CategoryInTheSet_IsTrue()
  {
    Dictionary<string, IReadOnlyCollection<string>> traits = [with(StringComparer.Ordinal)];
    traits[CeilingTestFramework.CategoryTrait] = [CeilingTestFramework.ProcessTrait];

    Assert.True(ExcludedTestCategories.Excludes(traits, ExcludedTestCategories.Parse("Process")));
  }

  [Fact]
  public void Excludes_OtherCategoryOrNoCategory_IsFalse()
  {
    Dictionary<string, IReadOnlyCollection<string>> other = [with(StringComparer.Ordinal)];
    other[CeilingTestFramework.CategoryTrait] = [CeilingTestFramework.LatencyContractTrait];
    Dictionary<string, IReadOnlyCollection<string>> none = [with(StringComparer.Ordinal)];
    IReadOnlySet<string> excluded = ExcludedTestCategories.Parse("Process");

    Assert.False(ExcludedTestCategories.Excludes(other, excluded));
    Assert.False(ExcludedTestCategories.Excludes(none, excluded));
    Assert.False(ExcludedTestCategories.Excludes(other, ExcludedTestCategories.Parse(null)));
  }
}
