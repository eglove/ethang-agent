using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;

namespace eThangAgent.Skill.Domain.Tests;

/// <summary>The freshness-resolving read: it performs its own load and answers from
///     that, so a caller sees the source as it stands now. The memoized List/Get
///     view is neither consulted nor replaced, and no reload diff is produced.</summary>
public class CompositeSkillCatalogFreshReadTests
{
  private const string GlobalDir = "C:\\skills\\global";
  private const string WorkspaceDir = "C:\\proj\\.agents\\skills";

  [Fact]
  public async Task GetFreshAsync_AfterASourceEdit_AnswersFromTheEdit()
  {
    FakeSkillDirectorySource source = new();
    source.LoadReturns(GlobalDir, SkillFactory.File("alpha", GlobalDir));
    CompositeSkillCatalog catalog = Catalog(source);

    Result<SkillDefinition> before = await catalog.GetFreshAsync("alpha", TestContext.Current.CancellationToken);
    source.LoadReturns(GlobalDir, WithDescription(SkillFactory.File("alpha", GlobalDir), "edited description"));
    Result<SkillDefinition> after = await catalog.GetFreshAsync("alpha", TestContext.Current.CancellationToken);

    Assert.True(before.IsSuccess);
    Assert.True(after.IsSuccess);
    Assert.Equal("desc alpha", before.Value.Description);
    Assert.Equal("edited description", after.Value.Description);
    Assert.Equal(2, source.ListCalls);
  }

  [Fact]
  public async Task GetFreshAsync_LeavesTheMemoizedViewUntouched()
  {
    FakeSkillDirectorySource source = new();
    source.LoadReturns(GlobalDir, SkillFactory.File("alpha", GlobalDir));
    CompositeSkillCatalog catalog = Catalog(source);

    Result<IReadOnlyList<SkillDefinition>> listed = await catalog.ListAsync(TestContext.Current.CancellationToken);
    source.LoadReturns(GlobalDir, WithDescription(SkillFactory.File("alpha", GlobalDir), "edited description"));
    Result<SkillDefinition> fresh = await catalog.GetFreshAsync("alpha", TestContext.Current.CancellationToken);
    Result<SkillDefinition> memoized = await catalog.GetAsync("alpha", TestContext.Current.CancellationToken);
    Result<IReadOnlyList<SkillDefinition>> listedAgain = await catalog.ListAsync(TestContext.Current.CancellationToken);

    Assert.True(listed.IsSuccess);
    Assert.True(fresh.IsSuccess);
    Assert.True(memoized.IsSuccess);
    Assert.True(listedAgain.IsSuccess);
    Assert.Equal("edited description", fresh.Value.Description);
    Assert.Equal("desc alpha", memoized.Value.Description);
    Assert.Equal("desc alpha", Assert.Single(listed.Value).Description);
    Assert.Equal("desc alpha", Assert.Single(listedAgain.Value).Description);
    Assert.Equal(2, source.ListCalls);
  }

  [Fact]
  public async Task GetFreshAsync_PublishesNothing_SoALaterReloadStillReportsTheChange()
  {
    FakeSkillDirectorySource source = new();
    source.LoadReturns(GlobalDir, SkillFactory.File("alpha", GlobalDir));
    CompositeSkillCatalog catalog = Catalog(source);

    _ = await catalog.ListAsync(TestContext.Current.CancellationToken);
    source.LoadReturns(GlobalDir, WithDescription(SkillFactory.File("alpha", GlobalDir), "edited description"));
    _ = await catalog.GetFreshAsync("alpha", TestContext.Current.CancellationToken);
    Result<SkillReloadDiff> diff = await catalog.ReloadAsync(TestContext.Current.CancellationToken);

    Assert.True(diff.IsSuccess);
    Assert.Equal(["alpha"], [.. diff.Value.Changed.Select(s => s.Name)]);
    Assert.Empty(diff.Value.Added);
    Assert.Empty(diff.Value.Removed);
  }

  [Fact]
  public async Task GetFreshAsync_SkillRemovedFromTheSource_IsSkillNotFound()
  {
    FakeSkillDirectorySource source = new();
    source.LoadReturns(GlobalDir, SkillFactory.File("alpha", GlobalDir));
    CompositeSkillCatalog catalog = Catalog(source);

    _ = await catalog.ListAsync(TestContext.Current.CancellationToken);
    source.LoadReturns(GlobalDir);
    Result<SkillDefinition> fresh = await catalog.GetFreshAsync("alpha", TestContext.Current.CancellationToken);
    Result<SkillDefinition> memoized = await catalog.GetAsync("alpha", TestContext.Current.CancellationToken);

    Assert.False(fresh.IsSuccess);
    Assert.Equal("SkillNotFound", fresh.Error.Code);
    Assert.True(memoized.IsSuccess);
  }

  [Fact]
  public async Task GetFreshAsync_KeepsPrecedence_BuiltInBeatsFileAndGlobalBeatsWorkspace()
  {
    FakeBuiltInCatalog builtIns = new(FakeBuiltInCatalog.Make("alpha"));
    FakeSkillDirectorySource source = new();
    source.LoadReturns(GlobalDir, SkillFactory.File("alpha", GlobalDir), SkillFactory.File("beta", GlobalDir));
    source.LoadReturns(WorkspaceDir, SkillFactory.File("beta", WorkspaceDir), SkillFactory.File("gamma", WorkspaceDir));
    CompositeSkillCatalog catalog = new(builtIns.AsCatalog(), source.AsSource(),
        [new SkillDirectory(GlobalDir, SkillDirectoryScope.Global),
             new SkillDirectory(WorkspaceDir, SkillDirectoryScope.Workspace)]);

    Result<SkillDefinition> alpha = await catalog.GetFreshAsync("alpha", TestContext.Current.CancellationToken);
    Result<SkillDefinition> beta = await catalog.GetFreshAsync("beta", TestContext.Current.CancellationToken);
    Result<SkillDefinition> gamma = await catalog.GetFreshAsync("gamma", TestContext.Current.CancellationToken);

    Assert.True(alpha.IsSuccess);
    Assert.True(beta.IsSuccess);
    Assert.True(gamma.IsSuccess);
    Assert.Equal(SkillSource.BuiltIn, alpha.Value.Source);
    Assert.Equal(GlobalDir, beta.Value.Origin);
    Assert.Equal(WorkspaceDir, gamma.Value.Origin);
  }

  [Fact]
  public async Task GetFreshAsync_DoesNotMemoizeTheLoadItPerforms()
  {
    FakeSkillDirectorySource source = new();
    source.LoadReturns(GlobalDir, SkillFactory.File("alpha", GlobalDir));
    CompositeSkillCatalog catalog = Catalog(source);

    _ = await catalog.GetFreshAsync("alpha", TestContext.Current.CancellationToken);
    Result<IReadOnlyList<SkillDefinition>> listed = await catalog.ListAsync(TestContext.Current.CancellationToken);

    Assert.True(listed.IsSuccess);
    Assert.Equal(2, source.ListCalls);
  }

  [Fact]
  public async Task GetFreshAsync_OnACatalogWithNoSourceToReRead_ForwardsToGetAsync()
  {
    FakeBuiltInCatalog builtIns = new(FakeBuiltInCatalog.Make("alpha"));
    ISkillCatalog catalog = builtIns.AsCatalog();

    Result<SkillDefinition> fresh = await catalog.GetFreshAsync("alpha", TestContext.Current.CancellationToken);
    Result<SkillDefinition> missing = await catalog.GetFreshAsync("nope", TestContext.Current.CancellationToken);

    Assert.True(fresh.IsSuccess);
    Assert.Equal("alpha", fresh.Value.Name);
    Assert.False(missing.IsSuccess);
    Assert.Equal("SkillNotFound", missing.Error.Code);
  }

  private static CompositeSkillCatalog Catalog(FakeSkillDirectorySource source) =>
      new(new FakeBuiltInCatalog().AsCatalog(), source.AsSource(),
          [new SkillDirectory(GlobalDir, SkillDirectoryScope.Global)]);

  private static SkillDefinition WithDescription(SkillDefinition skill, string description) =>
      skill with { Description = description };
}
