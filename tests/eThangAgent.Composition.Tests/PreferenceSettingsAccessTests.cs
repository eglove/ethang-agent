using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Composition.Tests;

/// <summary>The settings seam over the preference store: the same keys and the same stored
///     shape the Settings dialogs write, so one list has one answer.</summary>
public sealed class PreferenceSettingsAccessTests
{
  private const string Workspace = "C:/work/app";

  private static PreferenceSettingsAccess Access(FakePreferenceStore store) => new(store, Workspace);

  [Fact]
  public async Task Add_WritesTheWorkspaceSkillDirectoryList()
  {
    FakePreferenceStore store = new();
    Result<string> added = await Access(store).AddAsync("skill_directories", "workspace", "C:/skills",
        TestContext.Current.CancellationToken);
    Assert.True(added.IsSuccess);
    Assert.Equal(Path.GetFullPath("C:/skills"), added.Value);
    Result<IReadOnlyList<SettingEntry>> listed = await Access(store).ListAsync("skill_directories", "workspace",
        TestContext.Current.CancellationToken);
    Assert.True(listed.IsSuccess);
    SettingEntry entry = Assert.Single(listed.Value);
    Assert.Equal(Path.GetFullPath("C:/skills"), entry.Path);
    Assert.True(entry.Enabled);
  }

  [Fact]
  public async Task Add_RelativePath_ResolvesAgainstTheWorkspaceRoot()
  {
    FakePreferenceStore store = new();
    Result<string> added = await Access(store).AddAsync("skill_directories", "workspace", "skills",
        TestContext.Current.CancellationToken);
    Assert.True(added.IsSuccess);
    Assert.Equal(Path.GetFullPath("skills", Workspace), added.Value);
  }

  [Fact]
  public async Task Add_RelativePathAtGlobalScope_IsRefused()
  {
    Result<string> added = await Access(new FakePreferenceStore()).AddAsync("skill_directories", "global", "skills",
        TestContext.Current.CancellationToken);
    Assert.False(added.IsSuccess);
    Assert.Equal("InvalidPath", added.Error.Code);
  }

  [Fact]
  public async Task Remove_LastEntry_DeletesTheKey()
  {
    FakePreferenceStore store = new();
    _ = await Access(store).AddAsync("session_files", "workspace", "C:/notes.md", TestContext.Current.CancellationToken);
    Result<string> removed = await Access(store).RemoveAsync("session_files", "workspace", "C:/notes.md",
        TestContext.Current.CancellationToken);
    Assert.True(removed.IsSuccess);
    Result<IReadOnlyList<SettingEntry>> listed = await Access(store).ListAsync("session_files", "workspace",
        TestContext.Current.CancellationToken);
    Assert.True(listed.IsSuccess);
    Assert.Empty(listed.Value);
    Assert.Equal(SessionFilePreferences.WorkspaceKey(Workspace), store.Writes[^1]);
  }

  [Fact]
  public async Task Remove_MissingEntry_FailsNotFound()
  {
    Result<string> removed = await Access(new FakePreferenceStore()).RemoveAsync("workflow_directories", "global",
        "C:/flows", TestContext.Current.CancellationToken);
    Assert.False(removed.IsSuccess);
    Assert.Equal("NotFound", removed.Error.Code);
  }

  [Fact]
  public async Task UnknownKind_IsANamedFailure()
  {
    Result<IReadOnlyList<SettingEntry>> listed = await Access(new FakePreferenceStore()).ListAsync("bogus", "workspace",
        TestContext.Current.CancellationToken);
    Assert.False(listed.IsSuccess);
    Assert.Equal("UnsupportedKind", listed.Error.Code);
  }
}
