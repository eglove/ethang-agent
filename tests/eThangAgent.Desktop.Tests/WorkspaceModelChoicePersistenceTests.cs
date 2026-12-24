using eThangAgent.Composition;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;

namespace eThangAgent.Desktop.Tests;

/// <summary>The three model choices a workspace settings save carries: the two
///     workspace-scoped rows land under their own keys, a cleared row deletes its key, and
///     the main model lands in the workspace's stored choice so the picker and the workspace
///     page agree.</summary>
[Trait("Category", "Process")]
public class WorkspaceModelChoicePersistenceTests
{
  private const string WsRoot = @"C:\work\model-choices";

  [Fact]
  public async Task WorkspaceSettings_WritesTheSubAgentAndNarrationRows()
  {
    FakePreferenceStore store = new();
    MainViewModel shell = CreateSettingsShell(store);
    ModelSelectionEntry narration = new("ornith/model", ModelVendors.Local);
    ModelSelectionEntry subAgent = new("openrouter/sub");

    Result<bool> applied = await shell.ApplyWorkspaceSettingsAsync(new WorkspaceSettingsSave(WsRoot,
        [], [], [], Models: new WorkspaceModelChoices(SubAgentModel: subAgent, NarrationModel: narration)));

    Assert.True(applied.IsSuccess, applied.Error?.Message);
    Assert.Equal(WorkspaceModelPreferences.Serialize(narration),
        store.Stored[WorkspaceModelPreferences.NarrationKey(WsRoot)]);
    Assert.Equal(WorkspaceModelPreferences.Serialize(subAgent),
        store.Stored[WorkspaceModelPreferences.SubAgentKey(WsRoot)]);
  }

  [Fact]
  public async Task WorkspaceSettings_ClearedModel_DeletesItsKey()
  {
    FakePreferenceStore store = new();
    store.Stored[WorkspaceModelPreferences.NarrationKey(WsRoot)] =
        WorkspaceModelPreferences.Serialize(new ModelSelectionEntry("ornith/model", ModelVendors.Local));
    MainViewModel shell = CreateSettingsShell(store);

    Result<bool> applied = await shell.ApplyWorkspaceSettingsAsync(new WorkspaceSettingsSave(WsRoot,
        [], [], [], Models: new WorkspaceModelChoices()));

    Assert.True(applied.IsSuccess, applied.Error?.Message);
    Assert.False(store.Stored.ContainsKey(WorkspaceModelPreferences.NarrationKey(WsRoot)));
  }

  [Fact]
  public async Task WorkspaceSettings_MainModel_RoundTripsThroughTheWorkspaceChoice()
  {
    FakePreferenceStore store = new();
    MainViewModel shell = CreateSettingsShell(store);
    ModelSelectionEntry main = new("openrouter/main", ModelVendors.OpenRouter);

    Result<bool> applied = await shell.ApplyWorkspaceSettingsAsync(new WorkspaceSettingsSave(WsRoot,
        [], [], [], Models: new WorkspaceModelChoices(MainModel: main)));
    Assert.True(applied.IsSuccess, applied.Error?.Message);

    WorkspaceModelChoices read = await shell.ReadWorkspaceModelChoicesAsync(WsRoot);
    Assert.Equal(main, read.MainModel);
    Assert.Null(read.SubAgentModel);
    Assert.Null(read.NarrationModel);
  }

  private static MainViewModel CreateSettingsShell(IAppPreferenceStore? preferences)
      => new((_, _) => Task.FromResult(Result.Failure<AgentSession>(
              new DomainError("NotUsed", "these tests open no session."))),
          new MainViewModelOptions
          {
            Preferences = preferences,
            Settings = Settings(),
            SessionFactory = new AgentSessionFactory(Settings()),
          });

  private static AgentSettings Settings() => new(
      new OpenRouterSettings(null, new Uri("https://openrouter.test")),
      new AgentDomain.AgentRunOptions(null, 2));

  private sealed class FakePreferenceStore : IAppPreferenceStore
  {
    public Dictionary<string, string> Stored { get; } = [];

    public Task<string?> GetAsync(string key, CancellationToken ct = default)
        => Task.FromResult(Stored.TryGetValue(key, out string? value) ? value : null);

    public Task<bool> SetAsync(string key, string value, CancellationToken ct = default)
    {
      Stored[key] = value;
      return Task.FromResult(true);
    }

    public Task<bool> DeleteAsync(string key, CancellationToken ct = default)
    {
      _ = Stored.Remove(key);
      return Task.FromResult(true);
    }
  }
}
