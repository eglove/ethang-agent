using eThangAgent.Composition;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The language-servers page is built from the app's own seams, so the settings window
///     lists what this machine has with no agent and no workspace open - the launcher's settings
///     window included.</summary>
public class LanguageServersPageWiringTests
{
  [Fact]
  public void ThePage_IsBuiltFromAppPreferences_WithNoWorkspaceAndNoAgent()
  {
    Func<LanguageServersViewModel>? build = LanguageServersPageFactory.Create(new MemoryPreferences(),
        workspaceRoot: null);

    Assert.NotNull(build);
    Assert.Equal(10, build().Rows.Count);
  }

  [Fact]
  public void NoPreferenceStore_OffersNoPage() =>
      Assert.Null(LanguageServersPageFactory.Create(null, workspaceRoot: null));

  /// <summary>The launcher opens the app Settings window before any shell exists, so the values
  ///     it builds must carry the page.</summary>
  [Fact]
  public void TheLauncher_SettingsValues_CarryThePage()
  {
    SettingsValues values = DesktopHost.SettingsValuesFrom(Bootstrap());

    Assert.NotNull(values.LanguageServersPage);
    Assert.Equal(10, values.LanguageServersPage().Rows.Count);
  }

  /// <summary>A bootstrap over an in-memory store: the launcher's settings values need nothing
  ///     else of it.</summary>
  private static DesktopBootstrap Bootstrap()
  {
    AgentSettings settings = new(
        new OpenRouterSettings(null, new Uri("https://openrouter.test")),
        new AgentDomain.AgentRunOptions(null, 2));
    return new DesktopBootstrap(
        new AgentSessionFactory(settings),
        settings,
        Providers.OpenRouter,
        new MemoryPreferences(),
        null!,
        null!,
        CommitStyle.Conventional,
        null!,
        null!,
        _ => null!,
        null!,
        null!,
        null,
        null,
        [],
        [],
        []);
  }

  /// <summary>An in-memory preference store: the page's installer reads and writes install state
  ///     through it, so no machine state is touched.</summary>
  private sealed class MemoryPreferences : IAppPreferenceStore
  {
    private readonly Dictionary<string, string> _values = [with(StringComparer.Ordinal)];

    public Task<string?> GetAsync(string key, CancellationToken ct = default) =>
        Task.FromResult(_values.TryGetValue(key, out string? value) ? value : null);

    public Task<bool> SetAsync(string key, string value, CancellationToken ct = default)
    {
      _values[key] = value;
      return Task.FromResult(true);
    }

    public Task<bool> DeleteAsync(string key, CancellationToken ct = default) =>
        Task.FromResult(_values.Remove(key));
  }
}
