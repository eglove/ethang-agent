using eThangAgent.Composition;
using eThangAgent.ModelDomain;
using eThangAgent.OpenRouter.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.Windows.ACL;

namespace eThangAgent.Api;

/// <summary>The API server's composition root: the same core the desktop composes, prepared
///     without a window. It reads the ONE app-owned database, so the credentials, model
///     choices and history a user configured in the desktop are the ones the API serves -
///     there is no second configuration surface and no second set of secrets.</summary>
internal sealed class ApiComposition : IAsyncDisposable
{
  private readonly HttpClient _catalogHttp;

  private ApiComposition(AppDatabase database, IAppPreferenceStore preferences,
      IApiKeyProtector apiKeys, AgentSettings settings, IModelCatalog catalog,
      ApiSessionRegistry sessions, HttpClient catalogHttp)
  {
    Database = database;
    Preferences = preferences;
    ApiKeys = apiKeys;
    Settings = settings;
    Catalog = catalog;
    Sessions = sessions;
    _catalogHttp = catalogHttp;
  }

  /// <summary>The app-owned database every session is a guest in.</summary>
  internal AppDatabase Database { get; }

  /// <summary>The app preference store: the only configuration source.</summary>
  internal IAppPreferenceStore Preferences { get; }

  /// <summary>The protector provider credentials are sealed with.</summary>
  internal IApiKeyProtector ApiKeys { get; }

  /// <summary>The host settings every session this process opens is created with.</summary>
  internal AgentSettings Settings { get; }

  /// <summary>The sessions this server has open, and the workspace claims behind them.</summary>
  internal ApiSessionRegistry Sessions { get; }

  /// <summary>The provider's model catalog, over the same persisted cache the desktop fills,
  ///     so a client can choose a real model id before it opens a session.</summary>
  internal IModelCatalog Catalog { get; }

  /// <summary>Prepares the composition off any request thread: migrates the database (this
  ///     process owns the schema when it is the only one running), loads settings, and
  ///     overlays the sealed credentials.</summary>
  /// <param name="databasePath">The app database to use, or null for the app-owned default.
  ///     </param>
  /// <param name="report">Where an unreadable credential is reported, or null to report nothing.
  ///     </param>
  /// <param name="ct">Cancellation.</param>
  internal static async Task<ApiComposition> CreateAsync(string? databasePath,
      Action<string>? report = null, CancellationToken ct = default)
  {
    AppDatabase database = new(databasePath);
    SqliteAppPreferenceStore preferences = new(database);
    IApiKeyProtector protector = new DpapiKeyProtector();

    AgentSettings settings = await AgentSettingsLoader.LoadAsync(preferences).ConfigureAwait(false);

    // The credentials are APP-WIDE and sealed, so they are overlaid here rather than read by
    // the loader: the loader never touches a secret.
    settings = settings
        .WithApiKeys(await ProviderCredentialReader.ReadAsync(preferences, protector,
            OpenRouterSettings.PreferenceKey, report, ct).ConfigureAwait(false))
        .WithManagementKey(await ProviderCredentialReader.ReadAsync(preferences, protector,
            OpenRouterSettings.ManagementKeyPreferenceKey, report, ct).ConfigureAwait(false))
        .WithCloudflareCredential(
            await ProviderCredentialReader.ReadProtectedAsync(preferences, protector,
                CloudflareSettings.AccountIdPreferenceKey, report, ct).ConfigureAwait(false),
            await ProviderCredentialReader.ReadProtectedAsync(preferences, protector,
                CloudflareSettings.ApiTokenPreferenceKey, report, ct).ConfigureAwait(false));

    HttpClient catalogHttp = new() { Timeout = TimeSpan.FromSeconds(120) };
    OpenRouterAppAttribution.Apply(catalogHttp);
    OpenRouterCatalogClient catalog = new(catalogHttp,
        new OpenRouterConfiguration(settings.OpenRouter.ApiKey ?? string.Empty,
            settings.OpenRouter.BaseUrl),
        new SqliteModelCatalogCache(database), Providers.OpenRouter);

    ApiSessionRegistry sessions = new(new AgentSessionFactory(settings, database),
        Providers.OpenRouter, new PreferenceWorkspaceModelChoiceStore(preferences), report);

    return new ApiComposition(database, preferences, protector, settings, catalog, sessions,
        catalogHttp);
  }

  /// <summary>Closes every open session, releases every workspace claim, and releases the
  ///     catalog and the client it fetches through.</summary>
  public async ValueTask DisposeAsync()
  {
    await Sessions.DisposeAsync().ConfigureAwait(false);
    (Catalog as IDisposable)?.Dispose();
    _catalogHttp.Dispose();
  }
}
