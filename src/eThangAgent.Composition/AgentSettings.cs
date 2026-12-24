using eThangAgent.AgentDomain;
using eThangAgent.ModelDomain;
using eThangAgent.OpenRouter.ACL;

namespace eThangAgent.Composition;

/// <summary>OpenRouter credentials. ApiKey may be null — the provider is only offered
///     when a key is configured, and a session that selects it without one fails
///     with a structured error. Hosts source the key themselves (the Desktop reads it
///     from app preferences via the Settings modal) and overlay it with
///     <see cref="AgentSettings.WithApiKeys"/>. ManagementKey is the OPTIONAL
///     management-API key (the separate sk-or-... credentialed for /api/v1/keys);
///     null means the 'openrouter_management' tool refuses with a typed error —
///     it never gates the provider or the model loop.</summary>
public sealed record OpenRouterSettings(string? ApiKey, Uri BaseUrl, string? ManagementKey = null)
{
  /// <summary>The provider host used when no base URL is configured.</summary>
#pragma warning disable S1075 // the provider's documented public host, not a machine-local path
  public const string DefaultBaseUrl = "https://openrouter.ai";
#pragma warning restore S1075

  /// <summary>App-preference key the Desktop stores the (protected) OpenRouter key under.</summary>
  public const string PreferenceKey = "openrouter_api_key";

  /// <summary>App-preference key the Desktop stores the (protected) OpenRouter
  ///     management key under.</summary>
  public const string ManagementKeyPreferenceKey = "openrouter_management_key";

  /// <summary>The provider's OWN transient-failure retry policy, or null for the ACL's
  ///     default. A test pins this to one attempt so that the attempts it counts are the
  ///     turn's, not the provider's.</summary>
  public RetryPolicy? Retry { get; init; }
}

/// <summary>Cloudflare Workers AI credentials. AccountId and ApiToken may each be null —
///     the provider is only offered when BOTH are configured, and a session that selects
///     a Cloudflare model without them fails with a structured error before any call is
///     made. The credential is APP-WIDE: it is not scoped to a workspace and is not
///     duplicated per window. Hosts source it themselves (the Desktop reads it from app
///     preferences via the Settings modal) and overlay it with
///     <see cref="AgentSettings.WithCloudflareCredential"/>.
///     <para>THE GATEWAY ID IS OPTIONAL AND NOT A SECRET. It names the AI Gateway every
///     inference call is routed through, so it is stored as an ordinary preference rather than
///     through the key protector, and a blank id means calls go to Workers AI directly.</para>
///     </summary>
public sealed record CloudflareSettings(string? AccountId, string? ApiToken, string? GatewayId = null)
{
  /// <summary>The Cloudflare API host, before any account-scoped path.</summary>
#pragma warning disable S1075 // the provider's documented public host, not a machine-local path
  public const string DefaultBaseUrl = "https://api.cloudflare.com";
#pragma warning restore S1075

  /// <summary>The API root every Cloudflare endpoint is built on: the host plus the
  ///     versioned prefix the live API is served under.</summary>
  public const string ApiBaseUrl = DefaultBaseUrl + "/client/v4";

  /// <summary>App-preference key the Desktop stores the (protected) Cloudflare account id
  ///     under.</summary>
  public const string AccountIdPreferenceKey = "cloudflare_account_id";

  /// <summary>App-preference key the Desktop stores the (protected) Cloudflare API token
  ///     under.</summary>
  public const string ApiTokenPreferenceKey = "cloudflare_api_token";

  /// <summary>App-preference key the Desktop stores the optional AI Gateway id under. It is not
  ///     a secret, so it is a plaintext preference.</summary>
  public const string GatewayIdPreferenceKey = "cloudflare_gateway_id";
}

/// <summary>A model server the user runs on their own machine. There is no credential, so the
///     address is the whole configuration.
///     <para>AN UNSTATED ADDRESS IS AN UNCONFIGURED VENDOR, not LM Studio's default. The vendor
///     is offered only once the user has named a server under Settings: a harness that assumed
///     one was running would report a connection fault on every model search for a provider the
///     user never set up.</para>
///     <para>THE ADDRESS IS APP-WIDE, like every other provider's configuration: it is not
///     scoped to a workspace and is not duplicated per window.</para></summary>
/// <param name="BaseUrl">The address the server is reached on, or null when none is configured.
///     <para>IT IS TEXT, NOT A <see cref="Uri"/>, because it is what the user typed and what a
///     settings field shows back; the ACL parses it once, at the point a call is built, and a
///     refusal there names the value the user can correct.</para></param>
#pragma warning disable CA1054, CA1056 // the address is user-typed text until the ACL parses it
public sealed record LocalServerSettings(string? BaseUrl = null)
#pragma warning restore CA1054, CA1056
{
  /// <summary>App-preference key the Desktop stores the address under. It is not a secret, so it
  ///     is a plaintext preference.</summary>
  public const string BaseUrlPreferenceKey = "local_server_base_url";

  /// <summary>True when an address is configured. A blank address is no vendor, which is what
  ///     keeps an unconfigured local server out of the model search entirely.</summary>
  public bool IsConfigured => !string.IsNullOrWhiteSpace(BaseUrl);
}

/// <summary>Everything a host needs before building the core. ApiKeys may be null —
///     the host decides how to present a missing key (Desktop shows a dialog). There
///     is no configured model pin: the model is chosen per session (intelligent
///     selection on OpenRouter) or by the user through the host's model picker.</summary>
public sealed record AgentSettings(
    OpenRouterSettings OpenRouter,
    AgentRunOptions SubAgents,
    bool ComputerUse = false,
    bool VerificationGateEnabled = true,
    WatchdogSettings? Watchdog = null,
    string? WorkspaceRoot = null,
    string? SessionFilesGlobal = null,
    string? SessionFilesWorkspace = null,
    string? SkillDirectoriesGlobal = null,
    string? SkillDirectoriesWorkspace = null,
    string? SkillRegistryDefaultTarget = null,
    string? SessionId = null,
    string? TrustedDirectories = null,
    string? WorkspaceId = null,
    string? PathTools = null,
    CloudflareSettings? Cloudflare = null,
    LocalServerSettings? LocalServer = null,
    ModelSelectionEntry? NarrationModel = null)
{
  // Watchdog (W1.2): null means no SubAgent:Watchdog configuration — the host watchdog
  // runs WatchdogOptions.Default. The value travels to the child host inside the
  // settings JSON the RemoteHostSupervisor writes.
  /// <summary>True when an OpenRouter API key (non-blank) is configured.</summary>
  public bool HasOpenRouter => !string.IsNullOrWhiteSpace(OpenRouter.ApiKey);

  /// <summary>True when a Cloudflare account id AND API token (both non-blank) are
  ///     configured. A blank on either side means no credential, which is readable here
  ///     without attempting a call.</summary>
  public bool HasCloudflare =>
      !string.IsNullOrWhiteSpace(Cloudflare?.AccountId)
      && !string.IsNullOrWhiteSpace(Cloudflare?.ApiToken);

  /// <summary>True when a local model server's address is configured. A local server needs no
  ///     credential, so the address is the whole of what 'configured' means - and an absent one
  ///     keeps the vendor out of every surface rather than reporting a connection fault for a
  ///     server the user never set up.</summary>
  public bool HasLocalServer => LocalServer?.IsConfigured is true;

  /// <summary>Returns the same settings with the local server's address replaced. A null
  ///     argument keeps whatever the caller already set - never a clobber.</summary>
  /// <param name="baseUrl">The address, or null to keep the current one.</param>
#pragma warning disable CA1054 // the address is user-typed text until the ACL parses it
  public AgentSettings WithLocalServer(string? baseUrl) => this with
#pragma warning restore CA1054
  {
    LocalServer = new LocalServerSettings(baseUrl ?? LocalServer?.BaseUrl),
  };

  /// <summary>Returns the same settings with the local server's address set to exactly what the
  ///     caller states, where null CLEARS it. Unlike <see cref="WithLocalServer"/>, which keeps
  ///     the previous address when its argument is null, this states the whole value: a blank
  ///     address leaves the vendor unconfigured.</summary>
  /// <param name="baseUrl">The address, or null to clear it.</param>
#pragma warning disable CA1054 // the address is user-typed text until the ACL parses it
  public AgentSettings WithLocalServerAddress(string? baseUrl) => this with
#pragma warning restore CA1054
  {
    LocalServer = string.IsNullOrWhiteSpace(baseUrl) ? null : new LocalServerSettings(baseUrl),
  };

  /// <summary>Returns the same settings with the Cloudflare credential overlaid. A null
  ///     argument keeps whatever the caller already set - never a clobber. Hosts use this
  ///     to lift the credential from their own store onto the loaded settings.</summary>
  public AgentSettings WithCloudflareCredential(string? accountId, string? apiToken) => this with
  {
    Cloudflare = new CloudflareSettings(
        accountId ?? Cloudflare?.AccountId,
        apiToken ?? Cloudflare?.ApiToken,
        Cloudflare?.GatewayId),
  };

  /// <summary>Returns the same settings with the Cloudflare credential replaced by exactly what
  ///     the caller states. A null on either side clears that half, and both null clears the
  ///     credential entirely: a settings save carries FULL field state, so the form is the whole
  ///     truth about what is configured and a cleared field must not be restored from the
  ///     previous value.</summary>
  /// <param name="accountId">The account id, or null when the field was cleared.</param>
  /// <param name="apiToken">The API token, or null when the field was cleared.</param>
  /// <param name="gatewayId">The AI Gateway id, or null when the field was cleared.</param>
  public AgentSettings WithCloudflareCredentialSaved(string? accountId, string? apiToken,
      string? gatewayId = null) => this with
      {
        Cloudflare = accountId is null && apiToken is null && gatewayId is null
            ? null
            : new CloudflareSettings(accountId, apiToken, gatewayId),
      };

  /// <summary>Returns the same settings with the provider API key overlaid. Null
  ///     clears the key — the provider stops being offered. Hosts use this to lift
  ///     the key from their own credential source (app preferences) onto the loaded
  ///     settings.</summary>
  public AgentSettings WithApiKeys(string? openRouterApiKey) => this with
  {
    OpenRouter = OpenRouter with { ApiKey = openRouterApiKey },
  };

  /// <summary>Returns the same settings with the stored session-file lists overlaid
  ///     (E): the raw preference values travel to the host inside the settings JSON,
  ///     so remote children receive the SAME configured files as the app-side session.
  ///     Null arguments keep whatever the caller already set - never a clobber.</summary>
  public AgentSettings WithSessionFiles(string? globalStored, string? workspaceStored) => this with
  {
    SessionFilesGlobal = SessionFilesGlobal ?? globalStored,
    SessionFilesWorkspace = SessionFilesWorkspace ?? workspaceStored,
  };

  /// <summary>Returns the same settings with the stored skill-directory lists overlaid
  ///     (skill-routing Phase 1): the raw preference values travel to the host inside the
  ///     settings JSON, so remote children receive the SAME configured skill
  ///     directories as the app-side session. Null arguments keep whatever the caller
  ///     already set - never a clobber.</summary>
  public AgentSettings WithSkillDirectories(string? globalStored, string? workspaceStored) => this with
  {
    SkillDirectoriesGlobal = SkillDirectoriesGlobal ?? globalStored,
    SkillDirectoriesWorkspace = SkillDirectoriesWorkspace ?? workspaceStored,
  };

  /// <summary>Returns the same settings with the stored trusted-directory list
  ///     overlaid (issue #96): the raw preference value travels to the host inside the
  ///     settings JSON, so a remote child - and the host-run ROOT turn, which is every
  ///     production turn - resolves the SAME approved external roots the app-side
  ///     session does. Null keeps whatever the caller already set (never a clobber).</summary>
  public AgentSettings WithTrustedDirectories(string? stored) => this with
  {
    TrustedDirectories = TrustedDirectories ?? stored,
  };

  /// <summary>Returns the same settings with the stored ticked-tool list overlaid. The raw
  ///     preference value travels to the host inside the settings JSON, so the process that
  ///     builds the prompt resolves the SAME announced tools the app-side session does. Null
  ///     keeps whatever the caller already set (never a clobber).</summary>
  public AgentSettings WithPathTools(string? stored) => this with
  {
    PathTools = PathTools ?? stored,
  };

  /// <summary>Returns the same settings with the verification gate toggled. The
  ///     gate is on by default; hosts expose the toggle in their settings surface
  ///     (the Desktop's Settings window).</summary>
  public AgentSettings WithVerificationGate(bool enabled) => this with
  {
    VerificationGateEnabled = enabled,
  };

  public AgentSettings WithSkillRegistryDefaultTarget(string? target) => this with
  {
    SkillRegistryDefaultTarget = target,
  };

  /// <summary>Returns the same settings with the narration model replaced. Null clears it: the
  ///     session's own model then serves the narration.</summary>
  /// <param name="model">The model and the vendor that serves it, or null to clear.</param>
  public AgentSettings WithNarrationModel(ModelSelectionEntry? model) => this with
  {
    NarrationModel = model,
  };

  public AgentSettings WithWorkspaceRoot(string? workspaceRoot) => this with
  {
    WorkspaceRoot = workspaceRoot,
  };

  /// <summary>Returns the same settings bound to the workspace's STABLE IDENTITY (issue #317 D5).
  ///     <para>The root alone is not enough for the host: since #317 the id is what every durable
  ///     row keys on and the root is merely where that id currently lives, so a host that received
  ///     only the path would scope its plans, chains, and state to the path - which is precisely
  ///     the binding #317 removed, and it would silently fork a moved workspace's records.</para>
  ///     <para>Stamped by the same supervisor that stamps <see cref="SessionId"/>; null means no
  ///     identity was resolved, and the host then falls back to the path (the pre-#317 shape).</para></summary>
  public AgentSettings WithWorkspaceId(string? workspaceId) => this with
  {
    WorkspaceId = workspaceId,
  };

  /// <summary>Returns the same settings bound to the root session the host serves (spec D6):
  ///     the conversation's own agent runs host-side, so the host must know WHICH session it
  ///     is. Null leaves the host with no root session, and a root turn then fails with a
  ///     typed settle instead of running against a guessed session. The supervisor stamps
  ///     this on every launch — it is the ONLY writer, and without it every root turn
  ///     answers RootTurnUnavailable.</summary>
  public AgentSettings WithSessionId(string? sessionId) => this with
  {
    SessionId = sessionId,
  };

  /// <summary>Returns the same settings with the OpenRouter management key overlaid.
  ///     Null clears it — the 'openrouter_management' tool then refuses with a typed
  ///     error. Hosts use this to lift the key from their own credential source onto
  ///     the loaded settings; a missing management key never gates anything else.</summary>
  public AgentSettings WithManagementKey(string? openRouterManagementKey) => this with
  {
    OpenRouter = OpenRouter with { ManagementKey = openRouterManagementKey },
  };
}
