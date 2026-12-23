using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Threading;
using eThangAgent.Agent.Application;
using eThangAgent.Agent.Application.Sessions;
using eThangAgent.AgentDomain;
using eThangAgent.AgentInfrastructure;
using eThangAgent.Composition;
using eThangAgent.Desktop.Markdown;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.LlamaCpp.ACL;
using eThangAgent.ModelDomain;
using eThangAgent.OpenRouter.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain;
using eThangAgent.Windows.ACL;
using Microsoft.Extensions.DependencyInjection;
using CommitStyle = eThangAgent.ToolDomain.CommitStyle;
using CommitStylePreference = eThangAgent.ToolDomain.CommitStylePreference;
using IRecentWorkspaceStore = eThangAgent.ToolDomain.IRecentWorkspaceStore;
using SessionFileEntry = eThangAgent.Composition.SessionFileEntry;

namespace eThangAgent.Desktop;

/// <summary>Everything <see cref="DesktopHost.CreateMainWindow"/> needs, prepared OFF the UI thread:
///     settings loaded from app preferences with the API keys overlaid, the
///     provider-aware session factory the shell uses to open one isolated agent
///     container per chosen directory, the settings snapshot behind the Settings modal,
///     the preferred provider, the preference store, and the key protector. No agent
///     exists until the user opens one; no key is required until then either.</summary>
internal sealed record DesktopBootstrap(
    AgentSessionFactory Sessions,
    AgentSettings Settings,
    string PreferredProviderId,
    IAppPreferenceStore Preferences,
    IApiKeyProtector ApiKeys,
    SessionCatalogQueryHandler Catalog,
    CommitStyle CommitStyle,
    IWatchdogEventStore WatchdogEvents,
    WatchdogOptions WatchdogOptions,
    Func<Uri, IProviderSignIn> OpenRouterSignIn,
    IRetentionService Retention,
    IRecentWorkspaceStore Recents,
    string? PathToolsText,
    string? RetentionWindowText,
    IReadOnlyList<SessionFileEntry> GlobalSessionFiles,
    IReadOnlyList<SessionFileEntry> GlobalSkillDirectories,
    IReadOnlyList<SessionFileEntry> GlobalWorkflowDirectories,
    ProviderCatalogProbe? ProviderProbe = null,
    AppDatabase? Database = null,
    LocalModelsHost? LocalModels = null,
    LocalModelPreferences? LocalModelPreferences = null);

/// <summary>Composition root for the desktop frontend: shared core + desktop-specific seams.
///     Startup loads settings from app preferences (provider API keys live DPAPI-
///     protected in the same app database) and shows the shell immediately;
///     each agent opened in the bound workspace builds an isolated <see cref="AgentSession"/> whose directory
///     roots path resolution, workspace identity, and — when an AGENTS.md exists there — a
///     verbatim system-prompt injection announcing it as read. Startup infrastructure
///     failures surface as an error dialog followed by exit code 1; a missing key is NOT
///     one — the unkeyed provider simply is not offered.</summary>
internal static class DesktopHost
{
  /// <summary>Background-thread-safe preparation: settings loaded from app preferences,
  ///     key recovery, and the provider-aware session factory. Constructs NO Avalonia
  ///     controls (they are thread-affine and must be built on the UI thread via
  ///     <see cref="CreateMainWindow"/>). No workspace is required up front: agents are
  ///     opened per tab from the shell.</summary>
  /// <param name="database">The app-owned database to prepare against, or null for the one the
  ///     host resolves for itself. A caller that already holds the file names it, which is what
  ///     keeps preparation testable without a process-wide variable deciding where it writes.
  ///     </param>
  public static async Task<DesktopBootstrap> PrepareAsync(AppDatabase? database = null)
  {
    // ONE app-owned database for every opened session (rows are keyed by workspace id).
    database ??= new AppDatabase();

    // Issue #298: dead preference rows left behind by deleted features are swept at
    // startup. The APP owns the schema and is the only writer that migrates, so this is
    // the one place the sweep can run without fighting the guest child host for the
    // schema lock. A sweep failure is reported and the app opens anyway - a cleanup is
    // never a reason to refuse to start.
    await SweepDeadPreferencesAsync(database);

    SqliteAppPreferenceStore preferences = new(database);
    IApiKeyProtector protector = new DpapiKeyProtector();

    // Non-secret settings load from app preferences — the single configuration source.
    AgentSettings settings = await AgentSettingsLoader.LoadAsync(preferences);
    settings = settings.WithApiKeys(
        await LoadKeyAsync(preferences, protector, OpenRouterSettings.PreferenceKey))
        .WithManagementKey(await LoadKeyAsync(preferences, protector,
            OpenRouterSettings.ManagementKeyPreferenceKey))
        // The Cloudflare credential is APP-WIDE like the OpenRouter key, and it is overlaid
        // here for the same reason: it is a secret, so it is stored protected and never
        // read by the loader.
        .WithCloudflareCredential(
            await LoadProtectedKeyAsync(preferences, protector, CloudflareSettings.AccountIdPreferenceKey),
            await LoadProtectedKeyAsync(preferences, protector, CloudflareSettings.ApiTokenPreferenceKey));
    CommitStyle commitStyle = await LoadCommitStyleAsync(preferences);

    // The app-side watchdog (loop, policy, RSS monitor) runs the SAME configured knobs
    // the child host receives through the settings JSON — never hardcoded defaults.
    WatchdogOptions watchdogOptions = settings.Watchdog?.ToOptions() ?? WatchdogOptions.Default;

    // The Sessions dialog reads the shared store directly — it must work with zero
    // tabs open, i.e. outside any per-session container.
    // Removed-provider rows (e.g. a session persisted under the retired z.ai provider)
    // are not resumable, so the catalog omits them rather than listing a dead entry.
    // The handler is UNSCOPED here and scoped by each shell: one handler serves every
    // window in the process, and a window lists only its own workspace.
    SessionCatalogQueryHandler catalog = new(new SqliteAgentStore(database), Providers.IsKnown);

    // The launcher opens the app Settings window before any shell exists, so the prefill it
    // needs is read HERE, from the same store the shell would read it from.
    IReadOnlyList<SessionFileEntry> globalSessionFiles =
        await ReadSessionFilesAsync(preferences, SessionFilePreferences.GlobalKey);
    IReadOnlyList<SessionFileEntry> globalSkillDirectories =
        await ReadSessionFilesAsync(preferences, SkillDirectoryPreferences.GlobalKey);
    IReadOnlyList<SessionFileEntry> globalWorkflowDirectories =
        await ReadSessionFilesAsync(preferences, WorkflowDirectoryPreferences.GlobalKey);

    return new DesktopBootstrap(
        new AgentSessionFactory(settings, database),
        settings,
        ResolvePreferredProvider(),
        preferences,
        protector,
        catalog,
        commitStyle,
        new SqliteWatchdogEventStore(database),
        watchdogOptions,
        SignInFor,
        new RetentionSweep(database, preferences, TimeProvider.System),
        new SqliteRecentWorkspaceStore(database),
        await preferences.GetAsync(PathToolPreferences.Key),
        await preferences.GetAsync(RetentionSweep.WindowHoursKey),
        globalSessionFiles,
        globalSkillDirectories,
        globalWorkflowDirectories,
        new ProviderCatalogProbe(database),
        database,
#pragma warning disable CA2000 // the bootstrap owns the host for the process's lifetime
        new LocalModelsHost(),
#pragma warning restore CA2000
        new LocalModelPreferences(
            await preferences.GetAsync(LlamaCppPreferences.ServerPathKey),
            await preferences.GetAsync(LlamaCppPreferences.ModelsDirectoryKey),
            await LoadProtectedKeyAsync(preferences, protector, LlamaCppPreferences.HuggingFaceTokenKey)));
  }

  /// <summary>Builds the OpenRouter sign-in for a base URL: the browser is the OS default
  ///     handler, and the key is minted by the provider and handed back to the dialog - it is
  ///     stored by the ordinary settings save, exactly like a key the user typed.</summary>
  private static OpenRouterSignIn SignInFor(Uri baseUrl)
  {
    OpenRouterConfiguration config = new(string.Empty, baseUrl);
    // The client's lifetime is the sign-in's: the exchange holds it for every request the
    // flow makes, and a sign-in is a handful of calls, so a shared pool buys nothing.
#pragma warning disable CA2000 // the exchange owns the client for the flow's lifetime
    HttpClient http = new() { Timeout = TimeSpan.FromSeconds(30) };
#pragma warning restore CA2000
    OpenRouterAppAttribution.Apply(http);
    return new OpenRouterSignIn(new OpenRouterCodeExchange(http, config), config,
        url => MarkdownLinkLauncher.TryOpen(url.ToString()));
  }

  /// <summary>Issue #298: removes preference rows whose feature was deleted and logs what
  ///     went. Silent when there was nothing to remove (a startup line about nothing is
  ///     noise); a storage failure is reported in the same place and never blocks startup.</summary>
  private static async Task SweepDeadPreferencesAsync(AppDatabase database)
  {
    Result<IReadOnlyList<string>> swept =
        await DeadPreferenceSweep.SweepAsync(database).ConfigureAwait(false);
    if (!swept.IsSuccess)
    {
      await Console.Error.WriteLineAsync(
          $"dead preference sweep failed: [{swept.Error?.Code}] {swept.Error?.Message}");
      return;
    }

    if (DeadPreferenceSweep.DescribeOutcome(swept.Value) is { } message)
    {
      await Console.Error.WriteLineAsync(message);
    }
  }

  /// <summary>Recovers one stored key: absent stays null; undecryptable (corrupted or
  ///     foreign blob) reads as absent with a stderr note, never a crash. The rule lives in
  ///     <see cref="ProviderCredentialReader"/> so every frontend reads a credential the same
  ///     way.</summary>
  private static Task<string?> LoadKeyAsync(
      SqliteAppPreferenceStore preferences, IApiKeyProtector protector, string preferenceKey)
      => ProviderCredentialReader.ReadAsync(preferences, protector, preferenceKey, Console.Error.WriteLine);

  /// <summary>Recovers a stored protected secret, distinguishing 'nothing stored' from
  ///     'stored but unreadable'.</summary>
  private static Task<string?> LoadProtectedKeyAsync(
      SqliteAppPreferenceStore preferences, IApiKeyProtector protector, string preferenceKey)
      => ProviderCredentialReader.ReadProtectedAsync(preferences, protector, preferenceKey,
          Console.Error.WriteLine);

  /// <summary>Recovers the stored commit style: absent stays at the Conventional
  ///     default; an unrecognized stored value logs to stderr and falls back to the
  ///     default for the PREFILL only — the tool side surfaces the typed error if a
  ///     commit actually runs against corrupt data.</summary>
  private static async Task<CommitStyle> LoadCommitStyleAsync(SqliteAppPreferenceStore preferences)
  {
    string? stored = await preferences.GetAsync(AppPreferenceCommitStyleProvider.PreferenceKey);
    Result<CommitStyle> resolved = CommitStylePreference.Resolve(stored);
    if (!resolved.IsSuccess)
    {
      await Console.Error.WriteLineAsync(
          $"stored '{AppPreferenceCommitStyleProvider.PreferenceKey}' value '{stored}' is not a valid commit style; using the conventional default");
      return CommitStyle.Conventional;
    }

    return resolved.Value;
  }

  /// <summary>The provider a new agent opens on: OpenRouter, the only provider.</summary>
  private static string ResolvePreferredProvider() => Providers.OpenRouter;

  /// <summary>Defers shutdown while startup runs. Between framework initialization and
  ///     the main window being shown, NO window exists yet except transient helpers (the
  ///     folder-picker host); under Avalonia's default OnLastWindowClose mode, closing
  ///     one of those with nothing else open shuts the app down mid-startup. While
  ///     deferred, only explicit <c>desktop.Shutdown(...)</c> calls end the app.</summary>
  public static void DeferShutdownDuringStartup(
      IClassicDesktopStyleApplicationLifetime desktop)
  {
    ArgumentNullException.ThrowIfNull(desktop);
    desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
  }

  /// <summary>Restores window-close-driven shutdown once a real main window exists.
  /// Call on the UI thread immediately after the main window is shown.</summary>
  public static void EnableWindowCloseShutdown(
      IClassicDesktopStyleApplicationLifetime desktop)
  {
    ArgumentNullException.ThrowIfNull(desktop);
    desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
  }

  /// <summary>Builds the shell view-model, the main window and the session that owns both.
  ///     MUST run on the UI thread — Avalonia controls are thread-affine (calling this
  ///     off-thread throws "Call from invalid thread"). No agent exists yet: the window opens
  ///     on the empty shell and tabs appear as the user opens agents in the workspace.</summary>
  /// <param name="boot">The bootstrap prepared off the UI thread.</param>
  /// <param name="workspaceRoot">The workspace the window is bound to for its whole life.</param>
  public static DesktopSession CreateMainWindow(DesktopBootstrap boot, string workspaceRoot)
  {
    ArgumentNullException.ThrowIfNull(boot);
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
    Dispatcher.UIThread.VerifyAccess();

    // No session delegate is injected: the shell derives it from the factory so
    // saved keys rebind future opens.
    // The loop, policy, and RSS monitor run the SAME configured knobs the child host
    // receives — never hardcoded defaults.
    WatchdogOptions watchdogOptions = boot.WatchdogOptions;
    WatchdogLoop watchdogLoop = new(watchdogOptions.TickInterval, TimeProvider.System);
    WatchdogPolicy policy = WatchdogPolicyFactory.FromOptions(watchdogOptions);

    // The shell view-model, captured for the callbacks below that outlive its construction.
    MainViewModel? vmRef = null;

    // Process-lifetime RSS watch: observes the app for as long as the window is open,
    // tabs or no tabs — the 14 GB incident surfaced exactly that blind spot. The host
    // records breaches into the shared audit; the app process is the single RSS owner
    // (in-process children live inside this one number; a remote ChildHost would own
    // its own sampler).
    // The escalation reaches the shell's own warning bar: the breach is about the APP, so it
    // must surface whichever tab is open (issue #382). vm is assigned by the time this runs.
    ProcessRssMonitor rssMonitor = new(new ProcessMetrics(), boot.WatchdogEvents, watchdogOptions,
        TimeProvider.System, message => vmRef?.WarnApp(message));

    WatchdogServices ServicesFor(AgentSession session) => new(
        session.Services.GetRequiredService<IAgentStore>(),
        session.ChildRuntime,
        session.Services.GetRequiredService<IAgentHeartbeat>(),
        session.Services.GetRequiredService<IWatchdogEventStore>(),
        policy, watchdogOptions, TimeProvider.System,
        session.Services.GetService<IAgentEvents>(),
        session.Services.GetService<AgentSupervisorRegistry>());

    // THE WORKSPACE'S OWN UI. The view-model watches the entry file and compiles nothing until
    // the UI tab is opened, so a workspace without a UI pays one shallow directory watch and its
    // UI tab shows the placeholder page.
    // THE SHELL'S ACTING SEAMS ARE INSTALLED AFTER THE SHELL EXISTS: the UI's context is
    // resolved only when its tab is first opened, so the carrier is filled in between.
    WorkspaceUiHostCarrier uiHost = new();
    WorkspaceUiViewModel workspaceUi = boot.Database is { } appDatabase
        ? new(workspaceRoot, () => WorkspaceUiContextFactory.Create(boot.Settings, workspaceRoot,
            appDatabase, uiHost.Host))
        : new(workspaceRoot);

    MainViewModel vm = new(
        createSession: null,
        new MainViewModelOptions
        {
          WorkspaceRoot = workspaceRoot,
          WorkspaceUi = workspaceUi,
          PreferredProviderId = boot.PreferredProviderId,
          CommitStyle = boot.CommitStyle,
          Preferences = boot.Preferences,
          Settings = boot.Settings,
          SessionFactory = boot.Sessions,
          ApiKeyProtector = boot.ApiKeys,
          ProviderSignIn = boot.OpenRouterSignIn,
          ProviderProbe = ProbeFrom(boot),
          LocalModels = boot.LocalModels,
          LocalModelPreferences = boot.LocalModelPreferences,
          SessionCatalog = boot.Catalog,
          SessionOpened = session => watchdogLoop.Attach(session.RootId,
              new AgentWatchdog(ServicesFor(session))),
          SessionClosed = rootId => watchdogLoop.Detach(rootId),
          // THE WORKSPACE'S OWN SERVICES, built from the shared database: the views and dialogs
          // the window shows before any agent exists read them.
          WorkspaceServicesFactory = boot.Database is { } database
              ? settings => WorkspaceComposition.CreateWorkspace(settings ?? boot.Settings, workspaceRoot, database)
              : null,
        });
    vmRef = vm;
    uiHost.Install(vm.UiHost);
    // Spec D4/D14: the resource governor runs on its OWN fast clock, independent of
    // the one-minute agent-idle watchdog: the watchdog asks 'is a sub-agent stuck?',
    // the governor asks 'is the machine filling up?' every couple of seconds. It is
    // the component that acts BEFORE the app becomes unusable.
    // The observation reads each open conversation's HOST process (every conversation
    // runs in its own host process, spec D6) plus the app process itself.
    ResourceHostObservation observation = new(() => LiveHosts(vm));
    ResourceHostEnactment enactment = new(conversationId => FindHost(vm, conversationId));

    // The indicator shows the conversation's NAME, not its id: a raw id is not a
    // name, and a full id is not a name either.
    vm.Resource.ConversationNames = conversationId => vm.Tabs
        .SelectMany(tab => tab.Snapshot())
        .Where(cell => string.Equals(cell.RootId.ToString(), conversationId, StringComparison.Ordinal))
        .Select(cell => cell.Title)
        .FirstOrDefault();
    // The details the indicator reveals are THIS workspace's: the governor stamps the rows
    // it writes with the workspace it runs for, and the feed reads only those rows back.
    string workspaceId = WorkspaceIdentity.For(workspaceRoot);
    ResourceGovernor governor = new(
        new MachineResources(), observation, enactment, boot.WatchdogEvents,
        watchdogOptions, TimeProvider.System,
        new ResourceGovernorScope(workspaceId, () => vm.OpenConversationCount));
    ResourceIndicatorFeed feed = new(vm.Resource, observation, boot.WatchdogEvents, workspaceId);
    ResourceGovernorLoop resourceLoop = new(governor, governor.RecommendedInterval, TimeProvider.System,
        async tick =>
        {
          // The tick arrives on the governor's background clock; the chrome is
          // UI-thread-only, so the update is marshalled there.
          await Dispatcher.UIThread.InvokeAsync(
              async () => await feed.PublishAsync(tick, CancellationToken.None)).ConfigureAwait(false);
        });

    MainWindow window = new(vm);

    // Named decision (CA2000): the source belongs to the SESSION, which cancels and disposes it
    // on close - disposal races a cancel arriving on the same close event, and every loop
    // observes the token only before the window can close, so a late touch cannot occur.
#pragma warning disable CA2000 // The DesktopSession owns the source and disposes it.
    CancellationTokenSource loopSource = new();
#pragma warning restore CA2000 // The DesktopSession owns the source and disposes it.
    List<Task> loops =
    [
        .. StartBackgroundLoops(loopSource.Token,
            (watchdogLoop.RunAsync, "watchdog loop"),
            (resourceLoop.RunAsync, "resource governor loop"),
            (rssMonitor.RunAsync, "rss monitor")),
        .. StartBackgroundLoops(loopSource.Token,
            (RetentionLoopFor(boot.Retention, vmRef), "retention loop")),
    ];
    return new DesktopSession(window, vm, loopSource, loops);
  }

  /// <summary>Builds the launcher view-model and window over the bootstrap's recent-workspace
  ///     store. MUST run on the UI thread — Avalonia controls are thread-affine.</summary>
  /// <param name="boot">The bootstrap prepared off the UI thread.</param>
  public static LauncherWindow CreateLauncherWindow(DesktopBootstrap boot)
  {
    ArgumentNullException.ThrowIfNull(boot);
    Dispatcher.UIThread.VerifyAccess();
    return new LauncherWindow(
        new LauncherViewModel(boot.Recents, boot.Settings.HasOpenRouter));
  }

  /// <summary>The settings prefill built from the bootstrap alone, so the launcher can open the
  ///     app Settings window before any shell exists. Every value is read from the same store the
  ///     shell reads it from, so the two surfaces open on the same state.</summary>
  /// <param name="boot">The bootstrap prepared off the UI thread.</param>
  /// <param name="applyLocalAddress">Applies a local server address the harness's own
  ///     llama.cpp server started or stopped, or null when the host offers no such action.
  ///     </param>
  public static SettingsValues SettingsValuesFrom(DesktopBootstrap boot,
      Func<string?, Task>? applyLocalAddress = null)
  {
    ArgumentNullException.ThrowIfNull(boot);
    AgentSettings settings = boot.Settings;
    (string? accountId, string? apiToken, string? gatewayId) = CloudflarePrefill(settings);
    LocalModelPreferences localModels = boot.LocalModelPreferences ?? LocalModelPreferences.Empty;
    return new SettingsValues
    {
      OpenRouterKey = settings.OpenRouter.ApiKey,
      OpenRouterManagementKey = settings.OpenRouter.ManagementKey,
      CloudflareAccountId = accountId,
      CloudflareApiToken = apiToken,
      CloudflareGatewayId = gatewayId,
      OpenRouterBaseUrlText = settings.OpenRouter.BaseUrl.ToString(),
      LlamaCppServerPath = localModels.ServerPath,
      LlamaCppModelsDirectory = localModels.ModelsDirectory,
      HuggingFaceToken = localModels.HuggingFaceToken,
      CommitStyle = boot.CommitStyle,
      MaxConcurrentAgentsText =
          settings.SubAgents.MaxConcurrentAgents.ToString(CultureInfo.InvariantCulture),
      DefaultModelText = settings.SubAgents.DefaultModel,
      RootTurnIdleText = settings.SubAgents.RootTurnBudget?.Idle.ToString("c"),
      WatchdogTickText = settings.Watchdog?.TickInterval?.ToString("c"),
      WatchdogIdleText = settings.Watchdog?.IdleThreshold?.ToString("c"),
      WatchdogWrapUpText =
          settings.Watchdog?.MaxWrapUpAttempts?.ToString(CultureInfo.InvariantCulture),
      ComputerUse = settings.ComputerUse,
      RetentionWindowText = boot.RetentionWindowText,
      PathToolsText = boot.PathToolsText,
      GlobalSessionFiles = boot.GlobalSessionFiles,
      GlobalSkillDirectories = boot.GlobalSkillDirectories,
      GlobalWorkflowDirectories = boot.GlobalWorkflowDirectories,
      ToolsPage = () => new ToolsSettingsViewModel(boot.Preferences),
      LanguageServersPage = LanguageServersPageFactory.Create(boot.Preferences, workspaceRoot: null),
      LocalModelsPage = LocalModelsPageFactory.Create(boot.LocalModels, applyLocalAddress),
      ProviderSignInFactory = boot.OpenRouterSignIn,
      ProviderProbe = ProbeFrom(boot),
    };
  }

  /// <summary>The Cloudflare configuration as a settings surface opens with it: the account id,
  ///     the API token, and the optional AI Gateway id, each null when unset.</summary>
  /// <param name="settings">The settings the surface is bound to.</param>
  private static (string? AccountId, string? ApiToken, string? GatewayId) CloudflarePrefill(
      AgentSettings settings) =>
      (settings.Cloudflare?.AccountId, settings.Cloudflare?.ApiToken, settings.Cloudflare?.GatewayId);

  /// <summary>The catalog probe a settings surface offers, or null when this bootstrap wired
  ///     none. The pull is persisted into the same app database the sessions read their catalogs
  ///     from, so a credential tested with no workspace open is in force the moment one opens.
  ///     </summary>
  /// <param name="boot">The bootstrap prepared off the UI thread.</param>
  private static Func<ProviderProbeRequest, CancellationToken, Task<Result<ProviderProbeResult>>>?
      ProbeFrom(DesktopBootstrap boot)
  {
    ArgumentNullException.ThrowIfNull(boot);
    return boot.ProviderProbe is { } probe ? probe.ProbeAsync : null;
  }

  /// <summary>Starts each loop on the session's token, with one fault reporter each: a loop that
  ///     throws must not take the host down silently, and the report names which loop it was.
  ///     </summary>
  /// <param name="ct">The session's token every loop observes.</param>
  /// <param name="loops">Each loop's run method and the name its fault is reported under.</param>
  /// <returns>One task per loop, so the session can account for what it started.</returns>
  private static List<Task> StartBackgroundLoops(CancellationToken ct,
      params (Func<CancellationToken, Task> Run, string Name)[] loops)
  {
    List<Task> started = [];
    foreach ((Func<CancellationToken, Task> run, string name) in loops)
    {
      // Named decision (CA2016, S8949): the token reaches each loop through 'run'; the
      // continuation deliberately uses CancellationToken.None so a fault that happens after
      // the token fires is still reported.
      Task loop = Task.Run(() => run(ct), CancellationToken.None);
      _ = loop.ContinueWith(
          ReportFault(name),
          CancellationToken.None,
          TaskContinuationOptions.OnlyOnFaulted,
          TaskScheduler.Default);
      started.Add(loop);
    }

    return started;
  }

  /// <summary>The continuation that reports one loop's fault, named so the line says which loop
  ///     it was.</summary>
  /// <param name="name">The loop's name.</param>
  private static Action<Task> ReportFault(string name) =>
      t => _ = Console.Error.WriteLineAsync(name + " faulted: " + t.Exception);


  /// <summary>The retention job (issue #246): a maintenance sweep, not a model-driven one.
  ///     <para>ITS REPORTS REACH THE SHELL'S WARNING BAR: a run that reclaimed space is a fact
  ///     the user can check, and one that could not is a fact they should see.</para></summary>
  /// <param name="retention">The configured sweep.</param>
  /// <param name="vm">The shell the reports surface on.</param>
  private static Func<CancellationToken, Task> RetentionLoopFor(IRetentionService retention,
      MainViewModel? vm)
  {
    RetentionLoop loop = new(retention,
        report => vm?.WarnApp("retention reclaimed "
            + report.BytesReclaimed.ToString(CultureInfo.InvariantCulture) + " bytes by deleting "
            + report.RowsDeleted.ToString(CultureInfo.InvariantCulture) + " rows older than "
            + report.Cutoff.ToString("u", CultureInfo.InvariantCulture)),
        message => vm?.WarnApp("retention run failed: " + message));
    return loop.RunAsync;
  }

  /// <summary>Reads one stored file list for the launcher's settings prefill. Unset or
  ///     unparseable text prefills as an empty list: the prefill never fails a startup.</summary>
  /// <param name="preferences">The store the list lives in.</param>
  /// <param name="key">The preference key.</param>
  private static async Task<IReadOnlyList<SessionFileEntry>> ReadSessionFilesAsync(
      SqliteAppPreferenceStore preferences, string key)
  {
    string? stored = await preferences.GetAsync(key).ConfigureAwait(false);
    Result<IReadOnlyList<SessionFileEntry>> parsed = SessionFilePreferences.Parse(stored);
    return parsed.IsSuccess ? parsed.Value : [];
  }


  /// <summary>The live conversation hosts: one handle per open tab whose host process
  ///     is running. A tab whose host has not started (or has died) contributes
  ///     nothing - the observation then reports that conversation as absent rather
  ///     than counting some other process's memory as its own.</summary>
  private static List<ResourceHostHandle> LiveHosts(MainViewModel vm)
  {
    List<ResourceHostHandle> handles = [];
    foreach (AgentSession container in LiveContainers(vm))
    {
      RemoteHostSupervisor? supervisor = container.Services.GetService<RemoteHostSupervisor>();
      if (supervisor?.HostProcessId is { } processId)
      {
        handles.Add(new ResourceHostHandle(container.RootId.ToString(), processId));
      }
    }

    return handles;
  }

  /// <summary>Every live session this window holds, one per agent card.
  ///     <para>EVERY CARD, NOT THE GRID'S FIRST: a window holds one grid of several agents, so
  ///     reading the grid's own container would see one host and report the others as absent -
  ///     the governor would then neither account for their memory nor be able to stop them.
  ///     </para></summary>
  /// <param name="vm">The window's shell.</param>
  private static IEnumerable<AgentSession> LiveContainers(MainViewModel vm)
      => vm.Tabs.SelectMany(tab => tab.Snapshot())
          .Select(cell => cell.Container)
          .OfType<AgentSession>();

  /// <summary>The supervisor owning one conversation's host, by conversation id. Null
  ///     when no open tab serves that conversation - the enactment then refuses with a
  ///     named error instead of acting on the wrong host.</summary>
  private static ResourceHostRegistration? FindHost(MainViewModel vm, string conversationId)
  {
    foreach (AgentSession container in LiveContainers(vm))
    {
      if (!string.Equals(container.RootId.ToString(), conversationId, StringComparison.Ordinal))
      {
        continue;
      }

      RemoteHostSupervisor? supervisor = container.Services.GetService<RemoteHostSupervisor>();
      return supervisor is null
          ? null
          : new ResourceHostRegistration(conversationId)
          {
            HostProcessId = supervisor.HostProcessId,
            StopHost = supervisor.StopHost,
          };
    }

    return null;
  }

  /// <summary>Shows the startup-error dialog on the UI thread and shuts down with exit code 1
  ///     when it closes. Safe to call from any thread.</summary>
  public static async Task ShowErrorAndExitAsync(
      IClassicDesktopStyleApplicationLifetime desktop, string message)
  {
    await Dispatcher.UIThread.InvokeAsync(() =>
    {
      Button exit = new() { Content = "Exit" };
      Window dialog = new()
      {
        Title = "eThang Agent — startup error",
        SizeToContent = SizeToContent.WidthAndHeight,
        CanResize = false,
        Content = new StackPanel
        {
          Margin = new Avalonia.Thickness(24),
          Spacing = 16,
          Children =
                {
                        new TextBlock
                        {
                            Text = message,
                            TextWrapping = TextWrapping.Wrap,
                            MaxWidth = 480,
                        },
                        exit,
                },
        },
      };
      exit.Click += (_, _) => dialog.Close();
      dialog.Closed += (_, _) => desktop.Shutdown(1); // non-zero exit per spec
      dialog.Show();
    });
  }

  /// <summary>Wraps a turn runner so each turn executes on the worker pool. The agent
  /// loop must never run on the UI thread: its awaits would post back to Avalonia's
  /// SynchronizationContext, and one sync-blocking tool or script would deadlock the
  /// app (observed in production as a frozen turn with nothing persisted). UI updates
  /// flow back only through the stream sink, which marshals
  /// explicitly onto the dispatcher.</summary>
  public static TurnRunner OffUiThread(TurnRunner inner)
  {
    return (command, ct, callbacks, notice) =>
    {
      // Suppress the execution context along with the thread switch: Task.Run alone
      // still flows the caller's SynchronizationContext (.NET 6+), which would pin
      // the domain loop's continuations to the UI pump.
      Task<Result<string>> scheduled;
      using (ExecutionContext.SuppressFlow())
      {
        scheduled = Task.Run(() => inner(command, ct, callbacks, notice));
      }

      return scheduled;
    };
  }
}
