using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The skills dialog: what it lists, where each skill came from, and what removal
///     does. The list is the same catalog the model reads.</summary>
public sealed class SkillsViewModelTests
{
  private static SkillDefinition BuiltIn(string name) =>
      new(name, "desc " + name, "body", 1, SkillSource.BuiltIn);

  private static SkillDefinition Installed(string name, string folder) =>
      new(name, "desc " + name, "body", 1, SkillSource.File, Origin: folder);

  [Fact]
  public async Task Load_ListsBuiltInsAndInstalledSkills_WithTheirSourceAndLocation()
  {
    string dir = TestTempRoot.CreateDirectory("skills-vm").FullName;
    string folder = Path.Combine(dir, "alpha");
    SkillsViewModel vm = new(
        new FakeSkillCatalog([BuiltIn("scientific-method"), Installed("alpha", folder)]),
        [new SkillDirectory(dir, SkillDirectoryScope.Workspace)],
        new FakeRegistryAccess());
    await vm.LoadAsync();
    Assert.Equal(2, vm.Skills.Count);

    SkillRow builtIn = vm.Skills.Single(s => s.Name == "scientific-method");
    Assert.Equal("built-in", builtIn.Source);
    Assert.False(builtIn.CanUninstall);

    SkillRow installed = vm.Skills.Single(s => s.Name == "alpha");
    Assert.Equal("installed", installed.Source);
    Assert.Contains("workspace directory", installed.Location, StringComparison.Ordinal);
    Assert.True(installed.CanUninstall);
    Assert.Equal(folder, installed.Folder);
  }

  [Fact]
  public async Task Uninstall_RemovesTheFolder_AndReloads()
  {
    string dir = TestTempRoot.CreateDirectory("skills-vm-remove").FullName;
    string folder = Path.Combine(dir, "alpha");
    FakeRegistryAccess registry = new();
    FakeSkillCatalog catalog = new([Installed("alpha", folder)]);
    SkillsViewModel vm = new(catalog, [new SkillDirectory(dir, SkillDirectoryScope.Workspace)], registry);
    await vm.LoadAsync();
    vm.Selected = vm.Skills.Single();
    catalog.Remove("alpha");
    await vm.UninstallAsync();
    Assert.Equal(folder, Assert.Single(registry.Removed));
    Assert.Empty(vm.Skills);
  }

  [Fact]
  public async Task Uninstall_IsNotAvailable_ForABuiltIn()
  {
    FakeRegistryAccess registry = new();
    SkillsViewModel vm = new(new FakeSkillCatalog([BuiltIn("scientific-method")]), [], registry);
    await vm.LoadAsync();
    vm.Selected = vm.Skills.Single();
    Assert.False(vm.UninstallCommand.CanExecute(null));
  }

  [Fact]
  public async Task Load_NamesTheSource_WhenAnInstallationRecordExists()
  {
    string dir = TestTempRoot.CreateDirectory("skills-vm-source").FullName;
    string folder = Path.Combine(dir, "alpha");
    SkillsViewModel vm = new(
        new FakeSkillCatalog([Installed("alpha", folder)]),
        [new SkillDirectory(dir, SkillDirectoryScope.Workspace)],
        new FakeRegistryAccess(),
        new FakeInstallationStore("alpha", "owner/repo"));
    await vm.LoadAsync();
    SkillRow row = vm.Skills.Single();
    Assert.Contains("installed from owner/repo", row.Detail, StringComparison.Ordinal);
  }

  private sealed class FakeInstallationStore(string name, string address) : ISkillInstallationStore
  {
    public Task<Result<IReadOnlyList<SkillInstallation>>> ListAsync(string? workspaceId, CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<SkillInstallation>>(
            [new SkillInstallation("skill", name, "workspace", workspaceId, null, address, "model", DateTimeOffset.UtcNow)]));

    public Task<Result<bool>> RecordAsync(SkillInstallation installation, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(true));

    public Task<Result<bool>> RemoveAsync(string kind, string name, string? workspaceId, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(true));
  }

  private sealed class FakeSkillCatalog(List<SkillDefinition> skills) : ISkillCatalog
  {
    public void Remove(string name) => _ = skills.RemoveAll(s => s.Name == name);

    public Task<Result<IReadOnlyList<SkillDefinition>>> ListAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<SkillDefinition>>([.. skills]));

    public Task<Result<SkillDefinition>> GetAsync(string name, CancellationToken ct = default) =>
        Task.FromResult(skills.FirstOrDefault(s => s.Name == name) is { } skill
            ? Result.Success(skill)
            : Result.Failure<SkillDefinition>(new DomainError("SkillNotFound", name)));
  }

  private sealed class FakeRegistryAccess : ISkillRegistryAccess
  {
    public List<string> Removed { get; } = [];

    public Task<Result<string>> CloneAsync(CloneRequest request, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure<string>(new DomainError("CloneFailed", "not used")));

    public Task<Result<string>> PromoteAsync(PromoteRequest request, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure<string>(new DomainError("TargetMissing", "not used")));

    public Task<Result<string>> RemoveAsync(string skillDirectory, CancellationToken ct = default)
    {
      Removed.Add(skillDirectory);
      return Task.FromResult(Result.Success(skillDirectory));
    }

    public Task DiscardStagingAsync(string stagingRoot, CancellationToken ct = default) => Task.CompletedTask;
  }
}
