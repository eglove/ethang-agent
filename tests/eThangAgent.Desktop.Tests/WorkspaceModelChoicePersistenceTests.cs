using eThangAgent.Composition;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;

namespace eThangAgent.Desktop.Tests;

/// <summary>The two workspace model rows the Models page confirms: each lands under its own
///     workspace-scoped key, a cleared row deletes its key, and both read back through the
///     loader the page prefills from.</summary>
[Trait("Category", "Process")]
public class WorkspaceModelChoicePersistenceTests
{
  private const string WsRoot = @"C:\work\model-choices";

  [Fact]
  public async Task ModelChoices_WriteTheSubAgentAndNarrationRows()
  {
    FakePreferenceStore store = new();
    MainViewModel shell = CreateSettingsShell(store);
    ModelSelectionEntry narration = new("ornith/model", ModelVendors.Local);
    ModelSelectionEntry subAgent = new("openrouter/sub");

    Result<bool> applied = await shell.ApplyWorkspaceModelChoicesAsync(WsRoot,
        new WorkspaceModelChoices(SubAgentModel: subAgent, NarrationModel: narration));

    Assert.True(applied.IsSuccess, applied.Error?.Message);
    Assert.Equal(WorkspaceModelPreferences.Serialize(narration),
        store.Stored[WorkspaceModelPreferences.NarrationKey(WsRoot)]);
    Assert.Equal(WorkspaceModelPreferences.Serialize(subAgent),
        store.Stored[WorkspaceModelPreferences.SubAgentKey(WsRoot)]);
  }

  [Fact]
  public async Task ModelChoices_ClearedRow_DeletesItsKey()
  {
    FakePreferenceStore store = new();
    store.Stored[WorkspaceModelPreferences.NarrationKey(WsRoot)] =
        WorkspaceModelPreferences.Serialize(new ModelSelectionEntry("ornith/model", ModelVendors.Local));
    MainViewModel shell = CreateSettingsShell(store);

    Result<bool> applied = await shell.ApplyWorkspaceModelChoicesAsync(WsRoot, new WorkspaceModelChoices());

    Assert.True(applied.IsSuccess, applied.Error?.Message);
    Assert.False(store.Stored.ContainsKey(WorkspaceModelPreferences.NarrationKey(WsRoot)));
  }

  [Fact]
  public async Task ModelChoices_Read_RoundTripsTheStoredRows()
  {
    FakePreferenceStore store = new();
    MainViewModel shell = CreateSettingsShell(store);
    ModelSelectionEntry subAgent = new("openrouter/sub", ModelVendors.OpenRouter);

    Result<bool> applied = await shell.ApplyWorkspaceModelChoicesAsync(WsRoot,
        new WorkspaceModelChoices(SubAgentModel: subAgent));
    Assert.True(applied.IsSuccess, applied.Error?.Message);

    WorkspaceModelChoices read = await shell.ReadWorkspaceModelChoicesAsync(WsRoot);
    Assert.Equal(subAgent, read.SubAgentModel);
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
