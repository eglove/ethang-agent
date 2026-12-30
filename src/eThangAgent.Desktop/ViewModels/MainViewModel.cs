using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eThangAgent.Agent.Application;
using eThangAgent.Agent.Application.Sessions;
using eThangAgent.AgentDomain;
using eThangAgent.Cloudflare.ACL;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.Shell;
using eThangAgent.Desktop.Streaming;
using eThangAgent.FileSystem.ACL;
using eThangAgent.ModelDomain;
using eThangAgent.OpenRouter.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;
using eThangAgent.StateDomain;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain;
using eThangAgent.ToolDomain.Mcp;
using eThangAgent.Transport.ACL;
using eThangAgent.WorkflowDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop.ViewModels;

internal delegate Task<Result<string>> TurnRunner(
    SendMessageCommand command,
    CancellationToken ct,
    TurnCallbacks? callbacks,
    Action<string>? onNotice = null);

/// <summary>Session creation WITH a conversation seed (issue #234): a session started from
///     a rendered brief needs its own seam — the plain creation delegate cannot express it. A
///     host that supplies only the plain delegate keeps every other path working and reports
///     the seeded launch as unavailable, which is honest: it has no store to seed.</summary>
internal delegate Task<Result<AgentSession>> SeededSessionCreator(
    string workspaceRoot,
    string providerName,
    IReadOnlyList<Message>? seed,
    string? anchorRoot = null);

/// <summary>Optional shell configuration for <see cref="MainViewModel"/>. Every member
///     is an optional seam or default override whose null behaves exactly as the
///     former absent parameter: providers fall back to the built-in list, the provider
///     choice to the first configured one, the preference store and key
///     protector remember/persist nothing, the stream sink falls back to the session
///     view-model's own marshaling, and a null settings/factory pair disables settings
///     editing (prebuilt-session hosts own their configuration).</summary>
internal sealed record MainViewModelOptions
{
  /// <summary>The workspace this shell is bound to for its whole life, or null for a host
  ///     that binds none. Normalized through <see cref="WorkspaceIdentity.Normalize"/> at
  ///     construction, so every surface downstream compares one spelling of one directory.</summary>
  public string? WorkspaceRoot { get; init; }

  /// <summary>This workspace's own UI. Null = the host wired no UI view-model, so the UI
  ///     tab shows its placeholder page and nothing is compiled.</summary>
  public WorkspaceUiViewModel? WorkspaceUi { get; init; }

  /// <summary>Builds the bound workspace's own services — the seams its views and dialogs read
  ///     before any agent exists. Null (a host with no workspace composition, or a test) leaves
  ///     those views in their unavailable state rather than failing the shell.</summary>
  public Func<AgentSettings?, WorkspaceServices>? WorkspaceServicesFactory { get; init; }

  /// <summary>Host hook fired when a session tab opens (after Tabs.Add): the watchdog host
  ///     attaches the session's container-scoped watchdog here. Null: no-op (tests, hosts
  ///     without a watchdog).</summary>
  public Action<AgentSession>? SessionOpened { get; init; }

  /// <summary>Host hook fired when a session tab closes, before the container is disposed.</summary>
  public Action<AgentId>? SessionClosed { get; init; }

  /// <summary>Providers the dialog offers when no settings snapshot is injected;
  ///     ignored (derived from the snapshot) otherwise.</summary>
  public IReadOnlyList<ProviderOption>? AvailableProviders { get; init; }

  /// <summary>Provider the dialog pre-selects; falls back to the first configured
  ///     one when absent or no longer configured.</summary>
  public string? PreferredProviderId { get; init; }

  /// <summary>Optional preference store persisting the last-chosen provider and the
  ///     protected API keys (test seam: when null, opens still work and nothing is
  ///     remembered).</summary>
  public IAppPreferenceStore? Preferences { get; init; }

  /// <summary>Commit style the settings modal prefills; the host loads it from the
  ///     preference store at startup (async) and passes it in. Null (hosts that load
  ///     nothing) means the Conventional default — the same one the tool side uses.</summary>
  public CommitStyle? CommitStyle { get; init; }

  /// <summary>Optional stream-sink override for every opened session (test seam).
  ///     When null, production self-marshaling applies per session view-model.</summary>
  public Func<UiStreamEvent, Task>? UiStreamSink { get; init; }

  /// <summary>Marshals a cell mutation onto the UI thread (test seam). Null = the Avalonia
  ///     UI-thread dispatcher (production). A headless test injects a synchronous executor so
  ///     the agent-cell feed is drivable without a window, the same seam
  ///     <see cref="AgentSessionViewModelOptions.UiMarshal"/> provides per session.</summary>
  public Action<Action>? UiMarshal { get; init; }

  /// <summary>Current settings snapshot; enables settings editing.</summary>
  public AgentSettings? Settings { get; init; }

  /// <summary>Factory rebound when saved keys change; pairs with
  ///     <see cref="Settings"/>.</summary>
  public AgentSessionFactory? SessionFactory { get; init; }

  /// <summary>Protects keys before they reach durable storage. When null (tests),
  ///     key saves are not persisted at all.</summary>
  public IApiKeyProtector? ApiKeyProtector { get; init; }

  /// <summary>Pulls one vendor's model catalog with credential values that are not saved yet,
  ///     so the settings dialog can prove a key and fill the model search in one action. Null
  ///     (tests, hosts with no app database) means the dialog offers no Test button.</summary>
  public Func<ProviderProbeRequest, CancellationToken, Task<Result<ProviderProbeResult>>>?
      ProviderProbe
  { get; init; }

  /// <summary>Builds the provider sign-in for a base URL. When null (tests, hosts without
  ///     a browser), the settings modal offers no sign-in and the key field is the only way
  ///     in.</summary>
  public Func<Uri, IProviderSignIn>? ProviderSignIn { get; init; }

  /// <summary>Lists resumable root sessions for the Sessions dialog. When null (hosts
  ///     that compose sessions without a shared store), the Sessions entry reports the
  ///     catalog as unavailable.
  ///     <para>THE CATALOG IS UNSCOPED HERE AND SCOPED BY THE SHELL: the same handler serves
  ///     every window in the process, and each window lists only its own workspace through
  ///     <see cref="WorkspaceRoot"/>. A handler bound at the composition root would bind one
  ///     window's workspace for all of them.</para></summary>
  public SessionCatalogQueryHandler? SessionCatalog { get; init; }

  /// <summary>Session creation that can SEED the new conversation (issue #234): a chain
  ///     step's session starts from its rendered brief. Null falls back to the plain creation
  ///     delegate with no seed, which serves every unseeded path; a chain launch then reports
  ///     the seeded launch as unavailable instead of silently dropping the brief it exists to
  ///     carry.</summary>
  public SeededSessionCreator? SeededSessionCreator { get; init; }

  /// <summary>Reopens a persisted session by id (test seam). Null falls back to the session
  ///     factory's own resume, which is the production path; a host that composed its sessions
  ///     itself has no factory and reports resume as unavailable.</summary>
  public Func<AgentId, Task<Result<AgentSession>>>? ResumeSessionCreator { get; init; }

  /// <summary>Replaces the container's language-server installer for every surface this shell
  ///     builds — the session's per-workspace prompt and the language-servers page both read it,
  ///     so one install action drives both. Null (production) uses the container's own
  ///     registration.</summary>
  public ILanguageServerInstaller? LanguageInstaller { get; init; }
}

/// <summary>What the Model Settings dialog opens on: the preferences its knobs edit, the
///     provider they are keyed by, the model section's seams, and the stored knob texts the
///     dialog prefills from.</summary>
/// <param name="Preferences">The preferences the dialog's knobs edit.</param>
/// <param name="ProviderName">The provider the settings are keyed by.</param>
/// <param name="ModelSection">The model section's seams, or null when no catalog is reachable.</param>
/// <param name="StoredKnobs">The persisted knob texts, or null when nothing is stored.</param>
internal sealed record ModelSettingsTarget(
    SessionModelPreferences Preferences,
    string ProviderName,
    ModelSectionSeams? ModelSection,
    IReadOnlyDictionary<string, string>? StoredKnobs);

/// <summary>Shell-level state for the main window: the left menu bar (New Agent, Sessions,
///     the per-tab Model and Effort entries, and the bottom-anchored Settings entry) and the
///     open agent tabs. The window is bound to ONE workspace for its whole life, so every tab
///     belongs to that folder and the strip expresses no workspace choice; each tab owns an
///     <see cref="AgentSessionViewModel"/>
///     bound to its own isolated <see cref="AgentSession"/> created through the injected
///     provider-aware session-factory hook. 'Sessions' lists every persisted root session
///     (newest first, already-open ones greyed); confirming one resumes it — the persisted
///     transcript replays into the tab — while a plain open always starts a FRESH session
///     (never an automatic resume). A workspace holds many sessions; resume targets one
///     session id. The Model entry shows the selected tab's model picker and the Effort
///     entry its effort picker: confirming applies the choice to the session (from the
///     next turn, root and children alike) and persists it per workspace + provider, so
///     reopening the same directory restores it. The settings modal edits the provider
///     API keys: saving persists them (protected) and rebuilds the factory so future
///     opens use the new keys — already-open tabs keep the credentials they were created
///     with. The shell itself holds no agent state. A static
///     <see cref="ForPrebuiltSessionAsync"/> keeps single-session hosts and tests simple
///     while tabs remain the primary surface.</summary>
internal sealed partial class MainViewModel : ObservableObject
{
  // The delegate reads _sessionFactory at invocation time, so a settings-save rebind
  // reaches future opens without touching this field.
  private readonly Func<string, string, Task<Result<AgentSession>>> _createSession;

  /// <summary>Creation WITH a conversation seed (issue #234). Derived from the same
  ///     factory as <see cref="_createSession"/> when one is wired, so a settings-save
  ///     rebind reaches it too; a host that supplied only a plain creation delegate has
  ///     none, and a handoff then reports the seeded launch as unavailable.</summary>
  private readonly SeededSessionCreator? _createSeededSession;

  /// <summary>Optional preference store persisting the last-chosen provider and the
  ///     protected API keys (test seam: when null, opens still work and nothing is
  ///     remembered). Readable by the surfaces the shell builds: the tools page is app-scoped
  ///     state with no workspace of its own, so it uses this rather than a tab's preferences.</summary>
  public IAppPreferenceStore? AppPreferences { get; }

  /// <summary>Optional stream-sink override for every opened session (test seam).
  ///     When null, production self-marshaling applies per session view-model.</summary>
  private readonly Func<UiStreamEvent, Task>? _streamSink;

  /// <summary>Marshals an agent-cell mutation onto the UI thread. Production posts through
  ///     the Avalonia dispatcher; a headless test injects a synchronous executor, because a
  ///     posted action would never run without a dispatcher loop.</summary>
  private readonly Action<Action> _uiMarshal;

  /// <summary>The language-server installer this shell hands to every surface it builds, or null
  ///     to use each session container's own registration.</summary>
  private readonly ILanguageServerInstaller? _languageInstaller;

  /// <summary>Optional API-key protector guarding durable storage (test seam: when
  ///     null, keys are never persisted — plaintext must never reach the store).</summary>
  private readonly IApiKeyProtector? _keyProtector;

  /// <summary>Current settings snapshot. Null together with a null factory disables
  ///     settings editing (prebuilt-session hosts own their configuration).</summary>
  private AgentSettings? _settings;

  /// <summary>Optional host hooks for the watchdog host: attach/detach per-session
  ///     watchdogs as tabs open and close. Null (tests, hosts without one): no-op.</summary>
  private readonly Action<AgentSession>? _sessionOpened;
  private readonly Action<AgentId>? _sessionClosed;

  /// <summary>Factory rebound via <see cref="AgentSessionFactory.WithSettings"/> when
  ///     saved keys change; the creation delegate always reads the current instance.</summary>
  private AgentSessionFactory? _sessionFactory;

  /// <summary>Lists resumable sessions for the Sessions dialog (null when the host
  ///     has no shared store — the dialog then reports the catalog unavailable).</summary>
  private readonly SessionCatalogQueryHandler? _sessionCatalog;

  /// <summary>Builds the bound workspace's own services from the current settings, or null
  ///     when the host wired no workspace composition.</summary>
  private Func<AgentSettings?, WorkspaceServices>? _workspaceServicesFactory;

  /// <summary>The window's own views, over the workspace's services rather than any agent's.
  ///     <para>IT IS NOT THE TAB'S: an agent tab owns its own workbench, and the window shows
  ///     whichever one belongs to the selected tab. This one is what the window falls back to
  ///     with no tab open, and it outlives every tab so a closed tab can never leave the
  ///     window holding a disposed workbench.</para></summary>
  private WorkbenchViewModel? _workspaceWorkbench;

  /// <summary>Writes text to the clipboard, installed by the window that owns one: the
  ///     shell's own view-models have no top level to reach a clipboard through.</summary>
  internal Func<string, Task>? ClipboardWriter { get; set; }

  /// <summary>The bound workspace's own services, alive for the window's life and rebuilt when
  ///     the settings change. Null when unbound or when the host wired none.</summary>
  private WorkspaceServices? _workspaceServices;

  /// <summary>In-flight session starts (issue #234), keyed by the tab they land in. A
  ///     session-request launch is answered IMMEDIATELY but appended as a cell only when the
  ///     requesting turn goes idle, so the pending session needs a home in between; the map is
  ///     also the one-launch-per-tab guard (two launches racing for one tab would leave one
  ///     session orphaned in no tab at all).
  ///     <para>A GROUP'S MEMBERS ARE SEVERAL LAUNCHES FOR ONE TAB, so the guard is a COUNT per
  ///     tab rather than a presence: the launches are siblings in one tab, each with its own
  ///     session, and refusing the second would start one member of a group that declared
  ///     two.</para></summary>
  private readonly Dictionary<AgentTabViewModel, int> _pendingReplacements = [];

  /// <summary>How many session starts this shell has begun and not yet either attached or
  ///     disposed (issue #368).
  ///     <para>A START OWNS A HOST PROCESS FROM THE MOMENT ITS CONTAINER EXISTS, and that is
  ///     BEFORE any cell names it. A start's container build runs off the UI thread while the
  ///     shell can already be shutting down, so a shutdown that walked only the tabs would
  ///     return with a host nothing had asked to exit - the leak the guard reports. The count
  ///     is what lets shutdown WAIT for those starts rather than race them.</para></summary>
  private int _startsInFlight;

  /// <summary>Completes when the last in-flight start has attached or disposed its session, so
  ///     a shutdown can wait for it. Null when nothing is in flight.</summary>
  private TaskCompletionSource? _startsSettled;

  /// <summary>Guards the in-flight start count and its settle source. A start settles on the
  ///     thread that finished it, which is never the UI thread a shutdown runs on.</summary>
  private readonly Lock _startsGate = new();

  /// <summary>True once <see cref="ShutdownAllAsync"/> has begun (issue #368). A start that
  ///     finishes after that point is disposed instead of appended: the shutdown has already
  ///     walked its tabs, so a cell added afterwards would hold a host nothing disposes.</summary>
  private bool _shuttingDown;

  /// <summary>The teardown this shell has begun, or null before the first request. Every request
  ///     after the first awaits this one task, so the walk runs exactly once whatever asked for
  ///     it - the window's close and the rail's close-workspace share it.</summary>
  private Task? _shutdownTask;

  /// <summary>The close-workspace request this shell has begun, or null before the first. A
  ///     second request while it runs is the same request, so it awaits this task and the
  ///     teardown - and the notification that follows it - happen once.</summary>
  private Task? _closeWorkspaceTask;

  /// <summary>Resume hook mirroring the creation delegate: derived from the factory so
  ///     saved keys rebind future resumes; a host without a factory gets a structured
  ///     ResumeUnavailable failure instead of a crash.</summary>
  private readonly Func<AgentId, Task<Result<AgentSession>>> _resumeSession;

  /// <summary>The workspace this shell is bound to, normalized, or null when the host bound
  ///     none. Fixed at construction: a window IS one workspace, so there is no setter and no
  ///     picker that could change it under the open tabs.</summary>
  public string? WorkspaceRoot { get; }

  /// <summary>This workspace's own UI, or null when it authored none. Fixed at construction
  ///     with the workspace: it is the workspace's face, not a per-tab choice.</summary>
  public WorkspaceUiViewModel? WorkspaceUi { get; }

  /// <summary>True when this shell is bound to a workspace: what enables the rail's New Agent
  ///     entry, and what the empty state and the window title name.</summary>
  public bool HasWorkspace => WorkspaceRoot is not null;

  /// <summary>The window title: the app name alone for an unbound shell, and the workspace's
  ///     folder name followed by the app name for a bound one.</summary>
  public string WindowTitle
  {
    get
    {
      if (WorkspaceRoot is null)
      {
        return "eThang Agent";
      }

      string name = Path.GetFileName(
          WorkspaceRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
      return (name.Length > 0 ? name : WorkspaceRoot) + " — eThang Agent";
    }
  }

  /// <summary>The empty state's text: what the shell has nothing to show, and which
  ///     workspace the next agent will open in.</summary>
  public string EmptyStateText => WorkspaceRoot is null
      ? "No agent is open."
      : "No agent is open." + Environment.NewLine + "Agents open in " + WorkspaceRoot;

  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(HasSelectedTab))]
  public partial AgentTabViewModel? SelectedTab { get; set; }

  [ObservableProperty]
  public partial bool IsOpeningAgent { get; set; }

  /// <summary>Providers a new agent may be opened on: those with a configured key.
  ///     Refreshed when the settings modal saves new keys.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(HasConfiguredProvider))]
  public partial IReadOnlyList<ProviderOption> AvailableProviders { get; set; }

  /// <summary>Provider a new agent is opened on (the last persisted choice).</summary>
  [ObservableProperty]
  public partial string PreferredProviderId { get; set; }

  public ObservableCollection<AgentTabViewModel> Tabs { get; } = [];

  /// <summary>The window's single agent grid: the one tab this window holds, or null before
  ///     the first agent starts. One window is one workspace and one grid, so this is what
  ///     every start and resume appends to rather than opening another.</summary>
  public AgentTabViewModel? Grid => Tabs.Count > 0 ? Tabs[0] : null;

  /// <summary>The app-wide memory indicator (spec D14): usage against the derived
  ///     limit, the largest consumers, and the decisions the governor has taken.
  ///     App-wide, because the budget is app-wide: one indicator serves every
  ///     conversation, and it is READ-ONLY - the user declined a manual reclaim, so
  ///     the governor owns the ladder alone.</summary>
  public ResourceIndicatorViewModel Resource { get; } = new();

  /// <summary>The rail's progress indicator: what is running in this workspace right now -
  ///     the agents working and the workflow runs this process is driving.</summary>
  public WorkspaceActivityViewModel Activity { get; }

  /// <summary>The most recent app-level warning, shown in the shell's own bar. Distinct from a
  ///     session notice: this is about the APP, so it must reach the user whichever tab is
  ///     open - and with no tab open at all.</summary>
  [ObservableProperty]
  public partial string AppWarning { get; set; } = string.Empty;

  /// <summary>Whether an app-level warning is showing. Re-raised with the warning itself,
  ///     because the bar binds its visibility to this.</summary>
  public bool HasAppWarning => AppWarning.Length > 0;

  partial void OnAppWarningChanged(string value) => OnPropertyChanged(nameof(HasAppWarning));

  /// <summary>Raises an app-level warning. Marshalled to the UI thread because the callers are
  ///     background monitors.</summary>
  /// <param name="message">What the user needs to know.</param>
  public void WarnApp(string message)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(message);
    Avalonia.Threading.Dispatcher.UIThread.Post(() => AppWarning = message);
  }

  /// <summary>How many conversations are open right now. The governor's per-
  ///     conversation share is derived from this count, so the indicator and the
  ///     governor always agree on how the budget is split.</summary>
  public int OpenConversationCount => Tabs.Sum(tab => tab.Snapshot().Length);

  /// <summary>Whether the indicator's details (the consumers and the governor's
  ///     decisions) are shown. A toggle in the same bar, not a separate panel: the
  ///     data is two short lists, and a window would be more chrome than it deserves.</summary>
  [ObservableProperty]
  public partial bool IsResourceDetailsOpen { get; set; }

  /// <summary>Shows or hides the indicator's details. A VIEW toggle only - it changes
  ///     what is on screen and nothing else. The governor's decisions are read-only,
  ///     so no command here can act on the governor.</summary>
  public IRelayCommand ToggleResourceDetailsCommand { get; }


  /// <summary>The window's workspace views: the top strip's tabs and the one view it shows.
  ///     One window is one workspace, so the workbench is the window's rather than an agent
  ///     tab's, and it exists from the moment the window binds to a workspace. Null for an
  ///     unbound shell (the launcher's host).</summary>
  [ObservableProperty]
  public partial WorkbenchViewModel? Workbench { get; private set; }

  public bool HasTabs => Tabs.Count > 0;

  /// <summary>Whether any open tab holds at least one agent card. False is the window's empty
  ///     view: the start control renders there and nowhere else.</summary>
  public bool HasAgents => Tabs.Any(tab => !tab.IsEmpty);

  /// <summary>True when a tab is selected — drives the Model menu entry's visibility
  ///     (every provider has a model picker).</summary>
  public bool HasSelectedTab => SelectedTab is not null;

  /// <summary>True when at least one provider has a configured API key; gates New Agent.</summary>
  public bool HasConfiguredProvider => AvailableProviders.Count > 0;

  /// <summary>Keys currently configured — the settings dialog's prefill (null when
  ///     no key is set or settings editing is disabled).</summary>
  public string? ConfiguredOpenRouterKey => _settings?.OpenRouter.ApiKey;

  /// <summary>The sign-in the settings modal offers, or null when this host wired none.</summary>
  public Func<Uri, IProviderSignIn>? ProviderSignInFactory { get; }

  /// <summary>The catalog probe the settings modal offers, or null when this host wired
  ///     none.</summary>
  public Func<ProviderProbeRequest, CancellationToken, Task<Result<ProviderProbeResult>>>?
      ProviderProbe
  { get; }

  /// <summary>The configured OpenRouter management key - the settings modal's
  ///     prefill (null when unset or settings editing is disabled).</summary>
  public string? ConfiguredOpenRouterManagementKey => _settings?.OpenRouter.ManagementKey;

  /// <summary>The max-concurrent-agents text the settings modal prefills: the loaded
  ///     value (the shipped default of 4 when no preference is stored). Null when no
  ///     settings snapshot exists.</summary>
  public string? ConfiguredMaxConcurrentAgents =>
      _settings?.SubAgents.MaxConcurrentAgents.ToString(CultureInfo.InvariantCulture);

  /// <summary>The watchdog tick-interval text the settings modal prefills in constant
  ///     format (null when the knob is unset — the watchdog default applies).</summary>
  /// <summary>The configured root-turn idle bound as constant-format text, or null when
  ///     unconfigured (the runtime default applies).</summary>
  public string? ConfiguredRootTurnIdle => _settings?.SubAgents.RootTurnBudget?.Idle.ToString("c");

  public string? ConfiguredWatchdogTick => _settings?.Watchdog?.TickInterval?.ToString("c");
  /// <summary>The watchdog idle-threshold text the settings modal prefills in
  ///     constant format (null when the knob is unset).</summary>
  public string? ConfiguredWatchdogIdle => _settings?.Watchdog?.IdleThreshold?.ToString("c");

  /// <summary>The watchdog wrap-up-attempts text the settings modal prefills (null
  ///     when the knob is unset).</summary>
  public string? ConfiguredWatchdogWrapUp =>
      _settings?.Watchdog?.MaxWrapUpAttempts?.ToString(CultureInfo.InvariantCulture);

  /// <summary>The OpenRouter base URL the settings modal prefills — the configured
  ///     absolute URI, or the provider default when none is stored.</summary>
  public string? ConfiguredOpenRouterBaseUrl => _settings?.OpenRouter.BaseUrl.ToString();

  /// <summary>The configured Cloudflare account id — the settings modal's prefill (null when
  ///     unset or settings editing is disabled).</summary>
  public string? ConfiguredCloudflareAccountId => _settings?.Cloudflare?.AccountId;

  /// <summary>The configured Cloudflare API token — the settings modal's prefill (null when
  ///     unset or settings editing is disabled).</summary>
  public string? ConfiguredCloudflareApiToken => _settings?.Cloudflare?.ApiToken;

  /// <summary>The configured Cloudflare AI Gateway id — the settings modal's prefill (null when
  ///     unset or settings editing is disabled).</summary>
  public string? ConfiguredCloudflareGatewayId => _settings?.Cloudflare?.GatewayId;

  /// <summary>The configured local model server address — the settings modal's prefill (null
  ///     when unset, which means the default address).</summary>
  public string? ConfiguredLocalServerBaseUrl => _settings?.LocalServer?.BaseUrl;

  public bool ConfiguredComputerUse => _settings?.ComputerUse ?? false;

  /// <summary>The commit style the settings modal prefills; the stored choice, or the
  ///     Conventional default when none is stored (matching the tool-side default).
  ///     Loaded from preferences at construction; updated when settings save.</summary>
  public CommitStyle ConfiguredCommitStyle { get; private set; }

  /// <summary>Starts one agent in the bound workspace. Disabled while no workspace is bound, no
  ///     provider is configured, or an open is in flight.</summary>
  public IAsyncRelayCommand AddAgentCommand { get; }

  /// <summary>Why the last start click opened nothing, or null when it opened an agent. A
  ///     refused click appends no card, so the reason renders beside the control rather than
  ///     in a transcript that does not exist yet.</summary>
  [ObservableProperty]
  public partial string? AddAgentNotice { get; private set; }

  /// <summary>Whether the window renders the start refusal.</summary>
  public bool HasAddAgentNotice => !string.IsNullOrWhiteSpace(AddAgentNotice);

  /// <summary>Re-raises the derived visibility flag when the refusal moves.</summary>
  /// <param name="value">The notice just assigned.</param>
  partial void OnAddAgentNoticeChanged(string? value) => OnPropertyChanged(nameof(HasAddAgentNotice));

  public IRelayCommand OpenSessionsCommand { get; }

  public IRelayCommand OpenSettingsCommand { get; }

  /// <summary>The close-workspace teardown: tears every agent down and reports the teardown
  ///     finished through <see cref="WorkspaceClosed"/>, leaving the process alive. Disabled while
  ///     no workspace is bound, because there is nothing to close. The rail's entry asks for
  ///     confirmation first; this command is what the confirmation's own button runs.</summary>
  public IAsyncRelayCommand CloseWorkspaceCommand { get; }

  /// <summary>The rail's close-workspace entry: opens the confirmation instead of tearing the
  ///     workspace down, so an accidental click costs a Cancel. Disabled while no workspace is
  ///     bound, because there is nothing to close.</summary>
  public IRelayCommand RequestCloseWorkspaceCommand { get; }

  /// <summary>Dismisses the close-workspace confirmation without touching the workspace.</summary>
  public IRelayCommand CancelCloseWorkspaceCommand { get; }

  /// <summary>Whether the close-workspace confirmation is on screen. The rail's entry opens it,
  ///     Cancel clears it, and the teardown clears it when it runs.</summary>
  [ObservableProperty]
  public partial bool IsCloseWorkspaceConfirmOpen { get; private set; }

  public IRelayCommand ChooseModelSettingsCommand { get; }

  public IRelayCommand OpenMcpServersCommand { get; }

  /// <summary>The rail's skills entry: opens the skills dialog over this workspace's catalog.</summary>
  public IRelayCommand OpenSkillsCommand { get; }

  /// <summary>The rail's progress indicator: opens the Running Agents view over this workspace's
  ///     live agents.</summary>
  public IRelayCommand OpenRunningAgentsCommand { get; }

  /// <summary>Raised when the shell wants the Sessions dialog shown.</summary>
  public event EventHandler? SessionsRequested;

  /// <summary>Raised when the shell wants the Running Agents view shown.</summary>
  public event EventHandler? RunningAgentsRequested;

  /// <summary>Raised when the shell wants the settings modal shown.</summary>
  public event EventHandler? SettingsRequested;

  /// <summary>Raised once every agent this shell opened has been torn down and every host
  ///     process it started has been stopped. The process stays alive: a host that returns to a
  ///     launcher reacts to this, and only the window's own close ends the process.</summary>
  public event EventHandler? WorkspaceClosed;

  /// <summary>Raised when the shell wants the selected tab's Model Settings window shown.</summary>
  public event EventHandler? ModelSettingsRequested;

  /// <summary>Raised when the shell wants the MCP servers dialog shown (issue #106).</summary>
  public event EventHandler? McpServersRequested;

  /// <summary>Raised when the shell wants the skills dialog shown.</summary>
  public event EventHandler? SkillsRequested;

  /// <summary>Raised when a session's language-server prompt asks for the language-servers
  ///     page, carrying the language the prompt named first. The shell opens it.</summary>
  public event EventHandler<string>? LanguageServersRequested;

  /// <param name="createSession">Session-creation hook. Null in production — the shell
  ///     derives it from <paramref name="options"/> so saved keys can rebuild it; hosts
  ///     and tests that compose sessions themselves pass their own delegate and forgo
  ///     settings editing.</param>
  /// <param name="options">Optional shell configuration: the offered providers, the
  ///     dialog's pre-selected provider, the preference store, the shell-level stream
  ///     sink, the settings snapshot, the rebinding session factory, and the key
  ///     protector. Each null member behaves as the corresponding absent parameter
  ///     always did.</param>
  public MainViewModel(Func<string, string, Task<Result<AgentSession>>>? createSession,
      MainViewModelOptions? options = null)
  {
    EnsureSessionSource(createSession, options);

    // Each member is an optional seam: a null one behaves exactly as the
    // corresponding absent parameter always did.
    AppPreferences = options?.Preferences;
    WorkspaceUi = options?.WorkspaceUi;
    WorkspaceRoot = NormalizeBoundRoot(options);
    SeedSettingsPrefills(options);
    _streamSink = options?.UiStreamSink;
    _uiMarshal = ResolveUiMarshal(options);
    Activity = new WorkspaceActivityViewModel(ReadActivity, _uiMarshal);
    _languageInstaller = ResolveLanguageInstaller(options);
    _settings = options?.Settings;
    _sessionOpened = options?.SessionOpened;
    _sessionClosed = options?.SessionClosed;

    InitializeWorkspace(options);

    _sessionFactory = options?.SessionFactory;
    _keyProtector = options?.ApiKeyProtector;
    ProviderProbe = ProbeFrom(options);
    ProviderSignInFactory = SignInFactoryFrom(options);
    _sessionCatalog = options?.SessionCatalog;
    _createSession = CreateSessionDelegate(createSession);
    _createSeededSession = SeededDelegate(options, createSession);
    _resumeSession = ResolveResumeDelegate(options);
    UiHost = BuildUiHost();

    // Commands exist before the observable properties: setting those raises the
    // changed hooks, which requery command availability.
    AddAgentCommand = CreateAddAgentCommand();
    OpenSessionsCommand = CreateOpenSessionsCommand();
    OpenSettingsCommand = CreateOpenSettingsCommand();
    CloseWorkspaceCommand = new AsyncRelayCommand(CloseWorkspaceAsync, () => HasWorkspace);
    RequestCloseWorkspaceCommand = new RelayCommand(RequestCloseWorkspace, () => HasWorkspace);
    CancelCloseWorkspaceCommand = new RelayCommand(() => IsCloseWorkspaceConfirmOpen = false);
    ChooseModelSettingsCommand = CreateChooseModelSettingsCommand();
    OpenMcpServersCommand = CreateOpenMcpServersCommand();
    OpenSkillsCommand = CreateOpenSkillsCommand();
    OpenRunningAgentsCommand = CreateOpenRunningAgentsCommand();
    ToggleResourceDetailsCommand = new RelayCommand(() => IsResourceDetailsOpen = !IsResourceDetailsOpen);

    InitializeProviders(options);
    Tabs.CollectionChanged += OnTabsChanged;
  }

  /// <summary>The bound root in comparable form, or null when the host bound none. A blank
  ///     root is the unbound case rather than an error: the launcher only hands over a
  ///     directory a picker returned.</summary>
  private static string? NormalizeBoundRoot(MainViewModelOptions? options)
  {
    string? workspaceRoot = options?.WorkspaceRoot;
    return string.IsNullOrWhiteSpace(workspaceRoot) ? null : WorkspaceIdentity.Normalize(workspaceRoot);
  }

  /// <summary>The host's sign-in factory, or null when it wired none.</summary>
  private static Func<Uri, IProviderSignIn>? SignInFactoryFrom(MainViewModelOptions? options)
      => options?.ProviderSignIn;

  /// <summary>The host's catalog probe, or null when it wired none.</summary>
  private static Func<ProviderProbeRequest, CancellationToken, Task<Result<ProviderProbeResult>>>?
      ProbeFrom(MainViewModelOptions? options)
      => options?.ProviderProbe;

  /// <summary>Refuses a shell with no session source at all: neither a creation
  ///     delegate nor the settings/factory pair settings editing needs.</summary>
  private static void EnsureSessionSource(Func<string, string, Task<Result<AgentSession>>>? createSession,
      MainViewModelOptions? options)
  {
    if (createSession is null && (options?.Settings is null || options.SessionFactory is null))
    {
      throw new ArgumentException(
          "Either a session-creation delegate or both settings and a session factory are required.",
          nameof(createSession));
    }
  }

  /// <summary>Seeds the settings modal's prefills the host loaded from the preference store
  ///     at startup: the commit style (Conventional when the host loaded nothing — the same
  ///     default the tool side uses).</summary>
  private void SeedSettingsPrefills(MainViewModelOptions? options)
      => ConfiguredCommitStyle = options?.CommitStyle ?? CommitStyle.Conventional;

  /// <summary>The session-creation delegate: the host-supplied one, else the factory's
  ///     create. It reads the factory at invocation, so a settings-save rebind reaches
  ///     future opens without touching the stored delegate.</summary>
  private Func<string, string, Task<Result<AgentSession>>> CreateSessionDelegate(
      Func<string, string, Task<Result<AgentSession>>>? createSession)
      => createSession ?? ((root, provider) => _sessionFactory!.CreateAsync(root, provider));

  /// <summary>The seeded creation delegate (issue #234): the host-supplied one, else the
  ///     factory's seeded create read at invocation (so a settings-save rebind reaches it).
  ///     A host that supplied its own plain creation delegate has no seeded path at all
  ///     (null): the caller reports the seeded launch as unavailable rather than silently
  ///     dropping the handoff summary it exists to carry.</summary>
  private SeededSessionCreator? SeededDelegate(MainViewModelOptions? options,
      Func<string, string, Task<Result<AgentSession>>>? createSession)
      => options?.SeededSessionCreator
          ?? (createSession is not null
              ? null
              : (root, provider, seed, anchorRoot) =>
                  _sessionFactory!.CreateAsync(root, provider, seed, anchorRoot, default));

  /// <summary>The resume delegate: the factory's resume, read at invocation so a
  ///     settings-save rebind reaches future resumes. A host composing sessions itself
  ///     (no factory) degrades to a structured failure — resume needs the shared store
  ///     the factory owns.</summary>
  private Func<AgentId, Task<Result<AgentSession>>> ResolveResumeDelegate(MainViewModelOptions? options)
      => options?.ResumeSessionCreator ?? CreateResumeDelegate();

  private Func<AgentId, Task<Result<AgentSession>>> CreateResumeDelegate()
      => sessionId => _sessionFactory is null
          ? Task.FromResult(Result.Failure<AgentSession>(new DomainError("ResumeUnavailable",
              "this host composed its sessions without a shared store; sessions cannot be resumed.")))
          : _sessionFactory.ResumeAsync(sessionId);

  /// <summary>The '+' command: gated on a bound workspace, no open in flight, and at least one
  ///     configured provider. A refusal is recorded on the window, because a refused click
  ///     produces no card to carry the reason.</summary>
  private AsyncRelayCommand CreateAddAgentCommand() => new(
      AddAgentFromWindowAsync,
      () => !IsOpeningAgent && HasConfiguredProvider && HasWorkspace);

  /// <summary>Starts one agent in the bound workspace and surfaces a refusal beside the
  ///     control. The '+' is a fire-and-forget entry point, so a structured failure has no
  ///     caller left to return it to.</summary>
  private async Task AddAgentFromWindowAsync()
  {
    AddAgentNotice = null;
    Result<AgentCellViewModel> added = await AddAgentInWorkspaceAsync().ConfigureAwait(true);
    if (!added.IsSuccess)
    {
      AddAgentNotice = $"Error [{added.Error.Code}]: no agent was added - {added.Error.Message}";
    }
  }

  private RelayCommand CreateOpenSessionsCommand() => new(
      () => SessionsRequested?.Invoke(this, EventArgs.Empty));

  /// <summary>The progress indicator's command: gated on a bound workspace, because the list
  ///     it opens is this workspace's agents.</summary>
  private RelayCommand CreateOpenRunningAgentsCommand() => new(
      () => RunningAgentsRequested?.Invoke(this, EventArgs.Empty),
      () => HasWorkspace);

  private RelayCommand CreateOpenSettingsCommand() => new(
      () => SettingsRequested?.Invoke(this, EventArgs.Empty));

  /// <summary>The Model entry: gated on a bound workspace (the settings it edits are the
  ///     workspace's, and every provider has a picker).</summary>
  private RelayCommand CreateChooseModelSettingsCommand() => new(
      () => ModelSettingsRequested?.Invoke(this, EventArgs.Empty),
      () => HasWorkspace);

  /// <summary>The MCP entry: gated on a bound workspace (the server list is the workspace's).</summary>
  private RelayCommand CreateOpenMcpServersCommand() => new(
      () => McpServersRequested?.Invoke(this, EventArgs.Empty),
      () => HasWorkspace);

  /// <summary>The skills entry: gated on a bound workspace (the catalog is the workspace's).</summary>
  private RelayCommand CreateOpenSkillsCommand() => new(
      () => SkillsRequested?.Invoke(this, EventArgs.Empty),
      () => HasWorkspace);

  /// <summary>Seeds the provider surface: the configured providers (from the settings
  ///     snapshot when present, else the host-supplied list) and the pre-selected one.</summary>
  private void InitializeProviders(MainViewModelOptions? options)
  {
    AvailableProviders = _settings is not null
        ? ProvidersFrom(_settings)
        : options?.AvailableProviders ?? [new(Providers.OpenRouter, Providers.DisplayName(Providers.OpenRouter))];
    PreferredProviderId = ResolvePreferredProviderId(options?.PreferredProviderId);
  }

  /// <summary>Guard-style early returns: the requested provider when it is among the
  /// configured ones, else the first configured provider, else the OpenRouter default.</summary>
  private string ResolvePreferredProviderId(string? preferred)
  {
    if (preferred is not null && AvailableProviders.Any(p => p.Id == preferred))
    {
      return preferred;
    }

    bool hasProvider = AvailableProviders.Count > 0;
    return hasProvider ? AvailableProviders[0].Id : Providers.OpenRouter;
  }

  // Command availability depends on both; requery on every change.
  partial void OnIsOpeningAgentChanged(bool value) => AddAgentCommand.NotifyCanExecuteChanged();

  partial void OnAvailableProvidersChanged(IReadOnlyList<ProviderOption> value) =>
      AddAgentCommand.NotifyCanExecuteChanged();

  partial void OnSelectedTabChanged(AgentTabViewModel? value)
  {
    // Keep-alive tabs: every open tab's view stays built; IsSelected toggles the
    // visibility of exactly one. A null selection hides all.
    foreach (AgentTabViewModel tab in Tabs)
    {
      tab.IsSelected = ReferenceEquals(tab, value);
    }

    // THE WINDOW SHOWS THE SELECTED TAB'S VIEWS. Each tab owns its workbench and keeps it
    // alive for as long as the tab is open, so switching tabs swaps which one is on screen
    // rather than rebuilding it; with no tab open the window falls back to its own.
    Workbench = value?.Workbench ?? _workspaceWorkbench;
  }

  private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
  {
    if (e.OldItems is not null)
    {
      foreach (AgentTabViewModel tab in e.OldItems.OfType<AgentTabViewModel>())
      {
        tab.PropertyChanged -= OnTabPropertyChanged;
      }
    }

    if (e.NewItems is not null)
    {
      foreach (AgentTabViewModel tab in e.NewItems.OfType<AgentTabViewModel>())
      {
        tab.PropertyChanged += OnTabPropertyChanged;
      }
    }

    OnPropertyChanged(nameof(HasTabs));
    OnPropertyChanged(nameof(HasAgents));
    if (SelectedTab is not null && !Tabs.Contains(SelectedTab))
    {
      SelectedTab = null;
    }
  }

  /// <summary>Re-raises the agent-presence flag when a tab's card count moves.</summary>
  /// <param name="sender">The tab whose property moved.</param>
  /// <param name="e">The property that moved.</param>
  private void OnTabPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
  {
    if (e.PropertyName == nameof(AgentTabViewModel.IsEmpty))
    {
      OnPropertyChanged(nameof(HasAgents));
    }

    if (e.PropertyName == nameof(AgentTabViewModel.WorkingCount))
    {
      Activity.Refresh();
    }

    if (e.PropertyName == nameof(AgentTabViewModel.Workbench)
        && sender is AgentTabViewModel tab
        && ReferenceEquals(tab, SelectedTab))
    {
      Workbench = tab.Workbench;
    }
  }

  /// <summary>Menu-bar entry point: raises the settings request. The view shows the
  ///     settings modal and calls <see cref="ApplySettingsAsync"/> with the result.</summary>
  public void RequestOpenSettings() => SettingsRequested?.Invoke(this, EventArgs.Empty);

  /// <summary>Loads the global session-file rows for the settings modal's prefill.
  ///     Unset preference renders as an empty list, never an error.</summary>
  public async Task<IReadOnlyList<SessionFileEntry>> GetGlobalSessionFilesAsync()
  {
    if (AppPreferences is null)
    {
      return [];
    }

    string? stored = await AppPreferences.GetAsync(SessionFilePreferences.GlobalKey);
    Result<IReadOnlyList<SessionFileEntry>> parsed = SessionFilePreferences.Parse(stored);
    return parsed.IsSuccess ? parsed.Value : [];
  }

  /// <summary>Loads one workspace's session-file rows. A null root means the workspace this
  ///     shell is bound to; a shell bound to nothing has an empty scope.</summary>
  public async Task<IReadOnlyList<SessionFileEntry>> GetWorkspaceSessionFilesAsync(string? workspaceRoot = null)
  {
    string? root = workspaceRoot ?? WorkspaceRoot;
    if (AppPreferences is null || root is null)
    {
      return [];
    }

    // The root is resolved through the same guard the launch path uses:
    // an unresolvable path is a NAMED failure, not an escaping exception.
    Result<string> resolved = ResolveWorkspaceRoot(root);
    if (!resolved.IsSuccess)
    {
      return [];
    }

    string? stored = await AppPreferences.GetAsync(
        SessionFilePreferences.WorkspaceKey(resolved.Value));
    Result<IReadOnlyList<SessionFileEntry>> parsedWs = SessionFilePreferences.Parse(stored);
    return parsedWs.IsSuccess ? parsedWs.Value : [];
  }

  /// <summary>Loads the global skill-directory rows for the settings modal's prefill.
  ///     Unset preference renders as an empty list, never an error.</summary>
  public async Task<IReadOnlyList<SessionFileEntry>> GetGlobalSkillDirectoriesAsync()
  {
    if (AppPreferences is null)
    {
      return [];
    }

    string? stored = await AppPreferences.GetAsync(SkillDirectoryPreferences.GlobalKey);
    Result<IReadOnlyList<SessionFileEntry>> parsed = SkillDirectoryPreferences.Parse(stored);
    return parsed.IsSuccess ? parsed.Value : [];
  }

  /// <summary>Loads the global workflow-directory rows for the settings modal's prefill.
  ///     Unset preference renders as an empty list, never an error.</summary>
  public async Task<IReadOnlyList<SessionFileEntry>> GetGlobalWorkflowDirectoriesAsync()
  {
    if (AppPreferences is null)
    {
      return [];
    }

    string? stored = await AppPreferences.GetAsync(WorkflowDirectoryPreferences.GlobalKey);
    Result<IReadOnlyList<SessionFileEntry>> parsed = WorkflowDirectoryPreferences.Parse(stored);
    return parsed.IsSuccess ? parsed.Value : [];
  }

  /// <summary>Loads one workspace's workflow-directory rows. A null root means the workspace
  ///     this shell is bound to; a shell bound to nothing has an empty scope.</summary>
  public async Task<IReadOnlyList<SessionFileEntry>> GetWorkspaceWorkflowDirectoriesAsync(
      string? workspaceRoot = null)
  {
    string? root = workspaceRoot ?? WorkspaceRoot;
    if (AppPreferences is null || root is null)
    {
      return [];
    }

    Result<string> resolved = ResolveWorkspaceRoot(root);
    if (!resolved.IsSuccess)
    {
      return [];
    }

    string? stored = await AppPreferences.GetAsync(
        WorkflowDirectoryPreferences.WorkspaceKey(resolved.Value));
    Result<IReadOnlyList<SessionFileEntry>> parsed = WorkflowDirectoryPreferences.Parse(stored);
    return parsed.IsSuccess ? parsed.Value : [];
  }

  /// <summary>Loads one workspace's skill-directory rows. A null root means the workspace
  ///     this shell is bound to; a shell bound to nothing has an empty scope.</summary>
  public async Task<IReadOnlyList<SessionFileEntry>> GetWorkspaceSkillDirectoriesAsync(string? workspaceRoot = null)
  {
    string? root = workspaceRoot ?? WorkspaceRoot;
    if (AppPreferences is null || root is null)
    {
      return [];
    }

    Result<string> resolved = ResolveWorkspaceRoot(root);
    if (!resolved.IsSuccess)
    {
      return [];
    }

    string? stored = await AppPreferences.GetAsync(
        SkillDirectoryPreferences.WorkspaceKey(resolved.Value));
    Result<IReadOnlyList<SessionFileEntry>> parsedWs = SkillDirectoryPreferences.Parse(stored);
    return parsedWs.IsSuccess ? parsedWs.Value : [];
  }

  /// <summary>Loads one workspace's trusted-directory rows (issue #96). A null root means
  ///     the workspace this shell is bound to; a shell bound to nothing has an empty scope. A
  ///     parse failure renders as empty rather than half a list - the safe direction for
  ///     external reach is nothing.</summary>
  public async Task<IReadOnlyList<TrustedDirectoryEntry>> GetTrustedDirectoriesAsync(string? workspaceRoot = null)
  {
    string? root = workspaceRoot ?? WorkspaceRoot;
    if (AppPreferences is null || root is null)
    {
      return [];
    }

    Result<string> resolved = ResolveWorkspaceRoot(root);
    if (!resolved.IsSuccess)
    {
      return [];
    }

    string? stored = await AppPreferences.GetAsync(
        TrustedDirectoryPreferences.WorkspaceKey(resolved.Value));
    Result<IReadOnlyList<TrustedDirectoryEntry>> parsed = TrustedDirectoryPreferences.Parse(stored);
    return parsed.IsSuccess ? parsed.Value : [];
  }

  /// <summary>Loads the skill-registry default target for the settings prefill.
  ///     The raw stored value prefills; strict parsing happens at settings load.</summary>
  public async Task<string> GetSkillRegistryDefaultTargetAsync()
  {
    if (AppPreferences is null)
    {
      return string.Empty;
    }

    string? stored = await AppPreferences.GetAsync(AgentPreferenceKeys.SkillRegistryDefaultTarget);
    return stored ?? string.Empty;
  }

  /// <summary>The stored ticked-tool value for the settings dialog's prefill, or null when
  ///     nothing is ticked. The raw text prefills; the Tools tab parses it and shows the
  ///     selection, so a stored name the PATH no longer holds still opens ticked.</summary>
  public async Task<string?> GetPathToolsTextAsync() =>
      AppPreferences is null ? null : await AppPreferences.GetAsync(PathToolPreferences.Key);

  /// <summary>Menu-bar entry point: raises the Model Settings request. The view
  ///     shows the settings window and calls <see cref="ApplySamplingSettingsAsync"/>
  ///     with the saved snapshot. Available on every provider: z.ai sessions grey
  ///     out the knobs they do not accept instead of hiding the window.</summary>
  public void RequestChooseModelSettings()
  {
    if (ChooseModelSettingsCommand.CanExecute(null))
    {
      ModelSettingsRequested?.Invoke(this, EventArgs.Empty);
    }
  }

  /// <summary>The vendors whose models this shell can offer: every vendor whose credential is
  ///     configured. A vendor with no credential is absent entirely, so the model search never
  ///     lists a model no configured provider could serve.
  ///     <para>THE LIST IS READ FROM THE SETTINGS THE SESSIONS WERE BUILT WITH, so clearing a
  ///     credential removes the vendor from what the next load offers.</para></summary>
  public IReadOnlyList<string> OfferedModelVendors
  {
    get
    {
      List<string> vendors = [];
      if (_settings?.OpenRouter is not null)
      {
        vendors.Add(ModelVendors.OpenRouter);
      }

      if (_settings?.HasCloudflare is true)
      {
        vendors.Add(ModelVendors.Cloudflare);
      }

      // A LOCAL SERVER NEEDS NO CREDENTIAL, but it does need an address: a vendor the user never
      // configured is absent from the search rather than reported as a connection fault.
      if (_settings?.HasLocalServer is true)
      {
        vendors.Add(ModelVendors.Local);
      }

      return vendors;
    }
  }

  /// <summary>Loads one vendor's catalog for the model picker: the selected agent's session
  ///     when one is open, else the workspace's own services. Null when neither is wired. The
  ///     loader escapes collection evaluation in the picker's view-model, which runs it off the
  ///     UI thread.
  ///     <para>A VENDOR WITH NO TRANSPORT IS A NAMED FAILURE, not an exception: the picker
  ///     states that vendor's failure and keeps the other vendor's rows.</para></summary>
  public Func<string, CancellationToken, Task<Result<IReadOnlyList<ModelProviderEntry>>>>? SelectedTabCatalogLoader =>
      CatalogLoaderFor(refreshing: false);

  /// <summary>Joins source revalidation for one vendor, for the Model Settings dialog.</summary>
  public Func<string, CancellationToken, Task<Result<IReadOnlyList<ModelProviderEntry>>>>? SelectedTabCatalogRefresher =>
      CatalogLoaderFor(refreshing: true);

  /// <summary>The catalog seam the Model Settings dialog reads through: the selected agent's
  ///     session when one is open, else the workspace's own services, else none.</summary>
  /// <param name="refreshing">True to join source revalidation, false to read the catalog.</param>
  private Func<string, CancellationToken, Task<Result<IReadOnlyList<ModelProviderEntry>>>>? CatalogLoaderFor(
      bool refreshing)
  {
    AgentTabViewModel? tab = SelectedTab;
    if (tab is not null)
    {
      return refreshing
          ? (vendor, ct) => RefreshCatalogAsync(tab, vendor, ct)
          : (vendor, ct) => ReadCatalogAsync(tab, vendor, ct);
    }

    WorkspaceServices? workspace = _workspaceServices;
    if (workspace is null)
    {
      return null;
    }

    Func<string, CancellationToken, Task<Result<IReadOnlyList<ModelProviderEntry>>>> loader = refreshing
        ? (vendor, ct) => RefreshWorkspaceCatalogAsync(workspace.Provider, vendor, ct)
        : (vendor, ct) => ReadWorkspaceCatalogAsync(workspace.Provider, vendor, ct);
    return loader;
  }

  /// <summary>Reads one vendor's catalog from the workspace's own services, or the named
  ///     failure that says this workspace has no catalog for it.</summary>
  /// <param name="services">The workspace's container.</param>
  /// <param name="vendor">The vendor id.</param>
  /// <param name="ct">The read's cancellation.</param>
  private static Task<Result<IReadOnlyList<ModelProviderEntry>>> ReadWorkspaceCatalogAsync(
      IServiceProvider services, string vendor, CancellationToken ct)
  {
    Result<IModelCatalog> catalog = WorkspaceCatalogOf(services, vendor);
    return catalog.IsSuccess
        ? catalog.Value.GetAsync(ct)
        : Task.FromResult(Result.Failure<IReadOnlyList<ModelProviderEntry>>(catalog.Error));
  }

  /// <summary>Joins one vendor's source revalidation from the workspace's own services.</summary>
  /// <param name="services">The workspace's container.</param>
  /// <param name="vendor">The vendor id.</param>
  /// <param name="ct">The read's cancellation.</param>
  private static Task<Result<IReadOnlyList<ModelProviderEntry>>> RefreshWorkspaceCatalogAsync(
      IServiceProvider services, string vendor, CancellationToken ct)
  {
    Result<IModelCatalog> catalog = WorkspaceCatalogOf(services, vendor);
    return catalog.IsSuccess
        ? catalog.Value.RefreshAsync(ct)
        : Task.FromResult(Result.Failure<IReadOnlyList<ModelProviderEntry>>(catalog.Error));
  }

  /// <summary>The catalog one vendor names in the workspace's services, or the named failure
  ///     that says this workspace has none.</summary>
  /// <param name="services">The workspace's container.</param>
  /// <param name="vendor">The vendor id.</param>
  private static Result<IModelCatalog> WorkspaceCatalogOf(IServiceProvider services, string vendor) =>
      services.GetService<IModelProviderResolver>() is { } resolver
          ? resolver.Catalog(vendor)
          : Result.Failure<IModelCatalog>(new DomainError("CatalogUnavailable",
              "this workspace has no model catalog wired."));

  /// <summary>Reads one vendor's catalog for a tab, or the named failure that says this tab
  ///     has no transport for it. A missing credential is the usual cause, and it is reported as
  ///     that fact rather than as an exception.
  ///     </summary>
  /// <param name="tab">The tab whose container answers the resolution.</param>
  /// <param name="vendor">The vendor id.</param>
  /// <param name="ct">The read's cancellation.</param>
  private static Task<Result<IReadOnlyList<ModelProviderEntry>>> ReadCatalogAsync(
      AgentTabViewModel tab, string vendor, CancellationToken ct)
  {
    Result<IModelCatalog> catalog = CatalogOf(tab, vendor);
    return catalog.IsSuccess
        ? catalog.Value.GetAsync(ct)
        : Task.FromResult(Result.Failure<IReadOnlyList<ModelProviderEntry>>(catalog.Error));
  }

  /// <summary>Joins one vendor's source revalidation for a tab, or the named failure that says
  ///     this tab has no transport for it.</summary>
  /// <param name="tab">The tab whose container answers the resolution.</param>
  /// <param name="vendor">The vendor id.</param>
  /// <param name="ct">The read's cancellation.</param>
  private static Task<Result<IReadOnlyList<ModelProviderEntry>>> RefreshCatalogAsync(
      AgentTabViewModel tab, string vendor, CancellationToken ct)
  {
    Result<IModelCatalog> catalog = CatalogOf(tab, vendor);
    return catalog.IsSuccess
        ? catalog.Value.RefreshAsync(ct)
        : Task.FromResult(Result.Failure<IReadOnlyList<ModelProviderEntry>>(catalog.Error));
  }

  /// <summary>The catalog one vendor names, or the named failure that says this tab has none.
  ///     </summary>
  /// <param name="tab">The tab whose container answers the resolution.</param>
  /// <param name="vendor">The vendor id.</param>
  private static Result<IModelCatalog> CatalogOf(AgentTabViewModel tab, string vendor)
      => tab.Container.Services.GetRequiredService<IModelProviderResolver>().Catalog(vendor);

  /// <summary>Binds the shell to its workspace's own services and builds the workspace's views.
  ///     Called once from the constructor.</summary>
  /// <param name="options">The shell configuration the workspace seams come from.</param>
  private void InitializeWorkspace(MainViewModelOptions? options)
  {
    _workspaceServicesFactory = options?.WorkspaceServicesFactory;
    _workspaceServices = BuildWorkspaceServices(_settings);
    _workspaceWorkbench = BuildWorkspaceWorkbench();
    Workbench = _workspaceWorkbench;
  }

  /// <summary>The workspace + provider a Model Settings save addresses: the selected agent's
  ///     session when one is open, else the bound workspace under the preferred provider. Null
  ///     for an unbound shell.</summary>
  private (string ProviderName, string WorkspaceRoot)? ModelSettingsScope
  {
    get
    {
      if (SelectedTab is { } tab)
      {
        return (tab.ProviderName, tab.WorkspaceRoot);
      }

      return WorkspaceRoot is { } root ? (PreferredProviderId, root) : null;
    }
  }

  /// <summary>Applies a picker choice to the selected tab and persists it per
  ///     workspace + provider (best effort — the same named decision as the other
  ///     preferences). There is no 'no model' value: the picker cannot empty the list and
  ///     <c>ModelSelection.Create</c> refuses an empty one, so every call states a selection.
  ///     <para>THE CHOICE PERSISTS TOGETHER: a list without its routing variant, retention
  ///     tier, and list mode is half a decision, so the stored value carries all four and a
  ///     later open restores all four.</para>
  ///     </summary>
  /// <param name="entries">The ordered model+vendor list to serve: entry 1 runs, the rest are
  ///     the ordered backups. Never empty - a session with no model has nothing to serve.</param>
  /// <param name="variant">The routing variant, or null for the provider's own routing.</param>
  /// <param name="retention">The retention tier to enforce, or null to keep the session's
  ///     current tier.</param>
  /// <param name="mode">How each turn walks the list, or null to keep the stored mode.</param>
  public async Task ApplyModelChoiceAsync(IReadOnlyList<ModelSelectionEntry> entries,
      ModelVariant? variant = null, RetentionPolicy? retention = null,
      ModelListMode? mode = null)
  {
    ArgumentNullException.ThrowIfNull(entries);
    if (ModelSettingsScope is not { } scope)
    {
      return;
    }

    SelectedTab?.LiveViewModel?.ApplyModelChoice(entries, variant, retention, mode);
    await PersistModelChoiceAsync(scope.ProviderName, scope.WorkspaceRoot,
        entries, variant, retention, mode);
  }

  /// <summary>Applies a choice stated as bare model ids, with every entry naming no vendor so
  ///     the session's own binding serves them.</summary>
  /// <param name="modelIds">The ordered model ids to serve.</param>
  /// <param name="variant">The routing variant, or null for the provider's own routing.</param>
  /// <param name="retention">The retention tier to enforce, or null to keep the session's
  ///     current tier.</param>
  /// <param name="mode">How each turn walks the list, or null to keep the stored mode.</param>
  public Task ApplyModelChoiceAsync(IReadOnlyList<string> modelIds, ModelVariant? variant = null,
      RetentionPolicy? retention = null, ModelListMode? mode = null)
      => ApplyModelChoiceAsync([.. modelIds.Select(id => new ModelSelectionEntry(id))], variant,
          retention, mode);

  /// <summary>Applies an effort-picker choice to the selected tab and persists it per
  ///     workspace + provider (best effort — the same named decision as the other
  ///     preferences). Null means the model default and clears the persisted
  ///     preference, so future opens of the same directory start on the provider's
  ///     own reasoning behavior.</summary>
  public async Task ApplyEffortChoiceAsync(ReasoningEffort? effort)
  {
    if (ModelSettingsScope is not { } scope)
    {
      return;
    }

    SelectedTab?.LiveViewModel?.ApplyEffortChoice(effort);
    await PersistEffortChoiceAsync(scope.ProviderName, scope.WorkspaceRoot, effort);
  }

  /// <summary>Applies a Model Settings save to the selected tab and persists it per workspace
  ///     + provider (best effort — the same named decision as the other preferences): the whole
  ///     choice the save produced - effort, the sampling knobs, the provider settings, the
  ///     retention tier, and the model selection when the save pinned one - written through the
  ///     one workspace choice store every surface reads. A member the save leaves unset is
  ///     cleared, so a saved Model default never leaves a stored level behind to win on reopen.
  ///     The model selection is written only when the save pinned one: an untouched model
  ///     section leaves the stored selection exactly as it was.</summary>
  public async Task ApplySamplingSettingsAsync(ModelSettingsSnapshot snapshot)
  {
    ArgumentNullException.ThrowIfNull(snapshot);
    if (ModelSettingsScope is not { } scope)
    {
      return;
    }

    string providerName = scope.ProviderName;
    string workspaceRoot = scope.WorkspaceRoot;
    // A LIVE SESSION TAKES THE SAVE AT ONCE; with no agent open the stored preferences are
    // the whole target, and the next agent opens on them.
    AgentSessionViewModel? live = SelectedTab?.LiveViewModel;
    live?.ApplySamplingSettings(snapshot.Preferences);
    ModelChoice? stored = await ReadStoredChoiceAsync(providerName, workspaceRoot)
        .ConfigureAwait(true);
    ModelChoice update = MergeSettingsChoice(snapshot, stored, live);
    await WriteStoredChoiceAsync(providerName, workspaceRoot, update).ConfigureAwait(true);
  }

  /// <summary>The choice a Model Settings save persists: the save's effort, knobs, and provider
  ///     settings, the stored selection when the save left the model section untouched, and the
  ///     pinned selection (applied to the live session too) when it did not.</summary>
  /// <param name="snapshot">The save.</param>
  /// <param name="stored">The workspace's stored choice, or null.</param>
  /// <param name="live">The selected tab's live session, or null.</param>
  private static ModelChoice MergeSettingsChoice(ModelSettingsSnapshot snapshot,
      ModelChoice? stored, AgentSessionViewModel? live)
  {
    ModelChoice update = ModelChoice.From(snapshot.Preferences) with
    {
      Entries = stored?.Entries,
      Variant = stored?.Variant,
      Retention = stored?.Retention,
      Mode = stored?.Mode,
    };
    if (snapshot.Model is not { Kind: ModelChoiceKind.Pinned } model)
    {
      return update;
    }

    live?.ApplyModelChoice(model.Entries, model.Variant, model.Retention, model.Mode);
    return update with
    {
      Entries = model.Entries,
      Variant = model.Variant ?? ModelVariant.Standard,
      Retention = model.Retention,
      Mode = model.Mode,
    };
  }

  /// <summary>Applies a settings-modal result: persists the key (protected) or deletes
  ///     the cleared one, rebuilds the session factory so
  ///     future opens use the new settings, and refreshes the provider surface.
  ///     Already-open tabs keep the wiring they were created with. The update carries
  ///     FULL field state, not a delta; values are normalized defensively here (trimmed,
  ///     blank → cleared) — the stricter no-internal-whitespace rule is the modal's
  ///     boundary. A no-op for hosts that compose sessions themselves (no settings
  ///     snapshot). Persistence is best effort — the same named decision as the provider
  ///     preference.</summary>
  public async Task ApplySettingsAsync(SettingsUpdate update)
  {
    ArgumentNullException.ThrowIfNull(update);
    if (_settings is null)
    {
      return;
    }

    // ONE WRITER FOR BOTH SURFACES: the launcher's Settings entry saves through this same
    // SettingsPersistence, so a key configured before any workspace exists lands exactly as a
    // key configured from a shell does.
    PersistedSettings persisted = await new SettingsPersistence(
        AppPreferences, _keyProtector).ApplyAsync(update, PreferredProviderId).ConfigureAwait(true);
    ConfiguredCommitStyle = update.CommitStyle;

    // Re-hydrate non-secrets from the store they just landed in — the loader's strict
    // binding is the single interpretation of these values (no parallel with-mutators).
    // (Deviation from the plan snippet's literal 'previous.OpenRouter.ApiKey': reading
    // the PRE-save snapshot would resurrect keys this very save cleared — the update
    // carries FULL field state and null keys mean cleared. The keys current to this
    // save are the normalized update values, the same ones persisted above; deviating
    // to re-apply them keeps both contracts — no loss on re-hydration (rebuilt carries
    // none), no resurrection of cleared keys.)
    AgentSettings rebuilt = AppPreferences is not null
        ? await AgentSettingsLoader.LoadAsync(AppPreferences)
        : BindFromUpdate(update); // test seam: no store, same strict binders
    // The Cloudflare credential is overlaid from the SAVE, not from the loader: the loader reads
    // the protected blob and cannot decrypt it, and a field the user cleared must not be
    // restored from the value it replaced.
    _settings = rebuilt.WithApiKeys(persisted.OpenRouterKey)
        .WithManagementKey(persisted.ManagementKey)
        .WithCloudflareCredentialSaved(persisted.CloudflareAccountId, persisted.CloudflareApiToken,
            persisted.CloudflareGatewayId)
        .WithLocalServer(persisted.LocalServerBaseUrl);
    _sessionFactory = _sessionFactory?.WithSettings(_settings);

    // THE WORKSPACE'S OWN SERVICES FOLLOW THE SETTINGS TOO: the vendor catalogs they hold were
    // wired from the previous credential set, so a key saved here reaches the model search
    // before any agent exists.
    if (_workspaceServicesFactory is not null)
    {
      WorkspaceServices? previous = _workspaceServices;
      _workspaceServices = BuildWorkspaceServices(_settings);
      // REBUILT WHETHER OR NOT A TAB IS OPEN: the window's own views hold the services that
      // are about to be disposed, so a workbench left over them would render nothing the
      // moment the last tab closed and handed the window back to it.
      RebuildWorkspaceWorkbench(_workspaceWorkbench?.SelectedView ?? WorkspaceView.Agents);

      if (previous is not null)
      {
        await previous.DisposeAsync().ConfigureAwait(true);
      }
    }

    PushLiveKeys(persisted.OpenRouterKey, persisted.ManagementKey, _settings);
    RefreshProviderSurface(_settings);
  }

  /// <summary>Pulls one vendor's catalog with credential values that are not saved yet, then
  ///     makes both halves of the result live: the credential goes onto every open session's
  ///     carrier, and the pulled entries are adopted by every open catalog of that vendor.
  ///     <para>THE PULL IS THE TEST AND THE FIX IN ONE ACT. A key that answers with models is
  ///     proven, and the models are in the model search immediately - the alternative was a
  ///     restart, because a session's catalog had already been built and cached against a
  ///     credential that did not include this one.</para>
  ///     <para>A FAILED PULL CHANGES NOTHING: the credential is not pushed onto the carriers, so
  ///     a wrong key cannot break a session that was working.</para></summary>
  /// <param name="request">The vendor to read and the form's values for it.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task<Result<ProviderProbeResult>> ProbeProviderAsync(ProviderProbeRequest request,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(request);
    if (ProviderProbe is not { } probe)
    {
      return Result.Failure<ProviderProbeResult>(new DomainError("ProbeUnavailable",
          "this host has no catalog probe wired, so a credential cannot be tested here."));
    }

    Result<ProviderProbeResult> pulled = await probe(request, ct).ConfigureAwait(true);
    if (!pulled.IsSuccess)
    {
      return pulled;
    }

    PushLiveCredential(request.Vendor, request.AccountId, request.ApiToken);
    await AdoptPulledCatalogAsync(request.Vendor, pulled.Value.Entries, ct).ConfigureAwait(true);
    return pulled;
  }

  /// <summary>Pushes a credential that just proved itself onto every open session's carrier for
  ///     that vendor, so the next call a session makes uses it.
  ///     <para>ONLY THE VENDOR THAT WAS PULLED IS TOUCHED: a Cloudflare test must not rewrite the
  ///     OpenRouter key, and a test that changed a provider nobody asked about would be a
  ///     surprise the user could not see.</para></summary>
  /// <param name="vendor">The vendor whose credential was proven.</param>
  /// <param name="accountId">The account id, or null.</param>
  /// <param name="apiToken">The API token, or null.</param>
  private void PushLiveCredential(string vendor, string? accountId, string? apiToken)
  {
    if (!string.Equals(vendor, Providers.Cloudflare, StringComparison.Ordinal))
    {
      return;
    }

    foreach (AgentCellViewModel cell in Tabs.SelectMany(tab => tab.Snapshot()))
    {
      if (cell.Container?.Services.GetService<CloudflareCredentialCarrier>() is { } carrier)
      {
        carrier.Set(accountId, apiToken);
      }
    }
  }

  /// <summary>Hands a pulled catalog to every open session's catalog of that vendor, so the
  ///     model search reads what was just pulled instead of the list it cached at startup.
  ///     <para>A TAB WITH NO CATALOG FOR THE VENDOR IS SKIPPED: the pull already succeeded, and
  ///     a session that cannot hold this vendor's models is not a reason to fail the test.
  ///     </para></summary>
  /// <param name="vendor">The vendor that was pulled.</param>
  /// <param name="entries">The pulled entries.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task AdoptPulledCatalogAsync(string vendor,
      IReadOnlyList<ModelProviderEntry> entries, CancellationToken ct)
  {
    foreach (AgentCellViewModel cell in Tabs.SelectMany(tab => tab.Snapshot()))
    {
      if (cell.Container is not { } container)
      {
        continue;
      }

      Result<IModelCatalog> catalog = container.Services
          .GetRequiredService<IModelProviderResolver>().Catalog(vendor);
      if (catalog.IsSuccess)
      {
        _ = await catalog.Value.AdoptAsync(entries, ct).ConfigureAwait(true);
      }
    }
  }

  /// <summary>Live key push: every open session's carriers take the saved keys
  ///     immediately — the frozen OpenRouterConfiguration snapshot forced a session
  ///     restart to pick a key up (2026-10-08). Both clients read their carrier at
  ///     dispatch, so the NEXT model call and the next openrouter_management call use
  ///     the key just saved, including a key minted by sign-in. Sessions without a
  ///     carrier (headless stubs) skip the push silently.
  ///     <para>THE CLOUDFLARE CREDENTIAL RIDES THE SAME PUSH, for the same reason and with the
  ///     same effect: a credential saved while a session is open is in force on that session's
  ///     next call, instead of requiring the app to be restarted.</para></summary>
  private void PushLiveKeys(string? openRouterKey, string? managementKey, AgentSettings settings)
  {
    foreach (AgentCellViewModel cell in Tabs.SelectMany(tab => tab.Snapshot()))
    {
      if (cell.Container is not { } container)
      {
        continue;
      }

      IServiceProvider services = container.Services;
      if (services.GetService<OpenRouterApiKeyCarrier>() is { } modelKey)
      {
        modelKey.Current = openRouterKey;
      }

      if (services.GetService<OpenRouterManagementKeyCarrier>() is { } management)
      {
        management.Current = managementKey;
      }

      if (services.GetService<CloudflareCredentialCarrier>() is { } cloudflare)
      {
        cloudflare.Set(settings.Cloudflare?.AccountId, settings.Cloudflare?.ApiToken,
            settings.Cloudflare?.GatewayId);
      }
    }
  }

  /// <summary>Re-derives the offered providers from the rebuilt settings and moves the
  ///     pre-selection onto the first configured one when the current pick vanished.</summary>
  private void RefreshProviderSurface(AgentSettings settings)
  {
    AvailableProviders = ProvidersFrom(settings);
    if (!AvailableProviders.Any(p => p.Id == PreferredProviderId) && AvailableProviders.Count > 0)
    {
      PreferredProviderId = AvailableProviders[0].Id;
    }
  }

  private static string? Normalize(string? key)
  {
    string trimmed = key?.Trim() ?? string.Empty;
    return trimmed.Length == 0 ? null : trimmed;
  }

  /// <summary>Rebuilds the non-secret settings from a settings-modal update when no
  ///     preference store exists (test seam) — the same strict binders
  ///     <see cref="AgentSettingsLoader.LoadAsync"/> runs and the same shared
  ///     preference-key error naming, so there is exactly one interpretation of
  ///     the persisted text either way.</summary>
  private static AgentSettings BindFromUpdate(SettingsUpdate update)
  {
    AgentRunOptions subAgents;
    WatchdogSettings? watchdog;
    try
    {
      subAgents = AgentRunConfiguration.Bind(
          null,
          Normalize(update.MaxConcurrentAgentsText)
              ?? AgentSettingsDefaults.MaxConcurrentAgents.ToString(CultureInfo.InvariantCulture),
          Normalize(update.RootTurnIdleText));
      watchdog = AgentRunConfiguration.BindWatchdog(
          Normalize(update.WatchdogTickText), Normalize(update.WatchdogIdleText),
          Normalize(update.WatchdogWrapUpText));
    }
    catch (InvalidOperationException ex)
    {
      // The same surfaced names as the loader path — one shared translation
      // (AgentSettingsLoader.WithPreferenceKeyName): the binders' retired
      // config-path key names never leak through this seam either.
      throw AgentSettingsLoader.WithPreferenceKeyName(ex);
    }
    return new AgentSettings(
        new OpenRouterSettings(null, AgentSettingsLoader.BindBaseUrl(Normalize(update.OpenRouterBaseUrlText),
#pragma warning disable S1075 // Anchored provider default; the loader's own seam carries the same named decision.
            AgentPreferenceKeys.OpenRouterBaseUrl, OpenRouterSettings.DefaultBaseUrl)),
#pragma warning restore S1075
        subAgents,
        Watchdog: watchdog,
        Cloudflare: BindCloudflare(update),
        LocalServer: BindLocalServer(update));
  }

  /// <summary>The Cloudflare credential a store-less rebind carries, or null when the update
  ///     states no member at all. Blank text is a cleared field, not a configured one.</summary>
  /// <param name="update">The confirmed update.</param>
  private static CloudflareSettings? BindCloudflare(SettingsUpdate update)
  {
    string? accountId = Normalize(update.CloudflareAccountId);
    string? apiToken = Normalize(update.CloudflareApiToken);
    string? gatewayId = Normalize(update.CloudflareGatewayId);
    return accountId is null && apiToken is null && gatewayId is null
        ? null
        : new CloudflareSettings(accountId, apiToken, gatewayId);
  }

  /// <summary>The local server address a store-less rebind carries, or null when the update
  ///     states none. Blank text is a cleared field, which means the default address.</summary>
  /// <param name="update">The confirmed update.</param>
  private static LocalServerSettings? BindLocalServer(SettingsUpdate update)
      => Normalize(update.LocalServerBaseUrl) is { } address ? new LocalServerSettings(address) : null;

  /// <summary>The vendors this build can serve a session with, as the shell's own surfaces name
  ///     them. Every vendor is offered when its credential is configured: a session's models are
  ///     chosen per row in Model Settings, so no surface asks which provider to use.
  ///     <para>THE LIST IS NOT A SELECTION CONTROL. It gates opening an agent (a shell with no
  ///     configured vendor has nothing to serve a turn) and it is what the model picker reads to
  ///     know which catalogs exist.</para></summary>
  /// <param name="settings">The settings the shell is currently bound to.</param>
  private static List<ProviderOption> ProvidersFrom(AgentSettings settings)
  {
    List<ProviderOption> providers = [];
    if (settings.HasOpenRouter)
    {
      providers.Add(new ProviderOption(Providers.OpenRouter, Providers.DisplayName(Providers.OpenRouter)));
    }

    if (settings.HasCloudflare)
    {
      providers.Add(new ProviderOption(Providers.Cloudflare, Providers.DisplayName(Providers.Cloudflare)));
    }

    // A LOCAL SERVER NEEDS NO CREDENTIAL, but it does need an address.
    if (settings.HasLocalServer)
    {
      providers.Add(new ProviderOption(Providers.Local, Providers.DisplayName(Providers.Local)));
    }

    return providers;
  }

  /// <summary>Opens a new agent tab over <paramref name="workspaceRoot"/>, wired
  ///     exclusively for <paramref name="providerName"/> for the tab's whole lifetime.
  ///     Fails with a structured error when the session cannot be created; the shell
  ///     surfaces it. Reopening an already-open (directory, provider) pair selects its
  ///     existing tab instead — the same directory may be open under both providers.</summary>
  public async Task<Result<AgentTabViewModel>> OpenAgentAsync(string workspaceRoot, string providerName)
      => await OpenAgentCoreAsync(workspaceRoot, providerName, reuseExistingTab: true).ConfigureAwait(true);

  /// <summary>Starts one more agent in the workspace this shell is bound to, with the
  ///     preferred provider, and returns the CARD it occupies.
  ///     <para>ONE GRID PER WINDOW: the first agent creates the window's grid and the rest
  ///     append a card to it, so a window holding five agents still has one grid. Fails with
  ///     <c>NoWorkspace</c> when the host bound no root.</para></summary>
  public async Task<Result<AgentCellViewModel>> AddAgentInWorkspaceAsync()
  {
    if (WorkspaceRoot is null)
    {
      return Result.Failure<AgentCellViewModel>(new DomainError("NoWorkspace",
          "this window is not bound to a workspace; open one from the launcher."));
    }

    if (Grid is { } grid)
    {
      return await AddCellAsync(grid, prompt: null).ConfigureAwait(true);
    }

    Result<AgentTabViewModel> opened = await OpenAgentInWorkspaceAsync().ConfigureAwait(true);
    return opened.IsSuccess
        ? Result.Success(opened.Value.Cells[0])
        : Result.Failure<AgentCellViewModel>(opened.Error);
  }

  /// <summary>Opens the workspace's agent grid, or returns the one already open. The grid is
  ///     the window's single one, so a second call returns the grid that exists rather than
  ///     opening another. Fails with <c>NoWorkspace</c> when the host bound no root.</summary>
  public Task<Result<AgentTabViewModel>> OpenAgentInWorkspaceAsync()
      => WorkspaceRoot is null
          ? Task.FromResult(Result.Failure<AgentTabViewModel>(new DomainError("NoWorkspace",
              "this window is not bound to a workspace; open one from the launcher.")))
          : OpenAgentCoreAsync(WorkspaceRoot, PreferredProviderId, reuseExistingTab: true);

  /// <summary>The open path both entry points share. <paramref name="reuseExistingTab"/> false
  ///     always appends: a caller that asked for another agent gets one.</summary>
  private async Task<Result<AgentTabViewModel>> OpenAgentCoreAsync(string workspaceRoot,
      string providerName, bool reuseExistingTab)
  {
    // The root is VALIDATED, not trusted: a blank or unresolvable path must
    // fail with a NAMED error, never an exception. Path.GetFullPath throws on
    // both (ArgumentNullException / ArgumentException), and this method runs
    // inside the launch handler - an escaping exception took the whole
    // process down on 2026-10-20.
    Result<string> resolved = ResolveWorkspaceRoot(workspaceRoot);
    if (!resolved.IsSuccess)
    {
      return Result.Failure<AgentTabViewModel>(resolved.Error);
    }

    string full = resolved.Value;
    // ONE WINDOW IS ONE WORKSPACE: a root that is not this shell's own would put a tab in the
    // strip that belongs to another folder, which is the per-tab workspace choice the launcher
    // replaces. An unbound shell constrains nothing - it has no own root to compare against.
    if (WorkspaceRoot is not null && !WorkspaceIdentity.PathsEqual(WorkspaceRoot, full))
    {
      return Result.Failure<AgentTabViewModel>(new DomainError("ForeignWorkspace",
          $"this window is bound to '{WorkspaceRoot}'; it cannot open '{full}'."));
    }

    if (reuseExistingTab)
    {
      // THE TAB'S OWN IDENTITY: a tab whose last card was closed still matches, and reading
      // the live container here would throw instead of reusing it.
      AgentTabViewModel? existing = Tabs.FirstOrDefault(t =>
          string.Equals(t.WorkspaceRoot, full, StringComparison.OrdinalIgnoreCase)
          && string.Equals(t.ProviderName, providerName, StringComparison.Ordinal));
      if (existing is not null)
      {
        SelectedTab = existing;
        return Result.Success(existing);
      }
    }

    IsOpeningAgent = true;
    // COUNTED AS A START (issue #368): an open in flight holds a host process before its tab
    // exists, so a shutdown begun meanwhile must wait for it rather than walk past it.
    BeginStart();
    try
    {
      // Session construction builds a DI container and persists the root row —
      // core work that never belongs on the UI thread. Context flow is suppressed
      // alongside the thread switch, same reasoning as for OffUiThread in DesktopHost:
      // Task.Run alone still flows the caller's SynchronizationContext.
      Task<Result<AgentSession>> scheduled;
      // THE HOST'S OWNER CROSSES THE CUT BY HAND: suppression drops an AsyncLocal as well as
      // the framework's context, so a claim left ambient would read null inside the build.
      OwnerScope? owner = HostProcessLedger.CaptureOwner();
      using (ExecutionContext.SuppressFlow())
      {
        scheduled = Task.Run(() =>
        {
          HostProcessLedger.RestoreOwner(owner);
          return _createSession(full, providerName);
        });
      }

      Result<AgentSession> created = await scheduled;
      if (!created.IsSuccess)
      {
        return Result.Failure<AgentTabViewModel>(created.Error);
      }

      // AN OPEN THAT OUTLIVED THE SHUTDOWN IS NOT ATTACHED (issue #368): a tab added after the
      // walk would hold a host nothing disposes, so the session is disposed instead.
      if (_shuttingDown)
      {
        await DisposeOrphanedSessionAsync(created.Value).ConfigureAwait(true);
        return Result.Failure<AgentTabViewModel>(new DomainError("ShellClosing",
            "the app is shutting down; the workspace was not opened."));
      }

      return Result.Success(await AttachSessionAsync(created.Value));
    }
    // Named decision (CA1031): a failed open is INFORMATION, not a crash. This method
    // runs on the UI dispatcher, where an escaping exception tears the whole process
    // down (the 2026-10-21 crash: a NullReferenceException from the host lookup
    // killed the app on workspace open). Every fault becomes a named error the shell
    // surfaces in a dialog.
#pragma warning disable CA1031, S2486 // Do not catch general exception types
    catch (Exception ex)
#pragma warning restore CA1031, S2486
    {
      return Result.Failure<AgentTabViewModel>(
          new DomainError("SessionOpenFailed", "the workspace could not be opened: " + ex.Message));
    }
    finally
    {
      IsOpeningAgent = false;
      EndStart();
    }
  }

  /// <summary>Applies a workspace settings save: persists the three lists that belong to ONE
  ///     workspace under the workspace-scoped keys the session factory reads at container
  ///     build, so the NEXT open of that workspace carries them. The lists carry FULL state -
  ///     an empty list deletes its key (nothing configured), a non-empty one serializes
  ///     verbatim.
  ///     <para>REFUSES A FOREIGN ROOT. The keys are derived from the root, so a save naming a
  ///     directory this window is not bound to would write another workspace's settings from
  ///     this one; it fails with <c>ForeignWorkspace</c> and persists nothing. A shell bound to
  ///     nothing has no own root to compare against and accepts the save, exactly as the open
  ///     path does.</para>
  ///     <para>The root is VALIDATED, not trusted: an unresolvable path is a NAMED failure
  ///     (InvalidWorkspace), never an escaping exception.</para>
  ///     <para>Best effort per list, the same named decision as every other preference write: a
  ///     failed write logs to stderr rather than failing the save, so the worst case is a
  ///     setting that did not land rather than a lost window.</para></summary>
  /// <param name="save">The three lists and the root they belong to.</param>
  public async Task<Result<bool>> ApplyWorkspaceSettingsAsync(WorkspaceSettingsSave save)
  {
    ArgumentNullException.ThrowIfNull(save);

    Result<string> root = ResolveWorkspaceRoot(save.WorkspaceRoot);
    if (!root.IsSuccess)
    {
      return Result.Failure<bool>(root.Error);
    }

    if (WorkspaceRoot is not null && !WorkspaceIdentity.PathsEqual(WorkspaceRoot, root.Value))
    {
      return Result.Failure<bool>(new DomainError("ForeignWorkspace",
          $"this window is bound to '{WorkspaceRoot}'; it cannot write the settings of '{root.Value}'."));
    }

    if (AppPreferences is null)
    {
      return Result.Success(true); // test seam: nothing is remembered
    }

    await SettingsPersistence.PersistFileListAsync(AppPreferences,
        SessionFilePreferences.WorkspaceKey(root.Value), save.SessionFiles,
        SessionFilePreferences.Serialize).ConfigureAwait(true);
    await SettingsPersistence.PersistFileListAsync(AppPreferences,
        SkillDirectoryPreferences.WorkspaceKey(root.Value), save.SkillDirectories,
        SkillDirectoryPreferences.Serialize).ConfigureAwait(true);
    await SettingsPersistence.PersistFileListAsync(AppPreferences,
        WorkflowDirectoryPreferences.WorkspaceKey(root.Value), save.WorkflowDirectories ?? [],
        WorkflowDirectoryPreferences.Serialize).ConfigureAwait(true);
    // Trusted directories (issue #96) are WORKSPACE-scoped: an approval says 'in THIS
    // workspace the agent may reach this external root', and a global list would widen
    // every other workspace's reach the moment one approves something.
    await PersistTrustedDirectoriesAsync(TrustedDirectoryPreferences.WorkspaceKey(root.Value),
        save.TrustedDirectories);

    return Result.Success(true);
  }

  /// <summary>The two model choices one workspace holds beside its main model, for the Models
  ///     page.</summary>
  /// <param name="workspaceRoot">The workspace the choices are keyed by.</param>
  public async Task<WorkspaceModelChoices> ReadWorkspaceModelChoicesAsync(string workspaceRoot)
      => new(
          await ReadWorkspaceModelAsync(WorkspaceModelPreferences.SubAgentKey(workspaceRoot)).ConfigureAwait(true),
          await ReadWorkspaceModelAsync(WorkspaceModelPreferences.NarrationKey(workspaceRoot)).ConfigureAwait(true));

  /// <summary>The single-choice model search a model choice is picked from, or null when no
  ///     catalog is reachable.</summary>
  public ModelPickerViewModel? BuildModelSearch() =>
      SelectedTabCatalogLoader is { } loadCatalog
          ? new ModelPickerViewModel(loadCatalog, [], vendors: OfferedModelVendors,
              sessionVendor: PreferredProviderId)
          {
            SingleChoice = true,
          }
          : null;

  /// <summary>One workspace model row as stored, or null when the workspace chose none. A
  ///     stored value that does not parse reads as no choice.</summary>
  /// <param name="key">The preference key.</param>
  private async Task<ModelSelectionEntry?> ReadWorkspaceModelAsync(string key)
  {
    if (AppPreferences is null)
    {
      return null;
    }

    string? stored = await AppPreferences.GetAsync(key).ConfigureAwait(true);
    Result<ModelSelectionEntry?> parsed = WorkspaceModelPreferences.Parse(stored);
    return parsed.IsSuccess ? parsed.Value : null;
  }

  /// <summary>The model choice a model-launched sibling runs on: the workspace's default
  ///     sub-agent model, or null when the workspace chose none. A user-launched agent never
  ///     reads it: that agent runs on the workspace's main model.
  ///     <para>A stored value that does not parse reads as no choice, so a corrupt row leaves
  ///     the launch on the workspace's main model rather than refusing it.</para></summary>
  /// <param name="workspaceRoot">The workspace the choice is keyed by.</param>
  private async Task<ModelChoice?> ReadSubAgentModelChoiceAsync(string workspaceRoot)
      => await ReadWorkspaceModelAsync(WorkspaceModelPreferences.SubAgentKey(workspaceRoot))
              .ConfigureAwait(true) is { } entry
          ? new ModelChoice { Entries = [entry] }
          : null;

  /// <summary>Persists the two workspace model rows the Models page confirmed: the model a
  ///     model-launched sibling runs on, and the model the change narration is asked through.
  ///     The main model is saved by the model page's own path, so this seam never touches it.
  ///     </summary>
  /// <param name="workspaceRoot">The workspace the rows are keyed by.</param>
  /// <param name="choices">The choices the page confirmed.</param>
  public async Task<Result<bool>> ApplyWorkspaceModelChoicesAsync(string workspaceRoot,
      WorkspaceModelChoices choices)
  {
    ArgumentNullException.ThrowIfNull(choices);
    Result<string> root = ResolveWorkspaceRoot(workspaceRoot);
    if (!root.IsSuccess)
    {
      return Result.Failure<bool>(root.Error);
    }

    if (WorkspaceRoot is not null && !WorkspaceIdentity.PathsEqual(WorkspaceRoot, root.Value))
    {
      return Result.Failure<bool>(new DomainError("ForeignWorkspace",
          $"this window is bound to '{WorkspaceRoot}'; it cannot write the settings of '{root.Value}'."));
    }

    await PersistWorkspaceModelAsync(WorkspaceModelPreferences.SubAgentKey(root.Value),
        choices.SubAgentModel).ConfigureAwait(true);
    await PersistWorkspaceModelAsync(WorkspaceModelPreferences.NarrationKey(root.Value),
        choices.NarrationModel).ConfigureAwait(true);
    return Result.Success(true);
  }

  /// <summary>Writes one workspace model row: a chosen model serializes, and no choice deletes
  ///     the key.</summary>
  /// <param name="key">The preference key.</param>
  /// <param name="entry">The model and the vendor that serves it, or null to clear.</param>
  private async Task PersistWorkspaceModelAsync(string key, ModelSelectionEntry? entry)
  {
    if (AppPreferences is not { } preferences)
    {
      return;
    }

    // Named decision (CA1031): preference persistence must not take the shell down.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      _ = entry is { } chosen
          ? await preferences.SetAsync(key, WorkspaceModelPreferences.Serialize(chosen)).ConfigureAwait(true)
          : await preferences.DeleteAsync(key).ConfigureAwait(true);
    }
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync(
          $"workspace model preference write failed for '{key}': {ex.Message}").ConfigureAwait(true);
    }
#pragma warning restore CA1031
  }

  /// <summary>Resolves the launch choice's workspace root to its full path, or
  ///     fails with a NAMED error. A null or blank root is refused outright
  ///     (InvalidWorkspace) — it can never reach Path.GetFullPath, which throws on
  ///     both. A path that cannot be resolved (an embedded null character, a
  ///     malformed path) is refused the same way, with the reason in the message.</summary>
  private static Result<string> ResolveWorkspaceRoot(string? workspaceRoot)
  {
    if (string.IsNullOrWhiteSpace(workspaceRoot))
    {
      return Result.Failure<string>(new DomainError("InvalidWorkspace",
          "workspace root must be a non-empty directory path."));
    }

    try
    {
      return Result.Success(Path.GetFullPath(workspaceRoot));
    }
    catch (Exception ex) when (
        ex is ArgumentException or NotSupportedException or PathTooLongException)
    {
      return Result.Failure<string>(new DomainError("InvalidWorkspace",
          "workspace root could not be resolved: " + ex.Message));
    }
  }

  /// <summary>Writes the trusted-directory list (issue #96): an empty list deletes the key
  ///     (nothing approved), a non-empty one serializes verbatim. Best effort, the same
  ///     named decision as every other preference write - a failed write logs to stderr and
  ///     never fails the launch, so the worst case is a session opened without the approval
  ///     the user just made rather than a lost workspace.</summary>
  private async Task PersistTrustedDirectoriesAsync(string preferenceKey,
      IReadOnlyList<TrustedDirectoryEntry> entries)
  {
    if (AppPreferences is not { } preferences)
    {
      return; // test seam: nothing is remembered
    }

    // Named decision (CA1031): preference persistence must not take the launch down.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      bool landed = entries.Count == 0
          ? await preferences.DeleteAsync(preferenceKey)
          : await preferences.SetAsync(preferenceKey, TrustedDirectoryPreferences.Serialize(entries));
      if (!landed)
      {
        await Console.Error.WriteLineAsync($"preference write failed for '{preferenceKey}'");
      }
    }
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync($"preference write failed for '{preferenceKey}': {ex.Message}");
    }
#pragma warning restore CA1031
  }

  /// <summary>Resumes a persisted root session by id: its transcript replays into the
  ///     tab, so the conversation continues where it stopped. A session already open in
  ///     a tab is selected, never double-resumed. The provider and workspace come from
  ///     the persisted record; a fresh open stays the only way to start a new session
  ///     for a directory. Fails with the factory's structured error; the shell surfaces
  ///     it.</summary>
  public async Task<Result<AgentTabViewModel>> ResumeSessionAsync(AgentId sessionId)
  {
    // A SESSION ALREADY SHOWING IS NOT RESUMED AGAIN (it would fork the conversation): the
    // window's grid is selected, and the caller learns the grid that holds it.
    if (Grid is { } open && open.FindCell(sessionId) is not null)
    {
      SelectedTab = open;
      return Result.Success(open);
    }

    IsOpeningAgent = true;
    try
    {
      // Container build + transcript hydration — off the UI thread, context flow
      // suppressed, exactly like a fresh open.
      Task<Result<AgentSession>> scheduled;
      OwnerScope? owner = HostProcessLedger.CaptureOwner();
      using (ExecutionContext.SuppressFlow())
      {
        scheduled = Task.Run(() =>
        {
          HostProcessLedger.RestoreOwner(owner);
          return _resumeSession(sessionId);
        });
      }

      Result<AgentSession> resumed = await scheduled;
      if (!resumed.IsSuccess)
      {
        return Result.Failure<AgentTabViewModel>(resumed.Error);
      }

      // RESUMING BRINGS AN AGENT BACK AS A CARD in the window's grid - the same act as '+',
      // carrying the old transcript. There is no strip for it to open into.
      if (Grid is { } grid)
      {
        _ = await AppendSessionAsync(grid, resumed.Value, Tabs.IndexOf(grid), prompt: null,
            new AppendOptions(Placement: CellPlacement.Append)).ConfigureAwait(true);
        return Result.Success(grid);
      }

      return Result.Success(await AttachSessionAsync(resumed.Value));
    }
    // Named decision (CA1031): a failed resume is INFORMATION, not a crash - the same
    // rule as a fresh open, for the same reason (the UI dispatcher has no handler).
#pragma warning disable CA1031, S2486 // Do not catch general exception types
    catch (Exception ex)
#pragma warning restore CA1031, S2486
    {
      return Result.Failure<AgentTabViewModel>(
          new DomainError("SessionResumeFailed", "the session could not be resumed: " + ex.Message));
    }
    finally
    {
      IsOpeningAgent = false;
    }
  }

  /// <summary>Starts a NEW session in <paramref name="tab"/>'s workspace beside the agents
  ///     already there: the chat that asked keeps its card, its session, its host, and its
  ///     input, and the new agent arrives as its own cell at the end of the grid.
  ///     <para>NO CELL IS RETIRED, so a turn in flight in the old chat keeps running and is
  ///     not a reason to refuse the launch.</para>
  ///     <para>The start is SEEDED with an ALREADY-BUILT message list: a brief rendered from
  ///     the records arrives as messages rather than as a summary string — flattening it back
  ///     to text and re-wrapping it would lose the shape the renderer chose and give the
  ///     caller a second way to state the seed.</para>
  ///     <para>An EMPTY or null seed is a plain launch: no seed message, no turn.</para>
  ///     <para>Must run on the UI thread: it mutates <see cref="Tabs"/>.</para></summary>
  /// <param name="tab">The tab the new session lands in.</param>
  /// <param name="prompt">The first turn's text; EMPTY means seed-only.</param>
  /// <param name="seed">The seeded prefix, or null for a plain launch.</param>
  public async Task<Result<AgentTabViewModel>> StartNewSessionAsync(AgentTabViewModel tab,
      string? prompt, IReadOnlyList<Message>? seed)
  {
    Result<StartedSession> started =
        await StartSessionAsync(tab, prompt, seed,
            new LaunchSlot(PredecessorId: null, AnchorRoot: null, Supersedes: false))
            .ConfigureAwait(true);
    return started.IsSuccess
        ? Result.Success(started.Value.Tab)
        : Result.Failure<AgentTabViewModel>(started.Error);
  }

  /// <param name="tab">The tab the new session lands in.</param>
  /// <param name="prompt">The first turn's text; EMPTY means seed-only.</param>
  /// <param name="seed">The seeded prefix, or null for a plain launch.</param>
  /// <param name="launch">How this launch sits in the grid: where it retires from, whether it
  ///     retires anything at all, and which checkout it works in.</param>
  /// <param name="label">The caption the new cell shows, or null for the workspace name. A plan
  ///     step's session states one so a grid of several agents says which step each works.</param>
  private async Task<Result<StartedSession>> StartSessionAsync(AgentTabViewModel tab,
      string? prompt, IReadOnlyList<Message>? seed, LaunchSlot? launch = null,
      string? label = null)
  {
    AgentId? predecessorId = launch?.PredecessorId;
    string? anchorRoot = launch?.AnchorRoot;
    ArgumentNullException.ThrowIfNull(tab);
    Result<StartedSession>? refusal = RefuseUnlaunchable(tab, predecessorId, ReplacesACell(launch));
    if (refusal is not null)
    {
      return refusal;
    }

    if (seed is { Count: 0 })
    {
      seed = null;
    }

    SeededSessionCreator? creator = _createSeededSession;
    bool seeded = seed is not null;
    refusal = RefuseUnseedable(seeded, creator);
    if (refusal is not null)
    {
      return refusal;
    }

    // THE TAB'S WORKSPACE, NOT ITS LIVE CELL'S CHECKOUT: a group member's cell is anchored at its
    // own worktree, so the live container names that directory once one is appended. A launch
    // built from it would put the next session's stores - plan and chain alike - under the
    // worktree's identity instead of the workspace's.
    string workspaceRoot = tab.WorkspaceRoot;
    string providerName = tab.ProviderName;
    int index = Tabs.IndexOf(tab);

    // THE START OWNS A HOST FROM HERE (issue #368): counted BEFORE the container is built, so
    // a shutdown that begins while this one is in flight waits for it instead of returning
    // over a host process no cell names yet.
    BeginStart();
    try
    {
      // Container build + root-row persistence — core work that never belongs on the UI
      // thread, exactly like a fresh open (context flow suppressed for the same reason).
      Task<Result<AgentSession>> scheduled;
      // THE HOST'S OWNER CROSSES THE CUT BY HAND: suppression drops an AsyncLocal as well as the
      // framework's context, so a claim left ambient would read null inside the build and every
      // fact would lose the test that caused it. Captured here, restored there.
      OwnerScope? owner = HostProcessLedger.CaptureOwner();
      using (ExecutionContext.SuppressFlow())
      {
        scheduled = Task.Run(() =>
        {
          HostProcessLedger.RestoreOwner(owner);
          return creator is not null && seeded
              ? creator(workspaceRoot, providerName, seed, anchorRoot)
              : _createSession(workspaceRoot, providerName);
        });
      }

      Result<AgentSession> created;
      try
      {
        created = await scheduled;
      }
      // Named decision (CA1031): a failed launch is INFORMATION, not a crash — this path is
      // reached from the UI dispatcher and from the host's session-request path, where an
      // escaping exception has no handler at all.
#pragma warning disable CA1031, S2486 // Do not catch general exception types
      catch (Exception ex)
#pragma warning restore CA1031, S2486
      {
        return Result.Failure<StartedSession>(new DomainError("SessionLaunchFailed",
            "the new session could not be started: " + ex.Message));
      }

      if (!created.IsSuccess)
      {
        // The factory's own typed code travels through verbatim (SessionLaunchFailed only
        // wraps a thrown fault, never a refused Result).
        return Result.Failure<StartedSession>(created.Error);
      }

      return Result.Success(await AppendSessionAsync(tab, created.Value, index, prompt,
          new AppendOptions(PredecessorId: predecessorId,
              Placement: ReplacesACell(launch) ? CellPlacement.Supersede : CellPlacement.Append,
              Label: label)));
    }
    finally
    {
      EndStart();
    }
  }

  /// <summary>The view-model of the session a request NAMES - its own cell, or the tab's live
  ///     one when the request names none or the named cell is gone.
  ///     <para>EVERY CELL OWNS ONE, SO WHICH ONE IS NAMED DECIDES THREE THINGS (issue #329):
  ///     whether the tab is busy, which turn to wait for, and WHICH HOST CHANNEL CARRIES THE
  ///     ANSWER (issue #338). Each cell wires its request handler over its own session, so
  ///     answering on the tab's primary would deliver the id to a host that has no such pending
  ///     request and leave the host that asked waiting until its turn ended.
  ///     </para>
  ///     <para>READING THE PRIMARY WOULD ALSO FIND THE WRONG AGENT: a chain step is its own agent
  ///     with its own cell, so the primary is an idle agent nothing is about to touch - the #322
  ///     wait would return at once and the teardown would dispose a container with a turn still
  ///     running through it.</para>
  ///     <para>A CLOSED TAB STILL ANSWERS (issue #339): closing a tab retires every cell but
  ///     keeps the cards, so the tab has no live view-model left while the retired ones still
  ///     carry the channel the host is waiting on. The fallback is the first card, which is
  ///     what lets the TabClosed answer reach the host that asked instead of throwing.</para></summary>
  /// <param name="tab">The tab the request landed in.</param>
  /// <param name="sessionId">The session the request names, or null for the tab's live one.</param>
  private static AgentSessionViewModel SessionViewModelOf(AgentTabViewModel tab, AgentId? sessionId)
    => (sessionId is { } id ? tab.FindCellViewModel(id) : null)
        ?? tab.LiveViewModel
        ?? tab.Snapshot()[0].ViewModel;

  /// <summary>The refusal a launch earns when the tab cannot receive it, or null when it can:
  ///     a closed tab has nowhere to put the session, and a busy cell is a turn in flight that
  ///     replacing would tear down mid-stream.
  ///     <para>THE BUSY SESSION IS THE ONE BEING RETIRED (issue #329), not the tab's primary: a
  ///     chain step occupies its own cell, so the cell that must be idle is the predecessor's.
  ///     Checking the primary there would test an agent the launch does not touch.</para>
  ///     <para>A LAUNCH THAT RETIRES NOTHING IS NEVER REFUSED FOR BUSYNESS. The refusal exists
  ///     because replacing a cell would tear its running turn down mid-stream; a sibling tears
  ///     nothing down, so the turn it arrives beside is not a reason to refuse it.</para></summary>
  /// <param name="tab">The tab the launch lands in.</param>
  /// <param name="predecessorId">The session this launch retires, or null for the primary cell.</param>
  /// <param name="supersedes">Whether this launch replaces a cell at all.</param>
  private Result<StartedSession>? RefuseUnlaunchable(AgentTabViewModel tab, AgentId? predecessorId,
      bool supersedes) =>
      Tabs.Contains(tab) ? RefuseBusyCell(tab, predecessorId, supersedes) : TabClosed();

  /// <summary>The refusal for a tab that is no longer open: the session has nowhere to land.</summary>
  private static Result<StartedSession> TabClosed() =>
      Result.Failure<StartedSession>(new DomainError("TabClosed",
          "that tab is no longer open; no session was started."));

  /// <summary>The refusal for a cell with a turn in flight: replacing it would tear the running
  ///     turn down mid-stream, so the launch is refused instead of racing it.</summary>
  /// <param name="tab">The tab the launch lands in.</param>
  /// <param name="predecessorId">The session this launch retires, or null for the primary cell.</param>
  /// <param name="supersedes">Whether this launch replaces a cell at all.</param>
  private static Result<StartedSession>? RefuseBusyCell(AgentTabViewModel tab, AgentId? predecessorId,
      bool supersedes) =>
      supersedes && SessionViewModelOf(tab, predecessorId).IsBusy
          ? Result.Failure<StartedSession>(new DomainError("TurnBusy",
              "a turn is running in that tab; stop it before starting a new session."))
          : null;

  /// <summary>The refusal a launch earns when its seed cannot be carried, or null when it can
  ///     be: a host with no seeded creator would silently drop the brief or the handoff summary
  ///     the seed exists to carry.</summary>
  /// <param name="seeded">Whether this launch carries a seed or a chain contract.</param>
  /// <param name="creator">The host's seeded creator, or null.</param>
  private static Result<StartedSession>? RefuseUnseedable(bool seeded, SeededSessionCreator? creator)
    => seeded && creator is null
        ? Result.Failure<StartedSession>(new DomainError("SeedUnsupported",
            "this host cannot seed a new session's conversation; the handoff summary would be lost."))
        : null;

  /// <summary>What one start produced: the tab it landed in, and the id of the session it
  ///     started.
  ///     <para>THE ID IS THE NEW CELL'S, NEVER THE TAB'S FIRST. Every start appends (issue
  ///     #332), so the session just started is a cell of its own while the agent it superseded
  ///     keeps the one it had - and every caller that answers with 'the session I just started'
  ///     needs the new one.</para></summary>
  /// <param name="Tab">The tab the session landed in.</param>
  /// <param name="RootId">The session that was started.</param>
  private sealed record StartedSession(AgentTabViewModel Tab, AgentId RootId);

  /// <summary>Where a launch lands and what it works on: the session it retires, whether it
  ///     retires one at all, and the checkout its work happens in.
  ///     <para><paramref name="PredecessorId"/> null means the first live cell is the one
  ///     replaced; <paramref name="AnchorRoot"/> null means the session works in the
  ///     workspace itself, which is every session but a group member's.</para>
  ///     <para><paramref name="Supersedes"/> false starts a SIBLING: the new session arrives
  ///     beside the ones already in the grid and retires nothing, which is what a workflow
  ///     node, a model's own launch, and `/new` all do.</para></summary>
  /// <param name="PredecessorId">The session this launch retires, or null.</param>
  /// <param name="AnchorRoot">The checkout the session works in, or null for the workspace.</param>
  /// <param name="Supersedes">Whether this launch replaces a cell already in the grid.</param>
  private sealed record LaunchSlot(AgentId? PredecessorId, string? AnchorRoot,
      bool Supersedes = true);

  /// <summary>Whether a launch replaces a cell already in the grid: true unless the launch
  ///     states otherwise.</summary>
  /// <param name="launch">The launch, or null for an ordinary one.</param>
  private static bool ReplacesACell(LaunchSlot? launch) => launch?.Supersedes ?? true;

  /// <summary>What a model's own launch tells the app about the cell it produces (issue
  ///     #338): the caption the caller named, and the model it asked to serve that agent.
  ///     <para>ITS PRESENCE IS THE SIBLING FLAG. A launch carries this and therefore supersedes
  ///     no cell; a chain advance and a handoff pass null and keep retiring the agent they
  ///     continue. One nullable value, so the two routes cannot disagree about which one they
  ///     are.</para></summary>
  /// <param name="Label">The caption the new cell shows, or null for the workspace name.</param>
  /// <param name="Choice">The model choice the launch named, or null to inherit the
  ///     workspace's own stored choice in full.</param>
  private sealed record AgentLaunchPresentation(string? Label, ModelChoice? Choice);

  /// <summary>Applies the model choice a launch named to the session it started (issue #338).
  ///     A launch that named none inherits the workspace's own stored choice in full, because
  ///     the restore that runs before this one already landed it; a launch that named part of
  ///     one overrides exactly the members it stated and keeps the rest of the workspace's
  ///     choice. A choice the session cannot apply (no preference carrier) says so in its own
  ///     transcript rather than reporting a model it never set.</summary>
  /// <param name="session">The session just started.</param>
  /// <param name="sessionVm">The view-model of the session just started.</param>
  /// <param name="launch">The launch, or null when this was not one.</param>
  private static void ApplyLaunchChoice(AgentSession session, AgentSessionViewModel sessionVm,
      AgentLaunchPresentation? launch)
  {
    if (launch?.Choice is not { } choice || session.Preferences is null)
    {
      return;
    }

    sessionVm.ApplyModelChoice(choice);
  }

  /// <summary>Persists a plan-mode change on the session's root row; a container that holds
  ///     no agent store (headless stubs) persists nothing.</summary>
  private static async Task PersistPlanModeForAsync(AgentSession session, bool enabled)
  {
    if (session.Services.GetService(typeof(IAgentStore)) is IAgentStore store)
    {
      _ = await store.SetPlanModeAsync(session.RootId, enabled).ConfigureAwait(false);
    }
  }

  /// <summary>The model choice a session request carried, or null when it carried none. A
  ///     document that does not parse is a wire fault, answered as its own refusal rather than
  ///     quietly inheriting the workspace's choice.</summary>
  /// <param name="json">The choice document, or null.</param>
  private static Result<ModelChoice?> ParseChoice(string? json)
      => string.IsNullOrWhiteSpace(json)
          ? Result.Success<ModelChoice?>(null)
          : ModelChoiceJson.Parse(json).Map(choice => (ModelChoice?)choice);

  /// <summary>Everything one append needs beyond the session (issue #338): the session this
  ///     launch SUPERSEDES and the presentation a model's own launch names.
  ///     <para>ONE VALUE RATHER THAN OPTIONAL PARAMETERS. The routes differ in which of these
  ///     they set, and a sibling sets the opposite of every other route on the supersede
  ///     question - which is a fact about the ROUTE, not independent switches a caller could
  ///     combine into a shape no route means.</para></summary>
  /// <param name="PredecessorId">The session this launch supersedes, or null when the caller
  ///     names none and the tab's first live cell is the one replaced.</param>
  /// <param name="Placement">Where the cell goes: appended beside the agents already there
  ///     with the predecessor's card retired, appended with nothing retired, or in place of the
  ///     predecessor's card.</param>
  /// <param name="Launch">The presentation a model's own launch names (issue #338).</param>
  /// <param name="Label">The caption the new cell shows, or null for the workspace name.
  ///     <para>SEPARATE FROM <paramref name="Launch"/> ON PURPOSE: a launch's presentation also
  ///     means 'this supersedes nothing', and a plan step's session supersedes the step before
  ///     it. Folding a caption into that member would silently stop the retirement.</para></param>
  private sealed record AppendOptions(AgentId? PredecessorId = null,
      CellPlacement Placement = CellPlacement.Supersede,
      AgentLaunchPresentation? Launch = null, string? Label = null);

  /// <summary>Where a launch puts the cell it starts.</summary>
  private enum CellPlacement
  {
    /// <summary>A new cell at the end of the grid, retiring nothing: a sibling, `/new`, a
    ///     resume, and the '+' control.</summary>
    Append,

    /// <summary>A new cell at the end of the grid, with the predecessor's card kept as a
    ///     finished record: a chain advance.</summary>
    Supersede,

    /// <summary>The new cell takes the predecessor's place and the predecessor's card leaves
    ///     the grid: a context handoff.</summary>
    Replace,
  }

  /// <summary>The cell this launch supersedes, or null when it supersedes nothing (issue
  ///     #338). A sibling retires no cell: it continues no session, so the caller keeps its
  ///     own card and transcript.
  ///     <para>EVERY OTHER ROUTE SUPERSEDES ONE: a chain advance names the step that just
  ///     completed, and a handoff names the session that asked. A caller that names none falls
  ///     back to the tab's first LIVE cell, skipping an already-retired card - its container is
  ///     gone, and retiring it again would report the wrong cell as the one this launch
  ///     replaced.</para></summary>
  /// <param name="tab">The tab the launch lands in.</param>
  /// <param name="options">The launch's own facts.</param>
  private static AgentCellViewModel? SupersededCell(AgentTabViewModel tab, AppendOptions options)
    => options.Placement is CellPlacement.Append
        ? null
        : NamedOrFirstLive(tab, options.PredecessorId);

  /// <summary>The cell named by <paramref name="predecessorId"/>, or the tab's first LIVE cell
  ///     when none is named. Extracted so the routing decision above reads as one question.
  ///     </summary>
  /// <param name="tab">The tab the launch lands in.</param>
  /// <param name="predecessorId">The session the launch supersedes, or null.</param>
  private static AgentCellViewModel NamedOrFirstLive(AgentTabViewModel tab, AgentId? predecessorId)
    => (predecessorId is { } previous ? tab.FindCell(previous) : null)
        ?? tab.Snapshot().FirstOrDefault(c => c.Container is not null)
        ?? tab.Snapshot()[0];
  /// <summary>Starts a new session in <paramref name="tab"/> as a NEW CELL (issue #332): the
  ///     successor is appended beside the agent it supersedes, that agent's card stays where it
  ///     is as a finished record, and — when <paramref name="prompt"/> is non-empty — the new
  ///     session's first turn fires.
  ///     <para>WHY APPEND AND NOT REPLACE, for EVERY route. A chain advance, a model's own
  ///     launch, and `/new` all start a SECOND agent in a workspace that already had one.
  ///     Replacing the cell overwrote the earlier agent's conversation with the new one's, so a
  ///     five-step chain rendered as one cell that morphed five times and four steps' work was
  ///     unreachable without the Sessions dialog. Appending keeps the record: a chain with N
  ///     steps leaves N cards in step order, each holding its own agent and transcript.</para>
  ///     <para>NOTHING HERE SELECTS OR SCROLLS (D2): a cell arrives at the end of the row. A
  ///     handoff that arrives mid-task is exactly the case where stealing the view would be
  ///     worst.</para>
  ///     <para>ORDER MATTERS: the new cell is attached and wired BEFORE the superseded session
  ///     is torn down. Teardown disposes a container and kills its host process, and a teardown
  ///     fault must never leave the tab with no live cell at all.</para>
  ///     <para>Must run on the UI thread.</para></summary>
  /// <param name="tab">The tab the new session lands in.</param>
  /// <param name="session">The session that was just created.</param>
  /// <param name="index">Where the tab sits in the strip, used only when the tab has vanished.</param>
  /// <param name="prompt">The new session's first turn; EMPTY means seed-only.</param>
  /// <param name="options">The launch's own facts: the role and chain placement a chain step
  ///     states, the session this launch supersedes, and the presentation a model's own launch
  ///     names. Null is an ordinary superseding launch with nothing named.</param>
  private async Task<StartedSession> AppendSessionAsync(AgentTabViewModel tab,
      AgentSession session, int index, string? prompt, AppendOptions? options = null)
  {
    // A tab that vanished while the container was building is not resurrected: the new
    // session is attached as its own tab so the work is not lost.
    if (!Tabs.Contains(tab))
    {
      AgentTabViewModel attached = await AttachSessionAsync(session, Math.Clamp(index, 0, Tabs.Count));
      return new StartedSession(attached, session.RootId);
    }

    // A START THAT OUTLIVED THE SHUTDOWN IS NOT APPENDED INTO A CLOSING SHELL (issue #368):
    // the shell has already walked its tabs and will not walk them again, so a cell added here
    // would hold a container nothing would ever dispose - a host process outliving the app.
    if (_shuttingDown)
    {
      await DisposeOrphanedSessionAsync(session).ConfigureAwait(true);
      return new StartedSession(tab, session.RootId);
    }

    AgentCellViewModel? retiredCell = SupersededCell(tab, options ??= new AppendOptions());
    WorkbenchViewModel workbench = tab.Workbench;
    // Self-referencing sink hook, the same pattern as the attach path: the view-model is
    // captured after construction so its own sink marshals its events onto the UI thread.
    AgentSessionViewModel? freshVmRef = null;
    AgentSessionViewModel freshVm = BuildSessionViewModel(session, workbench,
        () => freshVmRef ??
            throw new InvalidOperationException("session view-model not initialized"),
        id => freshVmRef!.Status.ModelId = id,
        () => tab);
    freshVmRef = freshVm;
    session.NoticeSink = message => Avalonia.Threading.Dispatcher.UIThread.Post(
        () => freshVmRef?.AddSystemNotice(message));
    session.DeliverPendingNotices();
    await RestorePinnedModelAsync(session, freshVm);
    await RestoreSessionPreferencesAsync(session, freshVm);
    // THE LAUNCH'S OWN MODEL IS APPLIED AFTER THE WORKSPACE RESTORES (issue #338): the restore
    // above overwrites the live preference, so a model named by the caller would be lost if it
    // were applied before it.
    ApplyLaunchChoice(session, freshVm, options.Launch);
    await freshVm.SeedUsageAsync().ConfigureAwait(true);
    freshVm.Transcript.Restore(session.Conversation.Messages);

    // THE NEW SESSION GETS ITS OWN CELL (issue #332), whichever route started it: a chain step,
    // a sibling launch, and `/new` all append, and the session that was there keeps its cell and
    // its transcript, so the grid accumulates the record of what ran instead of morphing one
    // cell through every agent the workspace has ever had. A CONTEXT HANDOFF IS THE ONE
    // EXCEPTION: its successor takes the place of the cell it ends.
    string? caption = options.Label ?? options.Launch?.Label;
    bool cardReplaced = options.Placement is CellPlacement.Replace && retiredCell is not null;
    PlaceCell(tab, retiredCell, cardReplaced, session, freshVm, caption);

    AttachTabWiring(session, tab, freshVm);

    await RetireSupersededAsync(tab, retiredCell, cardReplaced).ConfigureAwait(true);

    if (!string.IsNullOrWhiteSpace(prompt))
    {
      // Fire the first turn and DO NOT await it here: the caller (the slash command path,
      // or the host's session-request) must return so the UI keeps painting the stream. The
      // view-model owns the turn task and surfaces its own faults.
      _ = freshVm.SubmitAsync(prompt);
    }

    return new StartedSession(tab, session.RootId);
  }

  /// <summary>Puts the new session's cell in the grid: in place of the cell this launch
  ///     replaces, or appended at the end.
  ///     <para>THE HANDOFF IS THE ONE ROUTE THAT REPLACES A CARD (see
  ///     <see cref="AgentTabViewModel.ReplaceCell"/>); every other route appends beside the
  ///     agents already there.</para></summary>
  /// <param name="tab">The tab the cell lands in.</param>
  /// <param name="retiredCell">The cell this launch supersedes, or null when it supersedes none.
  ///     </param>
  /// <param name="replaces">Whether the predecessor's card leaves the grid.</param>
  /// <param name="session">The session this app owns and just started.</param>
  /// <param name="sessionVm">The view-model rendering that session.</param>
  /// <param name="caption">The caption the cell shows, or null for the workspace name.</param>
  private static void PlaceCell(AgentTabViewModel tab, AgentCellViewModel? retiredCell,
      bool replaces, AgentSession session, AgentSessionViewModel sessionVm, string? caption)
      => _ = replaces && retiredCell is not null
          ? tab.ReplaceCell(retiredCell, session, sessionVm, caption)
          : tab.AddCell(session, sessionVm, caption);

  /// <summary>Finishes the card of the session this launch supersedes (issue #332), or does
  ///     nothing when it supersedes none - a model's own sibling launch (issue #338).
  ///     <para>THE CARD IS FINISHED AND STOPS NAMING ITS CONTAINER (D7): it stays in the grid
  ///     as the record of what ran, and the tab resolves its own session through the cells, so
  ///     a card left holding a disposed provider would answer every later lookup with a dead
  ///     session.</para></summary>
  /// <param name="tab">The tab the launch landed in.</param>
  /// <param name="retiredCell">The cell being superseded, or null when nothing is.</param>
  /// <param name="cardReplaced">Whether the card already left the grid, which is the handoff's
  ///     placement: it is not marked finished because nothing renders it any more.</param>
  private async Task RetireSupersededAsync(AgentTabViewModel tab, AgentCellViewModel? retiredCell,
      bool cardReplaced = false)
  {
    if (retiredCell is not { Container: { } closing } cell)
    {
      return;
    }

    if (!cardReplaced)
    {
      tab.RetireCell(cell);
    }

    await CloseSupersededSessionAsync(cell.ViewModel, closing);
  }

  /// <summary>Closes one agent card, tearing its session down (the card's x).
  ///     <para>THE TEARDOWN IS THE POINT: the card is the window's only close control, so
  ///     removing it without stopping the agent would leave a host process running with no
  ///     surface to see or steer it. A host agent owns no container here, so it is only
  ///     detached from its poller.</para>
  ///     <para>THE LAST CARD IS ORDINARY: closing it leaves the window open on its empty pane,
  ///     with the '+' still there to start another.</para>
  ///     <para>Must run on the UI thread.</para></summary>
  /// <param name="cell">The card being closed.</param>
  public async Task CloseCellAsync(AgentCellViewModel cell)
  {
    ArgumentNullException.ThrowIfNull(cell);
    AgentTabViewModel? grid = Tabs.FirstOrDefault(t => t.FindCell(cell.RootId) is not null);
    if (grid is null)
    {
      return;
    }

    if (!cell.RunsInOwnHost)
    {
      // After the guard: a stale double-close must not detach a NEWER watchdog bound to the
      // same root id (a closed session becomes resumable, so the id can be live again).
      _sessionClosed?.Invoke(cell.RootId);
    }

    if (!grid.DismissCell(cell))
    {
      return;
    }

    if (cell.Container is not { } container)
    {
      return;
    }

    cell.RetireContainer();
    // Named decision (CA1031): teardown is best effort - a failing persistence write must not
    // keep a closed card on screen.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      await cell.ViewModel.ShutdownAsync().ConfigureAwait(true);
    }
    catch { /* teardown never throws */ }
#pragma warning restore CA1031
    // ONE DISPOSAL PER SESSION (issue #368): a start that outlived the shutdown disposes its
    // own container, and this walk reaches the same session through its card.
    _ = await container.TryDisposeContainerAsync().ConfigureAwait(true);
  }


  /// <summary>Adds a NEW agent cell to <paramref name="tab"/>'s grid (issue #307 D2): an agent
  ///     the user starts beside the ones already there.
  ///     <para>THE TAB'S OTHER ROUTES COME THROUGH <see cref="AppendSessionAsync"/> INSTEAD
  ///     (issue #332): a chain advance, a model's own launch, and `/new` all start a session
  ///     that supersedes one already in the tab, so each of those also retires the card it
  ///     replaced. This path supersedes nothing - the caller simply wants another agent - which
  ///     is why it takes no predecessor.</para>
  ///     <para>ITS CALLER IS THE WINDOW'S "+" CONTROL, through <see cref="AddAgentInWorkspaceAsync"/>:
  ///     one click, one new agent, in this window's workspace and provider, idle until the user
  ///     types.</para>
  ///     <para>Must run on the UI thread.</para></summary>
  public async Task<Result<AgentCellViewModel>> AddCellAsync(AgentTabViewModel tab, string? prompt)
  {
    ArgumentNullException.ThrowIfNull(tab);
    if (!Tabs.Contains(tab))
    {
      return Result.Failure<AgentCellViewModel>(new DomainError("TabClosed",
          "that tab is no longer open; no agent was added."));
    }

    // THE TAB'S OWN IDENTITY, not its live card's: a tab whose last card was closed still has
    // a workspace and a provider, and that is all a new agent needs. Reading them off the live
    // container made '+' throw on exactly that tab.
    string workspaceRoot = tab.WorkspaceRoot;
    string providerName = tab.ProviderName;
    // COUNTED AS A START (issue #368): the container this builds owns a host process before the
    // cell that will name it exists, so a shutdown begun meanwhile waits for it.
    BeginStart();
    try
    {
      Task<Result<AgentSession>> scheduled;
      using (ExecutionContext.SuppressFlow())
      {
        scheduled = Task.Run(() => _createSession(workspaceRoot, providerName));
      }

      Result<AgentSession> created;
      try
      {
        created = await scheduled;
      }
      // Named decision (CA1031): a failed launch is INFORMATION, not a crash - the same rule the
      // replace path follows, for the same reason (the UI dispatcher has no handler).
#pragma warning disable CA1031, S2486 // Do not catch general exception types
      catch (Exception ex)
#pragma warning restore CA1031, S2486
      {
        return Result.Failure<AgentCellViewModel>(new DomainError("SessionLaunchFailed",
            "the new agent could not be started: " + ex.Message));
      }

      if (!created.IsSuccess)
      {
        return Result.Failure<AgentCellViewModel>(created.Error);
      }

      AgentSession session = created.Value;
      // A CELL IS NOT ADDED TO A CLOSING SHELL (issue #368): the shutdown has already walked its
      // tabs, so a cell added here would hold a host nothing would ever dispose.
      if (_shuttingDown)
      {
        await DisposeOrphanedSessionAsync(session).ConfigureAwait(true);
        return Result.Failure<AgentCellViewModel>(new DomainError("ShellClosing",
            "the app is shutting down; no agent was added."));
      }

      WorkbenchViewModel workbench = tab.Workbench;
      AgentSessionViewModel? cellVmRef = null;
      AgentSessionViewModel cellVm = BuildSessionViewModel(session, workbench,
          () => cellVmRef ??
              throw new InvalidOperationException("session view-model not initialized"),
          id => cellVmRef!.Status.ModelId = id,
          () => tab);
      cellVmRef = cellVm;
      session.NoticeSink = message => Avalonia.Threading.Dispatcher.UIThread.Post(
          () => cellVmRef?.AddSystemNotice(message));
      session.DeliverPendingNotices();
      await RestorePinnedModelAsync(session, cellVm);
      await RestoreSessionPreferencesAsync(session, cellVm);
      await cellVm.SeedUsageAsync().ConfigureAwait(true);
      cellVm.Transcript.Restore(session.Conversation.Messages);

      AgentCellViewModel cell = tab.AddCell(session, cellVm);
      AttachTabWiring(session, tab, cellVm);

      if (!string.IsNullOrWhiteSpace(prompt))
      {
        _ = cellVm.SubmitAsync(prompt);
      }

      return Result.Success(cell);
    }
    finally
    {
      EndStart();
    }
  }

  /// <summary>Retires a replaced cell's session: completes it gracefully (so the Sessions
  ///     dialog can resume it) and disposes its container, which kills its host process.
  ///     The cell is already swapped, so the tab is never left without one. Best effort by
  ///     named decision — a teardown fault must never fail the session the user just started.
  ///     <para>Issue #307: this takes the retired session and view-model directly rather than
  ///     the whole tab, because the tab SURVIVES a cell swap - its rail and its sibling cells
  ///     are not part of the teardown.</para></summary>
  private async Task CloseSupersededSessionAsync(AgentSessionViewModel retiredVm, AgentSession retired)
  {
    _sessionClosed?.Invoke(retired.RootId);
#pragma warning disable CA1031 // Named decision: teardown is best effort, like CloseTabAsync.
    try
    {
      await retiredVm.ShutdownAsync();
    }
    catch
    {
      // Swallowed deliberately: see the named decision above.
    }
#pragma warning restore CA1031
#pragma warning disable CA1031 // Named decision: a disposed container must not fail the new session.
    try
    {
      _ = await retired.TryDisposeContainerAsync().ConfigureAwait(true);
    }
    catch
    {
      // Swallowed deliberately: see the named decision above.
    }
#pragma warning restore CA1031
  }

  /// <summary>Handles one host session-request (issue #234) for a tab: a chain launch or a
  ///     model's own launch asked for a session in this tab's workspace. The HOST IS
  ///     BLOCKED awaiting the answer, so the request is answered with the new session's id
  ///     as soon as the container exists — BEFORE its cell is appended, which waits for the
  ///     current turn to go idle (a session cannot be retired mid-turn).
  ///     <para>A CHAIN LAUNCH IS ANSWERED FIRST AND APPENDED LAST (issue #313): the
  ///     <c>chain.create</c> action asked for step 1's session, so the answer is the id the
  ///     chain must record, and the append waits for the creating turn to go idle exactly as
  ///     every other launch does. The creating session is NOT the chain's owner (D5) — its card is retired
  ///     like any other superseded launch, which is what makes 'plan, then stop' legitimate.
  ///     </para>
  ///     <para>REFUSALS ARE ANSWERED TOO: every failure path replies with its typed code,
  ///     because the unanswered alternative is a tool waiting out its own budget for an
  ///     answer that was never coming.</para>
  ///     <para>ONE LAUNCH PER TAB: a second request while one is pending is refused
  ///     (SessionRequestPending) — two launches racing for one tab would leave one session
  ///     orphaned in no tab at all, alive and unreachable.</para>
  ///     <para>Must run on the UI thread (the view-model marshals it there).</para></summary>
  /// <param name="tab">The tab the request was raised from.</param>
  /// <param name="request">The request as the host sent it.</param>
  /// <param name="requestingSessionId">The session whose turn raised the request, or null when
  ///     the caller cannot name it. A CHAIN LAUNCH USES IT TO RETIRE THE RIGHT CELL (issue #329):
  ///     the step that just completed is the requesting session, and the agent that started the
  ///     chain keeps its own cell.</param>
  public async Task HandleSessionRequestAsync(AgentTabViewModel tab, SessionRequestPayload request,
      AgentId? requestingSessionId = null)
  {
    ArgumentNullException.ThrowIfNull(tab);
    ArgumentNullException.ThrowIfNull(request);

    // THE REQUESTING SESSION'S CHANNEL, NOT THE TAB'S (issue #338): every cell has its own host,
    // and the one that asked is the one blocked on the answer.
    AgentSessionViewModel sessionVm = SessionViewModelOf(tab, requestingSessionId);
    IRootTurnChannel? channel = sessionVm.RootTurnChannel;
    if (channel is null)
    {
      // No wire, no answer: this session's host cannot be waiting (a headless/in-process
      // session has no channel at all), so the request is a wiring fault reported locally.
      sessionVm.AddSystemNotice("Error [SessionRequestUnroutable]: this session has no host channel; the new session was not started.");
      return;
    }

    // A STOP REQUEST names an agent to force-stop: it starts nothing, takes no placement, and
    // is answered whether or not the tab is still open.
    if (request.StopAgentId is not null)
    {
      AnswerStopRequest(channel, request);
      return;
    }

    if (!Tabs.Contains(tab))
    {
      Answer(channel, request, failure: new DomainError("TabClosed",
          "the tab that requested a new session is no longer open."));
      return;
    }

    // WHERE THE NEW SESSION GOES IS THE REQUEST'S OWN FACT: a sibling opens beside the caller,
    // a background agent opens no cell at all, and a replacement - the context handoff that
    // ends the requesting agent - takes its cell's place. A request naming no placement is a
    // chain launch, which continues the session that asked and keeps its card.
    // NEITHER A SIBLING NOR A BACKGROUND AGENT TAKES A TAB SLOT: neither retires a cell, so the
    // pending-replacement gate below - which exists to stop two REPLACEMENTS racing for one tab
    // slot - does not apply to them, and answering them here keeps a launch independent of
    // whatever else this tab happens to be doing.
    string? placement = EffectivePlacement(request.Placement,
        requestingSessionId is { } requester && IsBackgroundSession(tab, requester));
    switch (placement)
    {
      case SessionRequestPlacements.Sibling:
        await AnswerSiblingLaunchAsync(tab, request, requestingSessionId).ConfigureAwait(true);
        return;
      case SessionRequestPlacements.Background:
        await AnswerBackgroundLaunchAsync(tab, request, requestingSessionId).ConfigureAwait(true);
        return;
      case null or SessionRequestPlacements.Replace:
        break;
      default:
        Answer(channel, request, failure: new DomainError("SessionRequestUnknownPlacement",
            "this request named placement '" + placement + "', which this build does not know; no session was started."));
        return;
    }

    // A CHAIN LAUNCH IS NOT GATED BY ANOTHER CHAIN LAUNCH (D2): a group starts its members at the
    // same moment, so two of them arrive here concurrently and each is a separate cell with its
    // own session. What the guard still protects is the REPLACEMENT slot - a handoff or `/new`
    // that supersedes a cell - so it refuses only when one of those is already in flight.
    if (_pendingReplacements.ContainsKey(tab))
    {
      Answer(channel, request, failure: new DomainError("SessionRequestPending",
          "a previous new-session request for this tab is still being applied."));
      return;
    }

    Result<AgentSession> created;
    try
    {
      created = await CreateForSessionRequestAsync(tab);
    }
    // Named decision (CA1031): the requesting tool has a budget, not a stack — a launch
    // fault must be ANSWERED, never thrown into the event pump.
#pragma warning disable CA1031, S2486 // Do not catch general exception types
    catch (Exception ex)
#pragma warning restore CA1031, S2486
    {
      created = Result.Failure<AgentSession>(new DomainError("SessionLaunchFailed",
          "the new session could not be started: " + ex.Message));
    }

    if (!created.IsSuccess)
    {
      Answer(channel, request, failure: created.Error);
      return;
    }

    // THE SLOT IS TAKEN BEFORE THE ANSWER IS SENT: the requesting tool resumes as soon as it
    // receives that answer, so a request sent from the turn that follows would otherwise find
    // the slot still free, take it, and then wait for the turn it is itself holding open.
    _pendingReplacements[tab] = _pendingReplacements.GetValueOrDefault(tab) + 1;

    // ANSWER FIRST: the id is the thing the blocked tool is waiting for, and the tab swap
    // must not delay it.
    Answer(channel, request, sessionId: created.Value.RootId.ToString());

    // The swap waits for the CURRENT turn to go idle. A handoff request is emitted BEFORE
    // the host settles its turn, so swapping now would dispose the container the running
    // turn is still writing through.
    await WaitForIdleAndReplaceAsync(tab, created.Value, request, requestingSessionId,
        replaces: placement == SessionRequestPlacements.Replace).ConfigureAwait(true);
  }

  /// <summary>Answers a model's own launch (issue #338): starts a SIBLING agent and appends
  ///     its cell, retiring nothing.
  ///     <para>IT WAITS FOR NOTHING. A launch is emitted from INSIDE the caller's turn - the
  ///     model called agent.launch from an exec script - so waiting for that turn to go idle
  ///     would deadlock the request it is answering: the turn cannot finish until the launch
  ///     returns, and the launch would not return until the turn finished. This is why a
  ///     sibling is a different path from a replacement, which legitimately waits because it
  ///     is about to dispose the container the turn is writing through. A sibling disposes
  ///     nothing, so there is nothing to wait for.</para>
  ///     <para>IT RETIRES NOTHING AND NAMES NO PREDECESSOR. The caller keeps its cell, its
  ///     transcript, and its provider; the new session arrives beside it. Nothing in this path
  ///     records a relationship at all, which is what makes the row it creates indistinguishable
  ///     from one the user opened by hand.</para>
  ///     <para>THE NEW SESSION LANDS IN THE CALLER'S WORKSPACE, taken from the request: the
  ///     tab answers requests for ITS workspace, and a launch that named another one is
  ///     refused rather than placed by guessing.</para>
  ///     <para>Must run on the UI thread.</para></summary>
  /// <param name="tab">The tab the request was raised from.</param>
  /// <param name="request">The launch, as the host sent it.</param>
  /// <param name="requestingSessionId">The session whose turn raised the launch, or null when
  ///     the caller cannot name it. It decides WHICH HOST RECEIVES THE ANSWER: a tab with two
  ///     cells has two hosts, and the one that asked is the one waiting.</param>
  private async Task AnswerSiblingLaunchAsync(AgentTabViewModel tab, SessionRequestPayload request,
      AgentId? requestingSessionId)
  {
    ArgumentNullException.ThrowIfNull(tab);
    ArgumentNullException.ThrowIfNull(request);
    AgentSessionViewModel requestingVm = SessionViewModelOf(tab, requestingSessionId);
    IRootTurnChannel? channel = requestingVm.RootTurnChannel;
    if (channel is null)
    {
      requestingVm.AddSystemNotice("Error [SessionRequestUnroutable]: this session has no host channel; no agent was started.");
      return;
    }

    // A LAUNCH INTO A CLOSING SHELL STARTS NOTHING (issue #368): the shutdown has already walked
    // its tabs, so a session started here would hold a host nothing would ever dispose. The
    // caller is a blocked tool, so it is ANSWERED rather than left waiting.
    if (_shuttingDown)
    {
      Answer(channel, request, failure: new DomainError("ShellClosing",
          "the app is shutting down; no agent was started."));
      return;
    }

    // THE WORKSPACE IS CHECKED BEFORE ANYTHING IS CREATED. A request naming a workspace this
    // tab does not own cannot be placed here without guessing, and a guessed placement is a
    // cell in the wrong workspace - which reads as a launch that went somewhere else.
    if (request.WorkspaceId is not { Length: > 0 } workspace
        || !tab.OwnsWorkspace(workspace))
    {
      Answer(channel, request, failure: new DomainError("SessionRequestWrongWorkspace",
          "this launch named workspace '" + request.WorkspaceId
          + "', which the tab that received it does not own; no agent was started."));
      return;
    }

    Result<ModelChoice?> parsedChoice = ParseChoice(request.Choice);
    if (!parsedChoice.IsSuccess)
    {
      Answer(channel, request, failure: parsedChoice.Error);
      return;
    }

    Result<AgentSession> created;
    try
    {
      created = await CreateSiblingAsync(tab, request).ConfigureAwait(true);
    }
    // Named decision (CA1031): the caller is a tool with a budget, not a stack - a launch
    // fault must be ANSWERED, never thrown into the event pump.
#pragma warning disable CA1031, S2486 // Do not catch general exception types
    catch (Exception ex)
#pragma warning restore CA1031, S2486
    {
      created = Result.Failure<AgentSession>(new DomainError("SessionLaunchFailed",
          "the new agent could not be started: " + ex.Message));
    }

    if (!created.IsSuccess)
    {
      Answer(channel, request, failure: created.Error);
      return;
    }

    // ANSWER BEFORE APPENDING: the id is what the blocked tool is waiting for, and the cell
    // must not delay it. The answer is already correct - the container exists and its root row
    // is persisted - so a later append fault cannot invalidate it.
    Answer(channel, request, sessionId: created.Value.RootId.ToString());

    try
    {
      _ = await AppendSessionAsync(tab, created.Value, Tabs.IndexOf(tab), request.Prompt,
          new AppendOptions(Placement: CellPlacement.Append,
              Launch: new AgentLaunchPresentation(request.Label, parsedChoice.Value)))
          .ConfigureAwait(true);
    }
    // Named decision (CA1031): the launch is already answered, so a presentation fault must
    // surface as a notice - there is no tool left to report to.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
#pragma warning restore CA1031
    {
      requestingVm.AddSystemNotice(
          "Error [SessionStartFailed]: the launched agent could not be opened in this tab: " + ex.Message);
      await DisposeOrphanedSessionAsync(created.Value).ConfigureAwait(true);
    }
  }

  /// <summary>Answers a launch that runs in the BACKGROUND: a session of its own with no cell,
  ///     registered on the tab as detached, whose spend rolls into the requesting agent's
  ///     statusline.
  ///     <para>IT WAITS FOR NOTHING, like a sibling: the launch is emitted from inside the
  ///     caller's turn, and a background agent takes no cell, so nothing is disposed and no
  ///     turn has to go idle first.</para>
  ///     <para>THE NEW SESSION IS RELEASED WHEN ITS TURN SETTLES: a background agent is one
  ///     turn's work, and a host process kept open per question is a cost the machine pays for
  ///     every question asked. Its record stays in the store, so agent.status and agent.result
  ///     keep answering for it.</para>
  ///     <para>Must run on the UI thread.</para></summary>
  /// <param name="tab">The tab the request was raised from.</param>
  /// <param name="request">The launch, as the host sent it.</param>
  /// <param name="requestingSessionId">The session whose turn raised the launch, or null when
  ///     the caller cannot name it. It decides which host receives the answer AND which cell's
  ///     statusline the new agent's spend rolls into.</param>
  private async Task AnswerBackgroundLaunchAsync(AgentTabViewModel tab, SessionRequestPayload request,
      AgentId? requestingSessionId)
  {
    ArgumentNullException.ThrowIfNull(tab);
    ArgumentNullException.ThrowIfNull(request);
    AgentSessionViewModel requestingVm = SessionViewModelOf(tab, requestingSessionId);
    IRootTurnChannel? channel = requestingVm.RootTurnChannel;
    if (channel is null)
    {
      requestingVm.AddSystemNotice("Error [SessionRequestUnroutable]: this session has no host channel; no agent was started.");
      return;
    }

    if (_shuttingDown)
    {
      Answer(channel, request, failure: new DomainError("ShellClosing",
          "the app is shutting down; no agent was started."));
      return;
    }

    // THE WORKSPACE IS CHECKED BEFORE ANYTHING IS CREATED, for the reason the sibling path
    // states: a background agent placed by guessing lands in a workspace the caller is not
    // working in.
    if (request.WorkspaceId is not { Length: > 0 } workspace || !tab.OwnsWorkspace(workspace))
    {
      Answer(channel, request, failure: new DomainError("SessionRequestWrongWorkspace",
          "this launch named workspace '" + request.WorkspaceId
          + "', which the tab that received it does not own; no agent was started."));
      return;
    }

    Result<ModelChoice?> parsedChoice = ParseChoice(request.Choice);
    if (!parsedChoice.IsSuccess)
    {
      Answer(channel, request, failure: parsedChoice.Error);
      return;
    }

    Result<AgentSession> created;
    try
    {
      created = await CreateSiblingAsync(tab, request).ConfigureAwait(true);
    }
    // Named decision (CA1031): the caller is a tool with a budget, not a stack - a launch
    // fault must be ANSWERED, never thrown into the event pump.
#pragma warning disable CA1031, S2486 // Do not catch general exception types
    catch (Exception ex)
#pragma warning restore CA1031, S2486
    {
      created = Result.Failure<AgentSession>(new DomainError("SessionLaunchFailed",
          "the background agent could not be started: " + ex.Message));
    }

    if (!created.IsSuccess)
    {
      Answer(channel, request, failure: created.Error);
      return;
    }

    // ANSWER BEFORE STARTING: the id is what the blocked tool is waiting for, and the container
    // exists and its root row is persisted, so a later fault cannot invalidate the answer.
    Answer(channel, request, sessionId: created.Value.RootId.ToString());

    try
    {
      await StartBackgroundAgentAsync(tab, created.Value, request, requestingVm, parsedChoice.Value)
          .ConfigureAwait(true);
    }
    // Named decision (CA1031): the launch is already answered, so a start fault must surface as
    // a notice - there is no tool left to report to.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
#pragma warning restore CA1031
    {
      requestingVm.AddSystemNotice(
          "Error [SessionStartFailed]: the background agent could not be started: " + ex.Message);
      await DisposeOrphanedSessionAsync(created.Value).ConfigureAwait(true);
    }
  }

  /// <summary>Wires one background session: its view-model, its spend rollup into the
  ///     requesting agent's statusline, its persisted rollup link, its registration on the tab
  ///     and its first turn.</summary>
  /// <param name="tab">The tab the session belongs to.</param>
  /// <param name="session">The session just built.</param>
  /// <param name="request">The launch, whose prompt becomes the first turn.</param>
  /// <param name="requestingVm">The requesting agent's view-model: the cell whose statusline
  ///     the new agent's spend rolls into.</param>
  /// <param name="choice">The model choice the launch named, or null to inherit.</param>
  private async Task StartBackgroundAgentAsync(AgentTabViewModel tab, AgentSession session,
      SessionRequestPayload request, AgentSessionViewModel requestingVm, ModelChoice? choice)
  {
    WorkbenchViewModel workbench = tab.Workbench;
    AgentSessionViewModel? cellVmRef = null;
    AgentSessionViewModel cellVm = BuildSessionViewModel(session, workbench,
        () => cellVmRef ??
            throw new InvalidOperationException("session view-model not initialized"),
        id => cellVmRef!.Status.ModelId = id,
        () => tab,
        // A BACKGROUND AGENT'S OWN REQUESTS REACH THE SHELL TOO: its launches run in the
        // background (a background agent has no cell to sit beside), and its stop requests
        // reach any agent this window shows.
        payload => HandleSessionRequestAsync(tab, payload, session.RootId));
    cellVmRef = cellVm;
    session.NoticeSink = message => _uiMarshal(() => cellVmRef?.AddSystemNotice(message));
    session.DeliverPendingNotices();
    await RestorePinnedModelAsync(session, cellVm).ConfigureAwait(true);
    await RestoreSessionPreferencesAsync(session, cellVm).ConfigureAwait(true);
    ApplyLaunchChoice(session, cellVm, new AgentLaunchPresentation(request.Label, choice));
    await cellVm.SeedUsageAsync().ConfigureAwait(true);
    cellVm.Transcript.Restore(session.Conversation.Messages);

    // THE SPEND ROLLS UP, LIVE: every call this agent records lands in the requesting agent's
    // statusline, and a background agent's own background agents reach it the same way - the
    // rollup raises the same event it listens to, so the chain carries each row up once.
    cellVm.Status.UsageRecorded += requestingVm.Status.AddBackgroundUsage;
    requestingVm.Status.NoteBackgroundAgent();
    await RecordBackgroundLinkAsync(session, requestingVm, session.RootId).ConfigureAwait(true);

    // REGISTERED BEFORE THE TURN FIRES, so a settlement that arrives at once always resolves
    // the view-model.
    tab.AttachDetachedSession(session, cellVm, request.Label);
    _sessionOpened?.Invoke(session);
    _ = cellVm.SubmitAsync(request.Prompt);
    _ = ReleaseBackgroundAgentAsync(tab, session, cellVm);
  }

  /// <summary>Records the link that makes a background agent's spend roll into the requesting
  ///     session's statusline after a reopen, so the number a user sees does not drop when the
  ///     requesting session is closed and opened again.
  ///     <para>BEST EFFORT: a container wired no link store (a headless stub) simply records
  ///     nothing, and the live rollup still applies for as long as the requesting cell is
  ///     open.</para></summary>
  /// <param name="session">The background session, whose container owns the store.</param>
  /// <param name="requestingVm">The requesting agent's view-model, whose session is the link's
  ///     parent.</param>
  /// <param name="agentSessionId">The background agent's session id.</param>
  private static async Task RecordBackgroundLinkAsync(AgentSession session,
      AgentSessionViewModel requestingVm, AgentId agentSessionId)
  {
    if (session.Services.GetService<IBackgroundAgentLinks>() is not { } links)
    {
      return;
    }

#pragma warning disable CA1031 // Named decision: a rollup link must never fail the launch.
    try
    {
      _ = await links.RecordAsync(requestingVm.SessionId.ToString(), agentSessionId.ToString())
          .ConfigureAwait(true);
    }
    catch
    {
      // Swallowed deliberately: see the named decision above.
    }
#pragma warning restore CA1031
  }

  /// <summary>Releases one background agent when its turn settles: the tab forgets it and its
  ///     container is disposed, which kills its host process. Best effort - a faulted turn is
  ///     already surfaced in the transcript, and the release must still happen.</summary>
  /// <param name="tab">The tab the session was registered on.</param>
  /// <param name="session">The session to release.</param>
  /// <param name="viewModel">Its view-model, whose turn is awaited.</param>
  private static async Task ReleaseBackgroundAgentAsync(AgentTabViewModel tab, AgentSession session,
      AgentSessionViewModel viewModel)
  {
#pragma warning disable CA1031 // Named decision: a faulted turn must not skip the release.
    try
    {
      await viewModel.WaitForTurnAsync().ConfigureAwait(true);
    }
    catch
    {
      // Swallowed deliberately: see the named decision above.
    }
#pragma warning restore CA1031
    // A SESSION THE USER OPENED IN A CELL IS NO LONGER THE BACKGROUND'S: removing it from
    // the detached registry is what tells this release the cell now owns it, so the container
    // is left alone.
    if (tab.DetachDetachedSession(session.RootId))
    {
      await DisposeOrphanedSessionAsync(session).ConfigureAwait(true);
    }
  }

  /// <summary>The placement a request actually lands with: a background agent has no cell to
  ///     sit beside or to replace, so every launch it raises runs in the background too, linked
  ///     to the same visible parent.</summary>
  /// <param name="placement">The placement the request named, or null for a chain launch.</param>
  /// <param name="requesterIsBackground">Whether the requesting session runs without a cell.
  ///     </param>
  private static string? EffectivePlacement(string? placement, bool requesterIsBackground)
      => requesterIsBackground && placement is not null
          ? SessionRequestPlacements.Background
          : placement;

  /// <summary>Whether a session runs in this tab without a cell (a background agent).</summary>
  /// <param name="tab">The tab to resolve the session in.</param>
  /// <param name="sessionId">The session to resolve.</param>
  private static bool IsBackgroundSession(AgentTabViewModel tab, AgentId sessionId)
      => tab.FindCell(sessionId) is null && tab.FindDetachedViewModel(sessionId) is not null;

  /// <summary>Creates the session a model's launch asked for (issue #338): plain, in this
  ///     tab's workspace and provider.
  ///     <para>NO SEED AND NO CONTRACT. A sibling continues no conversation and executes no
  ///     chain step, so the prompt IS its whole instruction - which is what makes it an agent
  ///     the model started rather than one it handed work to.</para>
  ///     <para>Runs off the UI thread through the same suppressed-context schedule every other
  ///     container build uses.</para></summary>
  /// <param name="tab">The tab whose workspace and provider the new session joins.</param>
  /// <param name="request">The launch, whose prompt becomes the new agent's first turn.</param>
  private async Task<Result<AgentSession>> CreateSiblingAsync(AgentTabViewModel tab,
      SessionRequestPayload request)
  {
    ArgumentNullException.ThrowIfNull(tab);
    ArgumentNullException.ThrowIfNull(request);
    string workspaceRoot = tab.WorkspaceRoot;
    string providerName = tab.ProviderName;
    Task<Result<AgentSession>> scheduled;
    // COUNTED FOR THE BUILD ONLY (issue #368): this path hands the session back to its caller,
    // which appends it under its own claim, so the count here covers the container build and
    // nothing more. A shutdown waits for the build, and the caller's claim covers the rest.
    BeginStart();
    try
    {
      using (ExecutionContext.SuppressFlow())
      {
        scheduled = Task.Run(() => _createSession(workspaceRoot, providerName));
      }

      return await scheduled.ConfigureAwait(true);
    }
    finally
    {
      EndStart();
    }
  }
  /// <summary>The tab's session-request creation. Runs off the UI thread through the same
  ///     suppressed-context schedule every other container build uses.</summary>
  private async Task<Result<AgentSession>> CreateForSessionRequestAsync(AgentTabViewModel tab)
  {
    // THE TAB'S WORKSPACE, NOT ITS LIVE CELL'S CHECKOUT: the tab records the workspace it was
    // opened on, which is the fact a launch into it needs.
    string workspaceRoot = tab.WorkspaceRoot;
    string providerName = tab.ProviderName;
    Task<Result<AgentSession>> scheduled;
    using (ExecutionContext.SuppressFlow())
    {
      scheduled = Task.Run(() => _createSession(workspaceRoot, providerName));
    }

    return await scheduled;
  }

  /// <summary>Awaits the requesting tab's turn going idle, then swaps. The wait is the
  ///     window between the answer and the replacement: the host emitted the request from
  ///     INSIDE its turn, so the turn is still running here. The tab is re-checked after the
  ///     wait — it may have been closed, and a pending replacement for a gone tab must not
  ///     resurrect it.</summary>
  private async Task WaitForIdleAndReplaceAsync(AgentTabViewModel tab, AgentSession session,
      SessionRequestPayload request, AgentId? requestingSessionId, bool replaces)
  {
    // THE REQUESTING SESSION'S OWN CELL (issue #329): the turn that emitted the request is the
    // one that must finish, and it is not the tab's primary once a chain step has its own cell.
    // A handoff names no requesting session, and the primary is then the right answer.
    AgentSessionViewModel requestingVm = SessionViewModelOf(tab, requestingSessionId);
    try
    {
      await requestingVm.WaitForTurnAsync().ConfigureAwait(true);
    }
    // Named decision (CA1031): a faulted turn is already surfaced in the transcript; the
    // replacement it requested must still land, or the session the host was told to
    // continue in would exist with no tab at all.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception)
    {
      // Swallowed deliberately: see the named decision above.
    }
#pragma warning restore CA1031

    int index = Tabs.IndexOf(tab);
    if (index < 0)
    {
      // The tab closed while the turn finished: the session it asked for has no home.
      // Disposed, not leaked — it has no tab, no host watcher, and nothing that would
      // ever reach it.
      await DisposeOrphanedSessionAsync(session).ConfigureAwait(true);
      return;
    }

    try
    {
      // THE SESSION THAT ASKED IS THE ONE THIS SUPERSEDES (issue #332), on both routes: it is
      // the agent whose turn emitted the request, so it is the agent whose card becomes the
      // finished record this launch continues from. A caller that cannot name it falls back to
      // the tab's first live cell inside the append.
      _ = await AppendSessionAsync(tab, session, index, request.Prompt,
          new AppendOptions(PredecessorId: requestingSessionId,
              Placement: replaces ? CellPlacement.Replace : CellPlacement.Supersede))
          .ConfigureAwait(true);
    }
    // Named decision (CA1031): a failed replacement surfaces as a notice — the turn is
    // already over and there is no tool left to report to.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
#pragma warning restore CA1031
    {
      requestingVm.AddSystemNotice($"Error [SessionStartFailed]: the new session could not be opened in this tab: {ex.Message}");
      await DisposeOrphanedSessionAsync(session).ConfigureAwait(true);
    }
    finally
    {
      // THE COUNT IS RELEASED, NOT THE TAB: a group's second member is still in flight while the
      // first lands, so dropping the entry here would let a third launch through the guard.
      if (_pendingReplacements.GetValueOrDefault(tab) is var pending and > 1)
      {
        _pendingReplacements[tab] = pending - 1;
      }
      else
      {
        _ = _pendingReplacements.Remove(tab);
      }
    }
  }

  /// <summary>Disposes a session that will never reach a tab (its requesting tab closed, or
  ///     its replacement failed). Best effort: it owns a host process, so a leaked one
  ///     outlives the app.</summary>
  private static async Task DisposeOrphanedSessionAsync(AgentSession session)
  {
#pragma warning disable CA1031 // Named decision: an orphan's teardown must not fault the caller.
    try
    {
      _ = await session.TryDisposeContainerAsync().ConfigureAwait(true);
    }
    catch
    {
      // Swallowed deliberately: see the named decision above.
    }
#pragma warning restore CA1031
  }

  /// <summary>Sends one session-request's answer (issue #234): exactly one of a session id
  ///     or a typed failure. Every path funnels here so no request can be left unanswered.</summary>
  private static void Answer(IRootTurnChannel channel, SessionRequestPayload request,
      string? sessionId = null, DomainError? failure = null)
      => channel.SendSessionResponse(request.RequestId, sessionId, failure?.Code, failure?.Message);

  /// <summary>Wires a created (fresh or resumed) session into a new tab: session
  ///     view-model with the self-referencing stream sink, per-workspace model/effort
  ///     restore BEFORE the tab can take a turn, persisted-transcript replay (a no-op
  ///     for a fresh session — its conversation is empty), and
  ///     tab attach. Must run on the UI thread.</summary>
  /// <summary>Maps one trigger's options for the reference popup, matched by name. The two
  ///     triggers are DISJOINT lists: <c>/</c> yields the registered session commands and
  ///     nothing else, while <c>@</c> yields the catalog's skills and the workspace's files.
  ///     The composite catalog's ListAsync is async while the popup's source seam is sync, so
  ///     this resolves synchronously — the documented sync-over-async seam constraint (the
  ///     SkillsListingPromptProvider Build() precedent). A catalog failure yields the files
  ///     alone.</summary>
  /// <summary>The session's read-only path resolver, or null when its container wired none. It
  ///     is what the READ TOOLS resolve against, so a reference the tools could open must not be
  ///     refused by the composer: the two resolve through the same roots and the same grants.
  ///     </summary>
  private static TrustedDirectoryPathResolver? ReadOnlyResolverOf(AgentSession session)
      => session.Services.GetService<IPathResolver>() is { } inner
          ? new TrustedDirectoryPathResolver(inner,
              session.Services.GetService<ResolvedTrustedDirectories>()?.WithStoredImages().List,
              enforceWritePolicy: false,
              session.Services.GetService<SessionPathGrants>()).AsReadOnlyResolver()
          : null;

  private static List<ReferenceOption> ReferenceOptionsOf(AgentSession session, WorkspaceFileIndex? files,
      ReferenceTrigger trigger, string query)
  {
    ArgumentNullException.ThrowIfNull(query);
    // The two trigger lists are DISJOINT. A '/' token is a closed command registry and offers
    // nothing else, so an '@' reference can never resolve to a command and '/new' never appears
    // in the file and skill search.
    if (trigger == ReferenceTrigger.Command)
    {
      return
      [
          .. SessionCommandRegistry.All
              .Where(command => command.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
              .Select(command => new ReferenceOption(
                  command.Name, command.Description, ReferenceKind.Command, "/" + command.Name)),
      ];
    }

    List<ReferenceOption> options = [];
    ISkillCatalog catalog = session.Services.GetRequiredService<ISkillCatalog>();
    Result<IReadOnlyList<SkillDefinition>> listed = catalog.ListAsync().GetAwaiter().GetResult();
    if (listed.IsSuccess)
    {
      options.AddRange(listed.Value
          .Where(s => s.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
          .Select(s => new ReferenceOption(s.Name, s.Description, ReferenceKind.Skill, "@" + s.Name)));
    }

    // A WORKFLOW IS A SCRIPT A READER MAY NAME, and the row says which directory it came from:
    // two scripts of one name - one global, one in this workspace - are two rows, and the
    // workspace one wins on a start.
    if (session.Services.GetService<WorkflowScriptLocator>() is { } scripts)
    {
      Result<WorkflowScriptCatalog> scriptCatalog = scripts.ListAsync().GetAwaiter().GetResult();
      if (scriptCatalog.IsSuccess)
      {
        options.AddRange(scriptCatalog.Value.Scripts
            .Where(script => script.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(script => new ReferenceOption(script.Name,
                string.Create(CultureInfo.InvariantCulture,
                    $"workflow \u00B7 {(script.Scope == WorkflowDirectoryScope.Global ? "global" : "workspace")} \u00B7 {script.RunState}"),
                ReferenceKind.Workflow, script.Path)));
      }
    }

    if (files is not null)
    {
      // The query reaches the index so its 50-row cap applies to the MATCHES: an empty query
      // here would let the workspace's shortest paths fill every row before filtering.
      options.AddRange(files.Search(query));
    }

    return options;
  }

  /// <summary>Attaches a session as a tab at the END of the strip (the open/resume path).</summary>
  private Task<AgentTabViewModel> AttachSessionAsync(AgentSession session)
      => AttachSessionAsync(session, Tabs.Count);

  /// <summary>The indexed attach (issue #234): a session whose tab has vanished is attached
  ///     where that tab stood, so the strip does not reshuffle under the user. An index outside
  ///     the collection is clamped — a tab that vanished while a container was building must not
  ///     fault the attach.</summary>
  private async Task<AgentTabViewModel> AttachSessionAsync(AgentSession session, int index)
  {    // Self-referencing sink hook, the same pattern as the pre-tab window wiring:
    // the VM is captured after construction so its own sink marshals its events
    // onto the UI thread. An injected shell-level sink (tests) takes precedence.
    AgentSessionViewModel? sessionVmRef = null;
    // Out-of-band supervisory notices (host health, orphan repair) marshal onto the UI
    // thread — transcript mutation is UI-thread-only — and land as regular notices.
    session.NoticeSink = message => Avalonia.Threading.Dispatcher.UIThread.Post(
        () => sessionVmRef?.AddSystemNotice(message));
    AgentTabViewModel? attachedTab = null;
    // Issue #307 D6: the rail is the TAB's, so the shell builds ONE per tab and hands it to
    // every session view-model in it. A cell swap (a chain advance, /new) then rebuilds the
    // session without rebuilding a pane the user is reading.
    WorkbenchViewModel workbench = BuildTabWorkbench(session);
    AgentSessionViewModel sessionVm = BuildSessionViewModel(session, workbench,
        () => sessionVmRef ??
            throw new InvalidOperationException("session view-model not initialized"),
        id => sessionVmRef!.Status.ModelId = id,
        () => attachedTab);
    sessionVmRef = sessionVm;
    // Notices from construction (issue #317 D5/D6): a workspace that moved or was copied is
    // discovered before any sink existed. Deliver them now that one does - the user must learn
    // why their chains are where they are, and a notice nobody delivered is a notice nobody saw.
    session.DeliverPendingNotices();

    await RestorePinnedModelAsync(session, sessionVm);
    await RestoreSessionPreferencesAsync(session, sessionVm);
    // The cost seed runs before any turn can run in this tab (issue #24).
    await sessionVm.SeedUsageAsync().ConfigureAwait(true);

    // Resume replay: the persisted transcript (already hydrated into the session's
    // conversation) renders into the transcript view. A fresh session replays nothing.
    sessionVm.Transcript.Restore(session.Conversation.Messages);

    AgentTabViewModel tab = new(session, sessionVm, workbench, GridTitle(session.WorkspaceRoot));
    // Publish the tab to the view-model's new-session seams (issue #234): both resolve it
    // lazily because the tab is constructed FROM this view-model.
    attachedTab = tab;
    AttachTabWiring(session, tab, sessionVm);
    Tabs.Insert(Math.Clamp(index, 0, Tabs.Count), tab);
    _sessionOpened?.Invoke(session);
    SelectedTab = tab;

    return tab;
  }

  /// <summary>The grid's name: the window's workspace folder. The grid is the window's one
  ///     grid, so nothing else in the window could share the name.</summary>
  /// <param name="workspaceRoot">The workspace the window is bound to.</param>
  private static string GridTitle(string workspaceRoot)
  {
    string name = Path.GetFileName(
        workspaceRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    return name.Length > 0 ? name : workspaceRoot;
  }

  /// <summary>Builds ONE workbench rail over the workspace's own services, whichever tab shows
  ///     it. The rail is workspace-scoped - plans, git, PRs, and the database are the
  ///     workspace's, not any one agent's - so no agent's container is load-bearing in a pane
  ///     that outlives it.
  ///     <para>Every view renders its own unavailable state when its seam is null, so a host
  ///     without one of these services gets a working rail rather than a blank pane.</para></summary>
  /// <param name="services">The workspace's container, or null when none is wired.</param>
  /// <param name="workspaceRoot">The workspace the views are rooted at.</param>
  private WorkbenchViewModel BuildRail(IServiceProvider? services, string workspaceRoot) => new(
      new WorkflowsViewViewModel(
          services?.GetService<IWorkflowStore>(),
          services?.GetService<IChangeSignal>(),
          _uiMarshal,
          events: services?.GetService<IAgentEvents>(),
          scripts: services?.GetService<WorkflowScriptLocator>(),
          liveness: RailLiveness()),
      // The git view watches the WORKSPACE ROOT (never .git): working-tree edits are the thing
      // it exists to show, and they never touch .git.
      new GitViewViewModel(
          workspaceRoot,
          services?.GetService<IGitRepositoryAccess>(),
          _uiMarshal,
          path => OpenFileAsync(path)),
      BuildFilesView(services, workspaceRoot),
      BuildWorkspaceLedgerView(services),
      // The workspace's own UI, or null when the host wired none: the tab shows its
      // placeholder page either way.
      WorkspaceUi,
      // The app's own database: read-only, over the same seam the db_query tool uses.
      new DatabaseViewViewModel(
          services?.GetService<ISelfDatabaseAccess>(),
          _uiMarshal));

  /// <summary>Builds the bound workspace's own services from the current settings, or null when
  ///     the shell is unbound or the host wired no workspace composition.</summary>
  /// <param name="settings">The settings the vendor catalogs are wired from.</param>
  private WorkspaceServices? BuildWorkspaceServices(AgentSettings? settings) =>
      WorkspaceRoot is null || _workspaceServicesFactory is null
          ? null
          : _workspaceServicesFactory(settings);

  /// <summary>The workspace's views over the workspace's own services: what the window shows
  ///     before any agent exists. Every view renders its own unavailable state when its seam is
  ///     missing, so a host without a workspace composition still gets a working strip.</summary>
  private WorkbenchViewModel? BuildWorkspaceWorkbench() =>
      WorkspaceRoot is null ? null : BuildRail(_workspaceServices?.Provider, WorkspaceRoot);

  /// <summary>The Files view over a workspace's own services: the tree, the search, and the
  ///     file viewers. Every seam is optional, so a host missing one renders that part's
  ///     unavailable state rather than a blank pane.</summary>
  /// <param name="services">The workspace's container, or null when none is wired.</param>
  /// <param name="workspaceRoot">The workspace the view is bound to.</param>
  private FilesViewViewModel BuildFilesView(IServiceProvider? services, string workspaceRoot) =>
      new(
          workspaceRoot,
          new FileViewerViewModel(
              workspaceRoot,
              services?.GetService<IFileSystemAccess>(),
              services?.GetService<IDocxAccess>(),
              services?.GetService<IPdfAccess>(),
              services?.GetService<IPptxAccess>(),
              _uiMarshal),
          services?.GetService<IFileSearchAccess>(),
          services?.GetService<IContentSearchAccess>(),
          _uiMarshal,
          new ShellLaunch(),
          text => ClipboardWriter?.Invoke(text) ?? Task.CompletedTask);

  /// <summary>The ledger view over the workspace's own services.</summary>
  /// <param name="services">The workspace's container, or null when none is wired.</param>
  private LedgerViewViewModel BuildWorkspaceLedgerView(IServiceProvider? services)
  {
    LedgerViewViewModel view = new(
        services?.GetService<IExperimentLedgerAccess>(),
        services?.GetService<IChangeSignal>(),
        _uiMarshal,
        events: services?.GetService<IAgentEvents>());
    view.Start();
    return view;
  }

  /// <summary>Points one tab's workspace-scoped seams at the workspace's current services: its
  ///     rail, the statusline's branch watcher, and the feed that forwards its sessions' facts
  ///     onto the workspace's own stream.</summary>
  /// <param name="tab">The tab to re-seat.</param>
  private void RebuildTabSeams(AgentTabViewModel tab)
  {
    tab.RebuildWorkbench(() => BuildRail(_workspaceServices?.Provider, tab.WorkspaceRoot));
    tab.AttachBranchWatcher(_workspaceServices?.Provider.GetService<IGitRepositoryAccess>());
    foreach (AgentCellViewModel cell in tab.Snapshot())
    {
      if (cell.Container is { } session)
      {
        AttachWorkspaceFacts(session, tab);
      }
    }
  }

  /// <summary>Puts the window's own workbench on the view a closed tab was showing, so
  ///     closing the last agent leaves the reader where they were rather than on the agents.
  ///     </summary>
  /// <param name="view">The view the closed tab had selected.</param>
  private void RestoreWorkspaceView(WorkspaceView view) => _workspaceWorkbench?.Select(view);

  /// <summary>Rebuilds the window's own workbench over the workspace's current services,
  ///     keeping the view it was showing. The window is left on the selected tab's workbench
  ///     while a tab is open; this one is what it falls back to.</summary>
  /// <param name="selected">The view that was selected before the swap.</param>
  private void RebuildWorkspaceWorkbench(WorkspaceView selected)
  {
    _workspaceWorkbench?.Dispose();
    _workspaceWorkbench = BuildWorkspaceWorkbench();
    foreach (AgentTabViewModel tab in Tabs)
    {
      RebuildTabSeams(tab);
    }

    if (SelectedTab is not null)
    {
      return;
    }

    Workbench = _workspaceWorkbench;
    if (selected != WorkspaceView.Agents)
    {
      _workspaceWorkbench?.Select(selected);
    }
  }

  /// <summary>Builds the workbench an agent tab owns, over the workspace's own services.
  ///     <para>NOTHING IS DISPOSED HERE: the workbench the window was showing belongs either to
  ///     the workspace or to another tab that is still open, and disposing it would leave that
  ///     tab's views dead. The tab that owns this one disposes it when it closes.</para></summary>
  /// <param name="session">The session the tab is opening for; its workspace roots the views.
  ///     </param>
  private WorkbenchViewModel BuildTabWorkbench(AgentSession session)
  {
    WorkbenchViewModel built = BuildRail(_workspaceServices?.Provider, session.WorkspaceRoot);
    // THE VIEW THE READER WAS LOOKING AT CARRIES OVER, so opening an agent does not move
    // them off the tab they were reading. A workbench that has already been shown keeps its
    // own view instead.
    WorkspaceView view = Workbench?.SelectedView ?? WorkspaceView.Agents;
    if (view != WorkspaceView.Agents)
    {
      built.Select(view);
    }

    return built;
  }

  /// <summary>Builds the session view-model with its self-referencing stream sink and
  ///     status hook. Both resolve the view-model lazily through the supplied accessors,
  ///     so the instance is captured after construction.
  ///     <para>The new-session seams (issue #234) are bound to the TAB the view-model ends
  ///     up in, and the tab does not exist yet — so both resolve it lazily through the same
  ///     accessor pattern, and both are no-ops until the tab is attached.</para>
  ///     <para>THE TRANSCRIPT'S SURVIVAL IS NOT DECIDED HERE (issue #332): the CELL owns it,
  ///     because whether a card outlives its session is a fact about the grid rather than about
  ///     the launch.</para>
  ///     </summary>
  /// <summary>The session's stored-image reader, or null when its container wired no image
  ///     store (a headless stub). A transcript row carries a stored image's PATH rather than its
  ///     bytes, so rendering a restored picture reads the file back through the same store that
  ///     wrote it.</summary>
  private static Func<string, Result<StoredImageContent>>? StoredImageResolverOf(AgentSession session) =>
      session.Services.GetService<IImageStore>() is { } imageStore
          ? path => imageStore.ResolveAsync(path).GetAwaiter().GetResult()
          : null;

  /// <summary>Applies one stream event through the shell's own UI marshal, so the transcript
  ///     mutation lands on the UI thread while a headless host's synchronous executor keeps the
  ///     returned task completable. The task settles when the event is in the transcript.</summary>
  /// <param name="viewModel">The view-model rendering the session the event belongs to.</param>
  /// <param name="evt">The stream event to apply.</param>
  private Task ApplyStreamEventOnUiThreadAsync(AgentSessionViewModel viewModel, UiStreamEvent evt)
  {
    ArgumentNullException.ThrowIfNull(viewModel);
    TaskCompletionSource applied = new(TaskCreationOptions.RunContinuationsAsynchronously);
    _uiMarshal(() =>
    {
      try
      {
        viewModel.ApplyUiStreamEventAsync(evt).GetAwaiter().GetResult();
        _ = applied.TrySetResult();
      }
#pragma warning disable CA1031 // Named decision: a sink fault is forwarded to the drain awaiter, never thrown on the UI thread.
      catch (Exception ex)
#pragma warning restore CA1031
      {
        _ = applied.TrySetException(ex);
      }
    });
    return applied.Task;
  }

  private AgentSessionViewModel BuildSessionViewModel(AgentSession session,
      WorkbenchViewModel workbench, Func<AgentSessionViewModel> currentViewModel,
      Action<string> updateStatusModel,
      Func<AgentTabViewModel?> currentTab,
      Func<SessionRequestPayload, Task>? sessionRequest = null)
  {
    // The popup's workspace file cache: one enumeration per session, ranked on demand.
    // A container without file search (a bare test stub) offers no files at all.
    WorkspaceFileIndex? fileIndex = session.Services.GetService<IFileSearchAccess>() is { } search
        ? new WorkspaceFileIndex(search, session.WorkspaceRoot)
        : null;
    return new AgentSessionViewModel(
        // TurnRunner puts ct second; SendMessageCommandHandler.Handle keeps it last
        // (CA1068) — adapt the parameter order at the call site.
        (command, ct, callbacks, onNotice) => session.Handler.Handle(command, callbacks, onNotice, ct),
        session.Lifecycle,
        session.RootId,
        session.Conversation,
        session.ModelId,
        new AgentSessionViewModelOptions
        {
          WorkspaceRoot = session.WorkspaceRoot,
          SystemPrompt = session.SystemPrompt,
          // The shell's own marshal, the same one every cell receives: a headless host injects
          // a synchronous executor, and a fresh dispatcher post here would leave the tab's own
          // UI-bound work (the language prompt's detection pass) queued on a loop nobody runs.
          UiMarshal = _uiMarshal,
          UiStreamSink = _streamSink ?? (evt => ApplyStreamEventOnUiThreadAsync(currentViewModel(), evt)),
          Inbox = session.Inbox,
          ChildRuntime = session.ChildRuntime,
          StatusModelUpdater = updateStatusModel,
          ModelPreferences = session.Preferences,
          // The live plan-mode flag and its root-row persistence: the exit control in the cell
          // clears the flag through these seams and nothing else can turn plan mode off.
          PlanMode = session.Services.GetService(typeof(PlanModeState)) as PlanModeState,
          PersistPlanMode = enabled => PersistPlanModeForAsync(session, enabled),
          // The session's model vision fact: an image surface answers from it before any turn
          // has built an agent in this container.
          VisionCache = session.Services.GetService<SessionVisionCache>(),
          CommandRunner = session.CommandRunner,
          SkillInvocation = session.SkillInvocation,
          ReferenceCatalogSource = (trigger, query) => ReferenceOptionsOf(session, fileIndex, trigger, query),
          // A reference names a path and invokes a skill; nothing is read, so the seam needs no
          // tool surface. The resolver's roots are the read tools' roots, so a path the tools
          // could open is never refused here.
          References = new ReferenceResolver(session.Services.GetService<ISkillCatalog>(),
              session.WorkspaceRoot,
              session.Services.GetService<SessionPathGrants>(), ReadOnlyResolverOf(session)),
          PathGrants = session.Services.GetService<SessionPathGrants>(),
          ReferenceIndexRefresh = fileIndex is null ? null : () => fileIndex.RefreshAsync(),
          // Issue #234: the /new slash command and the host's session-request both start a
          // session in THIS tab's workspace, as a new cell. Both refuse while the tab is
          // unknown (the view-model is built before its tab exists).
          NewSessionCommand = prompt => currentTab() is { } newSessionTab
              ? StartNewSessionAsync(newSessionTab, prompt, seed: null)
              : Task.CompletedTask,
          // THE REQUESTING SESSION TRAVELS WITH THE REQUEST (issue #329): a chain launch retires
          // the cell of the step that just completed, which is this session - not the tab's
          // primary, which is the agent that started the chain and keeps its own cell.
          SessionRequestHandler = sessionRequest ?? (request => currentTab() is { } requestTab
              ? HandleSessionRequestAsync(requestTab, request, session.RootId)
              : Task.CompletedTask),
          AgentEvents = session.Services.GetService<IAgentEvents>(),
          // The per-workspace language-server prompt: the catalog names a language, the
          // installer serves and installs it, the preference store holds the opt-out, and
          // the workspace's own watcher re-runs detection when a language is added.
          LanguageCatalog = session.Services.GetService<ILanguageServerCatalog>(),
          LanguageInstaller = _languageInstaller ?? session.Services.GetService<ILanguageServerInstaller>(),
          LanguageDetector = session.Services.GetService<IWorkspaceLanguageDetector>(),
          Preferences = AppPreferences,
          LanguageServersPage = languageId =>
          {
            LanguageServersRequested?.Invoke(this, languageId);
            return Task.CompletedTask;
          },
          // The SESSION'S OWN HOLD, never the watcher (issue #388): the container gives the hold
          // back at teardown, and a view-model that named the shared watcher would keep a closed
          // session's transcript reachable for as long as the next session over that root ran.
          WorkspaceWatcher = session.WorkspaceWatcher,
          StoredImageResolver = StoredImageResolverOf(session),
          // Spec D6: the app runs NO agent work. A container built with the wire runtime
          // (every production session) resolves the channel here and every turn travels to
          // this conversation's host; a headless/test container that opted into the
          // in-process runtime resolves none, and only then does the turn run locally.
          RootTurnChannel = session.Services.GetService<IRootTurnChannel>(),
          // Issue #24: the status bar's session cost is seeded from the persisted usage
          // rollup at tab open, so a resumed session starts from its real spend.
          UsageQueries = session.Services.GetService<IUsageQueries>(),
          // D5: the workbench's Workflows view reads definitions and runs through the
          // session's own store, and detects the ChildHost's writes through the
          // cross-process change signal. A container missing either (a headless stub)
          // renders the view's unavailable state, never a blank pane.
          Workflows = session.Services.GetService<IWorkflowStore>(),
          WorkflowScripts = session.Services.GetService<WorkflowScriptLocator>(),
          WorkflowLiveness = session.Services.GetService<IWorkflowRunLiveness>(),
          ChangeSignal = session.Services.GetService<IChangeSignal>(),
          // The INSTANT path for the Workflows view: workflow-change facts ride the
          // session's event stream, which the ChildHost forwards over the wire.
          Events = session.Services.GetService<IAgentEvents>(),
          // Issue #9: the workbench's Git view reads through the same read-only git
          // seam the statusline's branch watcher uses.
          Git = session.Services.GetService<IGitRepositoryAccess>(),
          // Issue #318: the ledger view's read-only seam, so a session that builds its OWN
          // rail (a headless host) renders ledgers rather than the unavailable state.
          Ledgers = session.Services.GetService<IExperimentLedgerAccess>(),
          ResumeSession = sessionId => Guid.TryParse(sessionId, out Guid id)
              ? ResumeSessionAsync(new AgentId(id))
              : Task.CompletedTask,
          // Issue #307 D6: the tab's own rail, shared by every cell in it.
          Workbench = workbench,
          // The CARD decides whether its transcript outlives the session (issue #332).
        });
  }

  /// <summary>Shows the record's pinned model in the status bar immediately. A session
  ///     whose record carries a real pin (a previous selection, or a user's picker
  ///     choice that already served a turn) must display it at once: the selection
  ///     notice fires only on the turn that CHANGES the pin, so a resumed or
  ///     second-turn session would otherwise display the bootstrap fallback forever.
  ///     Best effort — a store miss keeps the bootstrap id.</summary>
  private static async Task RestorePinnedModelAsync(AgentSession session, AgentSessionViewModel sessionVm)
  {
    // Named decision (CA1031): a status restore must never fail the session open.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      Result<AgentRecord> pinned = await session.Services.GetRequiredService<IAgentStore>()
          .GetAsync(session.RootId, CancellationToken.None);
      if (pinned.IsSuccess
          && pinned.Value.ModelUsed is { } used
          && used != AgentRecord.UnassignedModel
          && used != Providers.FallbackModelId(session.ProviderName))
      {
        // The pin is what ACTUALLY served, so the status bar names it - and when the live
        // preference names no model at all, it is filled from the pin, or the resolver would
        // serve the session default while the bar showed the pin (2026-10-22: the display must
        // never claim a model the turn does not run on). A preference that already names a
        // model or a LIST keeps it: a backup that answered one turn is never promoted into the
        // head of the user's selection. A persisted live choice is restored after this and wins.
        if (session.Preferences is { } preferences && !NamesAChoice(preferences, sessionVm))
        {
          preferences.ModelIds = [used];
        }

        sessionVm.Status.ModelId = used;
      }
    }
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync($"status model restore failed: {ex.Message}");
    }
#pragma warning restore CA1031 // Do not catch general exception types
  }

  /// <summary>Whether the live preference names a selection the user made, as opposed to the
  ///     one-entry list a session states for itself when nothing was chosen yet.
  ///     <para>A MULTI-ENTRY LIST IS ALWAYS A CHOICE, and so is any single entry that is not the
  ///     session's own bootstrap model.</para></summary>
  private static bool NamesAChoice(SessionModelPreferences preferences, AgentSessionViewModel sessionVm)
    => preferences.ModelIds is { Count: > 0 } ids
        && !(ids.Count == 1 && string.Equals(ids[0], sessionVm.SessionDefaultModelId, StringComparison.Ordinal));

  /// <summary>Restores the per-workspace model, effort, sampling, and OpenRouter
  ///     settings BEFORE the tab can take a turn: they all ride the session
  ///     preferences, so the first turn resolves straight to them — no selection runs.
  ///     A stale persisted model id is not re-validated — that would crawl the whole
  ///     OpenRouter catalog on every open — it surfaces as a provider error on the
  ///     next turn and the user re-picks.</summary>
  private async Task RestoreSessionPreferencesAsync(AgentSession session, AgentSessionViewModel sessionVm)
  {
    if (session.Preferences is not { } preferences)
    {
      return;
    }

    ModelChoice? restored =
        await RestoreStoredPreferencesAsync(session.ProviderName, session.WorkspaceRoot, preferences);
    if (restored is not null)
    {
      if (restored.Entries is { Count: > 0 } entries)
      {
        sessionVm.Status.BackupCountText = AgentSessionViewModel.BackupCountText(entries.Count);
        sessionVm.Status.ModelId = entries[0].ModelId;
      }

      sessionVm.Status.ServingVariant = restored.Variant is { } variant
          && variant != ModelVariant.Standard
              ? ModelVariants.Describe(variant)
              : string.Empty;
      sessionVm.Status.ServingRetention = AgentSessionViewModel.RetentionBadge(
          restored.Retention ?? RetentionPolicy.ZeroDataRetention);
    }

    if (restored?.Effort is { } effort)
    {
      sessionVm.Status.Effort = EffortLevels.DisplayName(effort);
    }

    // The restored selection is what the next turn will use, so the session's vision fact is
    // resolved from it now: an image surface answered before any turn runs must not disagree
    // with the model that will serve.
    if (session.Services.GetService<SessionVisionCache>() is { } vision)
    {
      await vision.RefreshAsync(CancellationToken.None).ConfigureAwait(true);
    }
  }

  /// <summary>Restores one (provider, workspace) pair's stored model choice onto
  ///     <paramref name="preferences"/>: the ordered model list with its vendors, the routing
  ///     variant, the retention tier, effort, the sampling knobs, and the provider settings.
  ///     The same read serves an opening agent, a background launch, a workflow node, and the
  ///     Model Settings dialog opened before any agent exists.</summary>
  /// <param name="providerName">The provider the preferences are keyed by.</param>
  /// <param name="workspaceRoot">The workspace the preferences are keyed by.</param>
  /// <param name="preferences">The preferences the stored values land on.</param>
  private async Task<ModelChoice?> RestoreStoredPreferencesAsync(string providerName,
      string workspaceRoot, SessionModelPreferences preferences)
  {
    ModelChoice? stored = await ReadStoredChoiceAsync(providerName, workspaceRoot)
        .ConfigureAwait(true);
    if (stored is null)
    {
      return null;
    }

    ModelChoice sanitized = stored with
    {
      ProviderSettings = SanitizeProviderSettings(stored.ProviderSettings),
    };
    sanitized.ApplyTo(preferences);
    return sanitized;
  }

  /// <summary>Validates one stored provider-settings payload through the ACL's own parser, or
  ///     answers null when it is malformed: a corrupt payload must never reach a turn, where
  ///     the provider would fail the whole request over it.</summary>
  /// <param name="stored">The stored payload, or null.</param>
  private static string? SanitizeProviderSettings(string? stored)
      => stored is null ? null : SanitizeStoredProviderSettings(stored);

  /// <summary>The parsed-and-reserialized form of a stored provider-settings payload, or null
  ///     when the payload does not parse. A malformed payload degrades to unset rather than
  ///     failing the open: the provider would fail the whole request over it, and a corrupt
  ///     stored value must never take the session down.</summary>
  /// <param name="stored">The stored payload.</param>
  private static string? SanitizeStoredProviderSettings(string stored)
  {
    // Named decision (CA1031): a corrupt stored payload is an expected condition, not a crash.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      return OpenRouterRequestSettings.Parse(stored) is { } parsed
          ? OpenRouterRequestSettings.Serialize(parsed)
          : null;
    }
    catch (Exception)
    {
      return null;
    }
#pragma warning restore CA1031
  }

  /// <summary>Subscribes the tab's live surfaces: the unread-steering badge (W4.4 —
  ///     deliver raises, drain/settle clear; a subscription, never a poll) and the
  ///     statusline's git branch watcher (issue 1 — event-driven on .git changes; a
  ///     session without the git seam, none in production, skips it).</summary>
  private void AttachTabWiring(AgentSession session, AgentTabViewModel tab,
      AgentSessionViewModel sessionVm)
  {
    ArgumentNullException.ThrowIfNull(sessionVm);
    AttachAgentCells(session, tab);
    AttachWorkflowRunner(session, tab);
    AttachWorkspaceFacts(session, tab);
    tab.AttachBranchWatcher(_workspaceServices?.Provider.GetService<IGitRepositoryAccess>());
    tab.AttachCloseCell(CloseCellAsync);
  }

  /// <summary>Forwards one session's facts onto the workspace's own stream, so the rail's panes
  ///     hear them with no agent open and no agent's container in their way.
  ///     <para>THE SESSION'S STREAM IS THE LIVE ONE: a fact written in a conversation host is
  ///     republished onto the container that launched it, and nothing publishes onto the
  ///     workspace's own bus. Forwarding is what makes that bus carry them.</para></summary>
  /// <param name="session">The session whose stream is forwarded.</param>
  /// <param name="tab">The tab that holds the lease.</param>
  private void AttachWorkspaceFacts(AgentSession session, AgentTabViewModel tab)
  {
    if (session.Services.GetService<IAgentEvents>() is not { } source
        || _workspaceServices?.Provider.GetService<IAgentEvents>() is not { } workspace)
    {
      return;
    }

    tab.AttachSessionFacts(session.RootId, source.Subscribe(new WorkspaceFactForwarder(workspace)));
  }

  /// <summary>Whether anything in this app is driving a run: asked of every session container
  ///     this window still holds, because the runner that drives a run lives in the container
  ///     that started it.</summary>
  private ShellRunLiveness RailLiveness() => new(() => LiveSessionContainers);

  /// <summary>The containers of the sessions this window still holds: the tabs' cells, the
  ///     background sessions the workspace UI launched, and the workflow host.</summary>
  private IEnumerable<IServiceProvider> LiveSessionContainers =>
      Tabs.SelectMany(tab => tab.Snapshot())
          .Select(cell => cell.Container?.Services)
          .OfType<IServiceProvider>()
          .Concat(BackgroundContainers());

  /// <summary>The containers of the sessions that hold no cell.</summary>
  private IEnumerable<IServiceProvider> BackgroundContainers()
  {
    BackgroundSession[] background;
    lock (_backgroundGate)
    {
      background = [.. _background.Values];
    }

    IEnumerable<IServiceProvider> containers = background.Select(entry => entry.Session.Services);
    return _workflowHostSession is { } host ? containers.Append(host.Services) : containers;
  }

  /// <summary>The workspace's live counts: the agents working and the workflow runs being
  ///     driven.</summary>
  private WorkspaceActivityCounts ReadActivity() => new(AgentsRunning(), WorkflowsRunning());

  /// <summary>How many agents are working right now: the streaming cells of every tab, and the
  ///     background sessions the workspace UI launched.</summary>
  private int AgentsRunning()
  {
    int count = Tabs.Sum(tab => tab.WorkingCount);
    lock (_backgroundGate)
    {
      count += _background.Values.Count(entry => entry.ViewModel.IsBusy);
    }

    return count;
  }

  /// <summary>How many workflow runs this process is driving right now.</summary>
  private int WorkflowsRunning() => RailLiveness().DrivenRunIds().Count;

  /// <summary>Republishes one session's facts onto the workspace's own stream.</summary>
  private sealed class WorkspaceFactForwarder(IAgentEvents workspace) : IAgentEventSubscriber
  {
    public void OnEvent(AgentEvent evt) => workspace.Publish(evt);
  }

  /// <summary>A run is being driven when any container this window holds says so.</summary>
  private sealed class ShellRunLiveness(Func<IEnumerable<IServiceProvider>> containers)
      : IWorkflowRunLiveness
  {
    public bool IsBeingDriven(int runId) => Livenesses().Any(liveness => liveness.IsBeingDriven(runId));

    public IReadOnlyCollection<int> DrivenRunIds() => [.. Livenesses()
        .SelectMany(liveness => liveness.DrivenRunIds())
        .Distinct()];

    /// <summary>The liveness seam of every container this window still holds.</summary>
    private IEnumerable<IWorkflowRunLiveness> Livenesses() => containers()
        .Select(LivenessOf)
        .OfType<IWorkflowRunLiveness>();

    /// <summary>One container's liveness seam, or null when it has none or has been disposed.
    ///     <para>A DISPOSED CONTAINER DRIVES NOTHING, and asking a disposed provider for a
    ///     service throws: a read that lands after a teardown must answer 'no run', not fault.
    ///     </para></summary>
    /// <param name="services">The container to ask.</param>
    private static IWorkflowRunLiveness? LivenessOf(IServiceProvider services)
    {
      try
      {
        return services.GetService<IWorkflowRunLiveness>();
      }
      catch (ObjectDisposedException)
      {
        return null;
      }
    }
  }

  /// <summary>Installs the tab's WORKFLOW RUNNER: the tab becomes its container's workflow owner,
  ///     so a run the model starts is performed here, and a run fact advances the run it names.
  ///     <para>WHY THE SESSION'S OWN STREAM, not a timer: the fact that a node settled is
  ///     published by the session that settled it, and it rides this container's stream whether
  ///     the write happened in-process or in a host process (the host forwards it). A poll would
  ///     add latency to every node boundary and would still be guessing.</para>
  ///     <para>ONE RUNNER PER TAB, held on the tab: two sessions in one tab share one store, and a
  ///     runner per session would let two of them advance the same run at once. The runner's own
  ///     per-run gate is the second half of that protection.</para></summary>
  internal void AttachWorkflowRunner(AgentSession session, AgentTabViewModel tab)
  {
    // THE OWNER IS THE RUNNER THAT PERFORMS THE WORK, never the delegating one. A container's
    // IWorkflowGraphRunner resolves the installed owner's runner, so installing that same
    // instance as the owner would hand every command back to itself. The publisher is the
    // performer: it advances the graph and records what the run produced.
    if (session.Services.GetService<WorkflowChangePublisher>() is not { } graph
        || session.Services.GetService<WorkflowOwnerCarrier>() is not { } carrier
        || session.Services.GetService<IAgentEvents>() is not { } events)
    {
      return;
    }

    // BOTH ARE BUILT FROM THIS SESSION'S CONTAINER, so both are replaced once that container is
    // retired: a runner kept past its session performs every later start on disposed services.
    AgentSettlementWatcher settled = tab.SettlementWatcherFor(session, owner =>
        new AgentSettlementWatcher(events, owner.Services.GetRequiredService<IAgentStore>(),
            tab.FindCellViewModel));
    WorkflowRunner runner = tab.WorkflowRunnerFor(session, owner => new WorkflowRunner(graph,
        owner.Services.GetRequiredService<IWorkflowStore>(), carrier,
        (brief, label, choice) => LaunchWorkflowNodeAsync(tab, brief, label, choice), settled));
    tab.AttachWorkflowFacts(session.RootId, events.Subscribe(new WorkflowAdvanceSubscriber(
        (runId, change) => _ = AdvanceWorkflowAsync(runner, runId, change))));
  }

  /// <summary>Advances one run, on the UI thread: a run fact arrived and the runner performs
  ///     the command the fact carries.
  ///     <para>THE TAG IS THE COMMAND and it is passed through, never discarded: a handed-over
  ///     pause and a handed-over cancel name a run that is still Pending, so a runner told only
  ///     the run id would read that status and START the run the user asked to stop.</para>
  ///     <para>MARSHALLED because a resume launches a session, which appends a cell: the fact
  ///     arrives on a stream thread and the grid is UI-thread state.</para></summary>
  /// <param name="runner">That tab's runner.</param>
  /// <param name="runId">The run the fact named.</param>
  /// <param name="change">What kind of change arrived.</param>
  private Task AdvanceWorkflowAsync(WorkflowRunner runner, int? runId, string change)
  {
    if (runId is { } id)
    {
      _uiMarshal(() => _ = AdvanceAndRefreshAsync(runner, id, change));
    }

    return Task.CompletedTask;
  }

  /// <summary>Performs one run's command and re-reads the activity counts, because whether a
  ///     run is being driven moves inside that call.</summary>
  /// <param name="runner">The tab's runner.</param>
  /// <param name="runId">The run to advance.</param>
  /// <param name="change">The fact's tag.</param>
  private async Task AdvanceAndRefreshAsync(WorkflowRunner runner, int runId, string change)
  {
    try
    {
      _ = await runner.AdvanceAsync(runId, change).ConfigureAwait(true);
    }
    finally
    {
      Activity.Refresh();
    }
  }

  /// <summary>Starts one session for a workflow node: the shell's launch path, with the brief as
  ///     the session's first turn, and NO CELL.
  ///     <para>THE BRIEF IS THE PROMPT, NOT A SEED. A seeded prefix is a message the app hands the
  ///     host before the turn; the brief is what the session is being asked to do, so it fires as
  ///     the first turn exactly as a handoff's prompt does.</para>
  ///     <para>A NODE'S SESSION RUNS IN THE BACKGROUND. A run may launch dozens of nodes, and a
  ///     card per node turns the grid into a log of work nobody asked to watch - the run's own
  ///     record is where that belongs. The session is registered on the tab as detached, so its
  ///     turn is still observable and its transcript still persists; it simply has no card.</para>
  ///     <para>NOTHING IS REFUSED FOR BUSYNESS. A node continues no cell, so there is no turn to
  ///     tear down - the refusal exists for a launch that replaces one.</para></summary>
  /// <param name="tab">The tab the node's session belongs to.</param>
  /// <param name="brief">The rendered brief.</param>
  /// <param name="label">The caption its record carries.</param>
  /// <param name="choice">The model choice the node named, or null to inherit the workspace's
  ///     stored choice in full.</param>
  private async Task<Result<AgentId>> LaunchWorkflowNodeAsync(AgentTabViewModel tab, string brief,
      string label, ModelChoice? choice)
  {
    ArgumentNullException.ThrowIfNull(tab);
    if (!Tabs.Contains(tab))
    {
      return Result.Failure<AgentId>(new DomainError("TabClosed",
          "that tab is no longer open; no session was started."));
    }

    // A START THAT OUTLIVED THE SHUTDOWN BUILDS NOTHING (issue #368): the shell has already
    // walked its tabs, so a session started here would hold a host nothing would ever dispose.
    if (_shuttingDown)
    {
      return Result.Failure<AgentId>(new DomainError("ShellClosing",
          "the app is shutting down; the node's session was not started."));
    }

    string workspaceRoot = tab.WorkspaceRoot;
    string providerName = tab.ProviderName;
    BeginStart();
    try
    {
      Task<Result<AgentSession>> scheduled;
      using (ExecutionContext.SuppressFlow())
      {
        scheduled = Task.Run(() => _createSession(workspaceRoot, providerName));
      }

      Result<AgentSession> created;
      try
      {
        created = await scheduled.ConfigureAwait(true);
      }
      // Named decision (CA1031): a failed launch is INFORMATION, not a crash - this path is
      // reached from a background run driver, where an escaping exception has no handler.
#pragma warning disable CA1031, S2486 // Do not catch general exception types
      catch (Exception ex)
#pragma warning restore CA1031, S2486
      {
        return Result.Failure<AgentId>(new DomainError("SessionLaunchFailed",
            "the node's session could not be started: " + ex.Message));
      }

      if (!created.IsSuccess)
      {
        return Result.Failure<AgentId>(created.Error);
      }

      AgentSession session = created.Value;
      if (_shuttingDown)
      {
        await DisposeOrphanedSessionAsync(session).ConfigureAwait(true);
        return Result.Failure<AgentId>(new DomainError("ShellClosing",
            "the app is shutting down; the node's session was not started."));
      }

      if (!Tabs.Contains(tab))
      {
        await DisposeOrphanedSessionAsync(session).ConfigureAwait(true);
        return Result.Failure<AgentId>(new DomainError("TabClosed",
            "that tab is no longer open; no session was started."));
      }

      AgentSessionViewModel? cellVmRef = null;
      AgentSessionViewModel cellVm = BuildSessionViewModel(session, tab.Workbench,
          () => cellVmRef ??
              throw new InvalidOperationException("session view-model not initialized"),
          id => cellVmRef!.Status.ModelId = id,
          () => tab);
      cellVmRef = cellVm;
      session.NoticeSink = message => _uiMarshal(() => cellVmRef?.AddSystemNotice(message));
      session.DeliverPendingNotices();
      await RestorePinnedModelAsync(session, cellVm).ConfigureAwait(true);
      await RestoreSessionPreferencesAsync(session, cellVm).ConfigureAwait(true);
      ApplyLaunchChoice(session, cellVm, new AgentLaunchPresentation(label, choice));
      await cellVm.SeedUsageAsync().ConfigureAwait(true);
      cellVm.Transcript.Restore(session.Conversation.Messages);

      // REGISTERED BEFORE THE TURN FIRES, so a settlement watcher that resolves the session the
      // moment its turn ends always finds it.
      tab.AttachDetachedSession(session, cellVm, label);
      _sessionOpened?.Invoke(session);
      _ = cellVm.SubmitAsync(brief);

      // THE LABEL RIDES THE RECORD, not a cell: the run's journal and the Sessions catalog are
      // where a reader finds which node this session ran.
      _ = label;
      return Result.Success(session.RootId);
    }
    finally
    {
      EndStart();
    }
  }

  /// <summary>Subscribes the tab's runner to workflow facts. A fact names the run that moved;
  ///     the runner reads the record to learn what to do about it.
  ///     <para>A HANDOVER IS THE SAME ACT ARRIVING FROM ANOTHER PROCESS. A conversation host
  ///     cannot open a cell, so a run it was asked to start is published here and this tab - which
  ///     owns the cell - performs it. The tag is what distinguishes the two.</para></summary>
  private sealed class WorkflowAdvanceSubscriber(Action<int?, string> onWorkflowChanged)
      : IAgentEventSubscriber
  {
    public void OnEvent(AgentEvent evt)
    {
      if (evt is WorkflowChangedEvent changed)
      {
        onWorkflowChanged(changed.RunId, changed.Change);
      }
    }
  }

  /// <summary>Subscribes one session's stream to the AGENT-CELL feed (issue #329): a started
  ///     fact appends a cell, a settled fact finishes it.
  ///     <para>WHY THE SESSION'S OWN STREAM: since #326 a launched host's forwarded events
  ///     republish onto the container that launched it, so a started agent's lifecycle arrives
  ///     here and nowhere else. Reading the store instead would be the polling this design
  ///     replaces - a scan cannot distinguish 'just started' from 'was already there'.
  ///     </para>
  ///     <para>ONE SUBSCRIPTION PER SESSION, ACCUMULATED: every session in a tab gets this
  ///     wiring, because any of them can be the one that starts an agent, and a tab that gains
  ///     a second cell must still hear the first session's facts. A session whose stream is
  ///     null (a headless host) subscribes nothing.
  ///     </para>
  ///     <para>The lease is held per session, so a re-attach of one session cannot stop
  ///     another's feed.</para></summary>
  private void AttachAgentCells(AgentSession session, AgentTabViewModel tab)
  {
    if (session.Services.GetService<IAgentEvents>() is not { } events)
    {
      return;
    }

    IAgentStore? store = session.Services.GetService<IAgentStore>();
    AgentCellSubscriber subscriber = new(
        // THE AGENT'S OWN WORKSPACE LOCATES ITS TAB: D10 makes a tab the workspace, and an
        // agent's record carries the workspace it belongs to. No parent is consulted, because
        // an agent has none (issue #299 D1).
        TabForWorkspace,
        () => Tabs,
        () => store,
        BuildAgentCellViewModel,
        _uiMarshal);
    tab.AttachAgentCells(session.RootId, events.Subscribe(subscriber));
  }

  /// <summary>The open tab showing <paramref name="workspaceId"/>, or null when none does. A
  ///     mechanical lookup with no ancestry walk: the agent's own workspace is the whole of the
  ///     answer, and an agent whose workspace is not open gets no cell.</summary>
  /// <param name="workspaceId">The workspace id the agent's record names.</param>
  private AgentTabViewModel? TabForWorkspace(string workspaceId)
    => string.IsNullOrWhiteSpace(workspaceId)
        ? null
        : Tabs.FirstOrDefault(tab => tab.OwnsWorkspace(workspaceId));

  /// <summary>Builds the view-model a host agent's cell renders (issue #329).
  ///     <para>IT IS AN AgentSessionViewModel OVER THE AGENT'S OWN ID, because that type owns
  ///     everything the cell shows - the transcript collection, the scroll controller, and the
  ///     UI marshal the append runs through. The turn runner still refuses every call, and that
  ///     is now accurate rather than a gap: a host agent's submit never reaches it, because
  ///     <see cref="AgentSessionViewModel.RunsInOwnHost"/> routes the input to
  ///     <see cref="AgentSessionViewModelOptions.Steering"/> first (issue #330).
  ///     </para>
  ///     <para>THE STEERING IS BUILT FROM THE TAB'S OWN CONTAINER: that container holds the wire
  ///     channel to the host where such an agent runs, and the runtime that relaunches a host
  ///     for a settled record. A container that wired neither (a headless fixture) yields null,
  ///     and the cell then reports that it cannot reach its agent instead of accepting input
  ///     that would go nowhere.
  ///     </para>
  ///     <para>THE SHELL'S OWN MARSHAL, not a fresh dispatcher post: a headless test injects a
  ///     synchronous executor through <see cref="MainViewModelOptions.UiMarshal"/>, and a
  ///     hardcoded dispatcher here would govern the cell append while leaving the transcript
  ///     append unrunnable without a UI loop.
  ///     </para></summary>
  private AgentSessionViewModel BuildAgentCellViewModel(AgentTabViewModel tab,
      AgentId agentId, string label, IAgentStore? store)
  {
    ArgumentNullException.ThrowIfNull(tab);
    ArgumentNullException.ThrowIfNull(store);
    _ = label;
    return new AgentSessionViewModel(
        // A host agent's turns belong to its own host: this runner refuses every call rather
        // than pretending to serve one. The cell's submit never arrives here - it steers the
        // live run or resumes the settled agent through the steering seam below (issue #330).
        static (_, _, _, _) => Task.FromResult(Result.Failure<string>(new DomainError(
            "RunsInOwnHost", "this agent's turns run in its own host process."))),
        new RootSessionLifecycle(store),
        agentId,
        new Conversation(),
        modelId: string.Empty,
        new AgentSessionViewModelOptions
        {
          WorkspaceRoot = tab.WorkspaceRoot,
          // The app owns no turn for this agent, so the submit routes to the steering seam
          // instead of the local runner (issue #330).
          RunsInOwnHost = true,
          Steering = BuildSteering(tab),
          // The transcript's entries are bound by the view, so the cell's appends are
          // marshalled onto the UI thread through the shell's own seam.
          UiMarshal = _uiMarshal,
          Workbench = tab.Workbench,
        });
  }

  /// <summary>The steering seam for one tab's host agents (issue #330), or null when the tab's
  ///     container wired neither half.
  ///     <para>BOTH HALVES MUST BE PRESENT: a steer with no runtime could reach a live agent but
  ///     never resume a settled one, and a resume with no channel could relaunch a host but never
  ///     say anything to the run that is already there. One seam with both, or none - the cell
  ///     renders one input, so it must not promise half an act.</para></summary>
  /// <param name="tab">The tab whose container owns the host channel and the runtime.</param>
  private static HostAgentSteering? BuildSteering(AgentTabViewModel tab)
    => tab.Container.Services.GetService<IRootTurnChannel>() is { } channel
        && tab.Container.Services.GetService<IAgentRuntime>() is { } runtime
      ? new HostAgentSteering(channel, runtime)
      : null;

  /// <summary>The shell's UI marshal: the injected executor when a host supplied one, else
  ///     the Avalonia dispatcher. Extracted from the constructor because S1541 counts
  ///     branches and this is one coalesce.</summary>
  /// <param name="options">The shell configuration, or null.</param>
  private static Action<Action> ResolveUiMarshal(MainViewModelOptions? options)
    => options?.UiMarshal ?? (action => Avalonia.Threading.Dispatcher.UIThread.Post(action));

  /// <summary>The language-server installer override a host supplied, or null when every surface
  ///     should use its own session container's registration. Extracted for the same reason as
  ///     the marshal above: S1541 counts branches, and this is one coalesce.</summary>
  /// <param name="options">The shell configuration, or null.</param>
  private static ILanguageServerInstaller? ResolveLanguageInstaller(MainViewModelOptions? options)
    => options?.LanguageInstaller;

  /// <summary>Menu-bar entry point: raises the Sessions request. The view shows the
  ///     Sessions dialog and calls <see cref="ResumeSessionAsync"/> with the pick.</summary>
  public void RequestOpenSessions() => SessionsRequested?.Invoke(this, EventArgs.Empty);

  /// <summary>Loads the Sessions catalog for the dialog, scoped to this window's workspace,
  ///     or null when the host wired no shared store (the dialog is then not shown).
  ///     <para>A WINDOW WITH NO WORKSPACE LISTS NOTHING: the loader is still present, so the
  ///     dialog opens and reports the scope refusal in its error state rather than the shell
  ///     claiming the catalog is unavailable when it is merely unscoped.</para></summary>
  public Func<CancellationToken, Task<Result<IReadOnlyList<SessionCatalogEntry>>>>? SessionCatalogLoader
      => _sessionCatalog is null ? null : ct => _sessionCatalog.ListAsync(WorkspaceRoot, ct);

  /// <summary>The skills dialog's surface: the catalog the model reads, the configured
  ///     directories it reads them from (global and workspace, enabled entries only), and the
  ///     registry access a removal goes through. Null when no workspace is bound.
  ///     <para>THE CATALOG IS BUILT HERE rather than taken from a session's container, so the
  ///     dialog opens with no agent running and still shows the skills the next agent will
  ///     have.</para></summary>
  public async Task<(ISkillCatalog Catalog, IReadOnlyList<SkillDirectory> Directories, ISkillRegistryAccess Registry,
      ISkillInstallationStore? Installations)?> LoadSkillsSurfaceAsync()
  {
    if (WorkspaceRoot is not { } root)
    {
      return null;
    }

    IReadOnlyList<SessionFileEntry> global = await GetGlobalSkillDirectoriesAsync();
    IReadOnlyList<SessionFileEntry> workspace = await GetWorkspaceSkillDirectoriesAsync(root);
    List<SkillDirectory> directories =
    [
        .. global.Where(e => e.Enabled).Select(e => new SkillDirectory(e.Path, SkillDirectoryScope.Global)),
        .. workspace.Where(e => e.Enabled).Select(e => new SkillDirectory(e.Path, SkillDirectoryScope.Workspace)),
    ];
    ISkillCatalog catalog = new CompositeSkillCatalog(
        new EmbeddedSkillCatalog(), new DirectorySkillSource(), directories);
    ISkillInstallationStore? installations = FirstService<AppDatabase>(SelectedTab?.LiveContainer?.Services,
        _workspaceServices?.Provider) is { } database
            ? new SqliteSkillInstallationStore(database)
            : null;
    return (catalog, directories, new GitSkillRegistryAccess(), installations);
  }

  /// <summary>The MCP seams the dialog reads (issue #106): the store the dialog's form writes
  ///     through, the SHARED pooled access its status view reads (the same object the
  ///     session's mcp tool dispatches through), and the workspace id the store scopes rows by.
  ///     The selected agent's session answers when one is open; otherwise the workspace's own
  ///     services do. Null when neither is wired (headless stubs).</summary>
  public Func<(IMcpServerStore Store, IMcpServerAccess Access, string WorkspaceId)>? SelectedMcpServersLoader =>
      ResolveMcpSeams() is { } seams ? () => seams : null;

  /// <summary>The MCP seams one dialog opening reads: the selected agent's session when one is
  ///     open, else the workspace's own services, else null.</summary>
  private (IMcpServerStore Store, IMcpServerAccess Access, string WorkspaceId)? ResolveMcpSeams()
  {
    IServiceProvider? session = SelectedTab?.LiveContainer?.Services;
    IServiceProvider? workspace = _workspaceServices?.Provider;
    return (FirstService<IMcpServerStore>(session, workspace),
            FirstService<IMcpServerAccess>(session, workspace),
            McpWorkspaceId(session)) is ({ } store, { } access, { } workspaceId)
        ? (store, access, workspaceId)
        : null;
  }

  /// <summary>The workspace id the MCP rows are scoped by: the session's when one is open,
  ///     else the workspace's own.</summary>
  /// <param name="session">The session's container, or null.</param>
  private string? McpWorkspaceId(IServiceProvider? session) =>
      session?.GetService<IWorkspaceContext>()?.WorkspaceId ?? _workspaceServices?.WorkspaceId;

  /// <summary>One service from the session's container when it has one, else from the
  ///     workspace's, else null.</summary>
  /// <typeparam name="T">The service type.</typeparam>
  /// <param name="session">The session's container, or null.</param>
  /// <param name="workspace">The workspace's container, or null.</param>
  private static T? FirstService<T>(IServiceProvider? session, IServiceProvider? workspace)
      where T : class =>
      session?.GetService<T>() ?? workspace?.GetService<T>();

  /// <summary>The ids of the sessions currently open in this window — the Sessions dialog
  ///     greys these out, since resuming an open session would fork it.
  ///     <para>EVERY CARD, not the grid's first one: a window holds one grid of several
  ///     agents, and a card past the first is just as open as the one the grid resolves to.
  ///     </para></summary>
  public IReadOnlySet<AgentId> OpenSessionIds =>
      Tabs.SelectMany(t => t.Snapshot()).Select(cell => cell.RootId).ToHashSet();

  /// <summary>The per-(provider, workspace) model choice store, over the app preference store
  ///     the shell was composed with, or null when the shell has no preference store.</summary>
  private IWorkspaceModelChoiceStore? ModelChoices =>
      AppPreferences is null ? null : new PreferenceWorkspaceModelChoiceStore(AppPreferences);

  /// <summary>Reads one (provider, workspace) pair's stored model choice, or null when none is
  ///     stored (or the store is unavailable - a failed read degrades to the session's own
  ///     default, never fails the open; named decision, CA1031).</summary>
  /// <param name="providerName">The provider the choice is keyed by.</param>
  /// <param name="workspaceRoot">The workspace the choice is keyed by.</param>
  private async Task<ModelChoice?> ReadStoredChoiceAsync(string providerName, string workspaceRoot)
  {
    if (ModelChoices is not { } store)
    {
      return null;
    }

    // Named decision (CA1031): preference reads must not take the shell down.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      Result<ModelChoice?> read = await store.ReadAsync(providerName, workspaceRoot)
          .ConfigureAwait(true);
      return read.IsSuccess ? read.Value : null;
    }
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync($"model choice preference read failed: {ex.Message}");
      return null;
    }
#pragma warning restore CA1031
  }

  /// <summary>Writes one (provider, workspace) pair's complete model choice. Best effort - a
  ///     failed write logs to stderr and never fails the pick (named decision, CA1031).</summary>
  /// <param name="providerName">The provider the choice is keyed by.</param>
  /// <param name="workspaceRoot">The workspace the choice is keyed by.</param>
  /// <param name="choice">The complete choice to store.</param>
  private async Task WriteStoredChoiceAsync(string providerName, string workspaceRoot,
      ModelChoice choice)
  {
    if (ModelChoices is not { } store)
    {
      return;
    }

    // Named decision (CA1031): preference persistence must not take the shell down.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      Result<bool> written = await store.WriteAsync(providerName, workspaceRoot, choice)
          .ConfigureAwait(true);
      if (!written.IsSuccess)
      {
        await Console.Error.WriteLineAsync(
            $"model choice preference write refused for {providerName}:{workspaceRoot}: "
            + written.Error.Message);
      }
      else if (!written.Value)
      {
        await Console.Error.WriteLineAsync(
            $"model choice preference write failed for {providerName}:{workspaceRoot}");
      }
    }
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync($"model choice preference write failed: {ex.Message}");
    }
#pragma warning restore CA1031
  }

  /// <summary>Persists the model selection members of the choice (the ordered list, the
  ///     routing variant, and the retention tier) over whatever else the workspace's stored
  ///     choice already holds, so a picker save cannot clear the effort or the sampling knobs.
  ///     </summary>
  private async Task PersistModelChoiceAsync(string providerName, string workspaceRoot,
      IReadOnlyList<ModelSelectionEntry> entries, ModelVariant? variant,
      RetentionPolicy? retention = null, ModelListMode? mode = null)
  {
    ModelChoice? stored = await ReadStoredChoiceAsync(providerName, workspaceRoot)
        .ConfigureAwait(true);
    ModelChoice merged = (stored ?? new ModelChoice()) with
    {
      Entries = entries,
      Variant = variant ?? ModelVariant.Standard,
      Retention = retention ?? RetentionPolicy.ZeroDataRetention,
      Mode = mode ?? stored?.Mode,
    };
    await WriteStoredChoiceAsync(providerName, workspaceRoot, merged).ConfigureAwait(true);
  }

  /// <summary>Persists the effort choice over the workspace's stored choice; null clears it.
  ///     </summary>
  private async Task PersistEffortChoiceAsync(string providerName, string workspaceRoot,
      ReasoningEffort? effort)
  {
    ModelChoice? stored = await ReadStoredChoiceAsync(providerName, workspaceRoot)
        .ConfigureAwait(true);
    ModelChoice merged = (stored ?? new ModelChoice()) with { Effort = effort };
    await WriteStoredChoiceAsync(providerName, workspaceRoot, merged).ConfigureAwait(true);
  }

  /// <summary>Reads the persisted sampling knob texts for the Model Settings window's prefill,
  ///     or null when unset (or the store is unavailable, or the payload is corrupt - a failed
  ///     read degrades to unset, never fails the open; named decision, CA1031).</summary>
  private async Task<IReadOnlyDictionary<string, string>?> ReadSamplingPrefsAsync(
      string providerName, string workspaceRoot)
  {
    if (ModelChoices is not { } store)
    {
      return null;
    }

    // Named decision (CA1031): preference reads must not take the shell down.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      Result<IReadOnlyDictionary<string, string>?> read =
          await store.ReadKnobTextsAsync(providerName, workspaceRoot).ConfigureAwait(true);
      return read.IsSuccess ? read.Value : null;
    }
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync($"sampling prefs read failed: {ex.Message}");
      return null;
    }
#pragma warning restore CA1031
  }

  /// <summary>Loads the persisted sampling knob texts for the Model Settings window's prefill
  ///     (null when the shell has no workspace and no tab, or nothing is stored).</summary>
  public Task<IReadOnlyDictionary<string, string>?> ReadSamplingPrefsForSelectedTabAsync() =>
      ModelSettingsScope is { } scope
          ? ReadSamplingPrefsAsync(scope.ProviderName, scope.WorkspaceRoot)
          : Task.FromResult<IReadOnlyDictionary<string, string>?>(null);

  /// <summary>Everything the Model Settings dialog opens on: the selected agent's live session
  ///     when one is open, else the bound workspace's stored preferences for the preferred
  ///     provider. Null when the shell has neither.</summary>
  public async Task<ModelSettingsTarget?> PrepareModelSettingsAsync()
  {
    if (SelectedTab is { } tab && tab.LiveContainer is { } session)
    {
      return await PrepareLiveModelSettingsAsync(tab, session).ConfigureAwait(true);
    }

    if (WorkspaceRoot is not { } root)
    {
      return null;
    }

    string providerName = PreferredProviderId;
    SessionModelPreferences stored = new();
    _ = await RestoreStoredPreferencesAsync(providerName, root, stored).ConfigureAwait(true);
    ModelSectionSeams? section = ModelSectionFor(stored, providerName,
        CheapestEvidenceLoaderFor(_workspaceServices?.Provider, _workspaceServices?.WorkspaceId));
    return new ModelSettingsTarget(stored, providerName, section,
        await ReadSamplingPrefsAsync(providerName, root).ConfigureAwait(true));
  }

  /// <summary>The Model Settings target for an open agent: its live preferences and its
  ///     session's own seams.</summary>
  /// <param name="tab">The selected tab.</param>
  /// <param name="session">The tab's live session.</param>
  private async Task<ModelSettingsTarget?> PrepareLiveModelSettingsAsync(AgentTabViewModel tab,
      AgentSession session)
  {
    if (session.Preferences is not { } preferences)
    {
      return null;
    }

    ModelSectionSeams? section = ModelSectionFor(preferences, session.ProviderName,
        CheapestEvidenceLoaderFor(session.Services, tab.WorkspaceId));
    return new ModelSettingsTarget(preferences, session.ProviderName, section,
        await ReadSamplingPrefsForSelectedTabAsync().ConfigureAwait(true));
  }

  /// <summary>The model section's seams for one preference set, or null when no catalog is
  ///     reachable.</summary>
  /// <param name="preferences">The preferences the section pre-selects from.</param>
  /// <param name="providerName">The provider the settings are keyed by.</param>
  /// <param name="cheapest">The usage evidence the Cheapest sentence is priced at.</param>
  private ModelSectionSeams? ModelSectionFor(SessionModelPreferences preferences,
      string providerName, Func<CancellationToken, Task<CheapestEvidence>>? cheapest) =>
      SelectedTabCatalogLoader is { } loadCatalog
          ? new ModelSectionSeams(loadCatalog, preferences.Entries ?? [], SelectedTabCatalogRefresher,
              preferences.ModelVariant,
              preferences.Retention ?? RetentionPolicy.ZeroDataRetention,
              cheapest, OfferedModelVendors, providerName,
              preferences.ModelListMode ?? ModelListMode.Priority)
          : null;

  /// <summary>The Cheapest sentence's usage evidence for one container: the ledger's
  ///     per-provider report and the workspace's median shape, or null when the container wired
  ///     no usage queries or no workspace id.</summary>
  /// <param name="services">The container the usage queries resolve from.</param>
  /// <param name="workspaceId">The workspace the report is scoped by.</param>
  private static Func<CancellationToken, Task<CheapestEvidence>>? CheapestEvidenceLoaderFor(
      IServiceProvider? services, string? workspaceId)
  {
    IUsageQueries? usage = services?.GetService<IUsageQueries>();
    return usage is null || workspaceId is null
        ? null
        : ct => ReadCheapestEvidenceAsync(usage, workspaceId, ct);
  }

  /// <summary>One container's evidence, read off the UI thread: the workspace's per-provider
  ///     report and its median shape, each absent rather than fatal when its read fails.</summary>
  /// <param name="usage">The usage read model.</param>
  /// <param name="workspaceId">The workspace the report is scoped by.</param>
  /// <param name="ct">The read's cancellation.</param>
  internal static async Task<CheapestEvidence> ReadCheapestEvidenceAsync(IUsageQueries usage,
      string workspaceId, CancellationToken ct)
  {
    Result<ProviderPerformanceReport> report = await usage
        .ProviderPerformanceAsync(ProviderPerformanceRequest.ForWorkspace(workspaceId), ct)
        .ConfigureAwait(false);
    Result<CostShape?> shape = await usage.WorkspaceShapeAsync(ct).ConfigureAwait(false);
    return new CheapestEvidence(report.ValueOrNull, shape.ValueOrNull);
  }


  /// <summary>Counts one session start as in flight (issue #368). Every start claims a slot
  ///     BEFORE its container is built and settles it once the session is attached or disposed,
  ///     so a shutdown can wait for the starts it can see instead of racing them.</summary>
  private void BeginStart()
  {
    lock (_startsGate)
    {
      _startsInFlight++;
    }
  }

  /// <summary>Settles one counted start (issue #368). The last one releases every shutdown
  ///     waiting on <see cref="StartsSettledAsync"/>.</summary>
  private void EndStart()
  {
    TaskCompletionSource? settled;
    lock (_startsGate)
    {
      _startsInFlight--;
      settled = _startsInFlight == 0 ? _startsSettled : null;
      if (settled is not null)
      {
        _startsSettled = null;
      }
    }

    _ = settled?.TrySetResult();
  }

  /// <summary>Completes when no session start is in flight (issue #368): immediately when none
  ///     is, otherwise when the last one settles. A caller about to dispose the containers this
  ///     shell owns awaits this first, because a start holds a host process before any cell
  ///     names it.</summary>
  private Task StartsSettledAsync()
  {
    lock (_startsGate)
    {
      if (_startsInFlight == 0)
      {
        return Task.CompletedTask;
      }

      _startsSettled ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      return _startsSettled.Task;
    }
  }

  /// <summary>Closes a tab: completes EVERY cell's root session gracefully (best effort),
  ///     then removes the tab and disposes every container. Selection falls to the last
  ///     remaining tab; closing the final tab leaves the empty shell with the menu bar.
  ///     <para>Issue #307: a tab holds 1..N agents, so closing it must retire all of them or
  ///     the ones past the primary would keep a live host process with no surface. The tab's
  ///     own rail is disposed here too - it is the tab's, not any cell's (D6).</para></summary>
  public async Task CloseTabAsync(AgentTabViewModel tab)
  {
    ArgumentNullException.ThrowIfNull(tab);
    if (!Tabs.Contains(tab))
    {
      return;
    }

    // Snapshot BEFORE teardown: a cell swap during shutdown must not change what is closed.
    List<AgentCellViewModel> cells = [.. tab.Snapshot()];
    // A DETACHED SESSION IS A HOST PROCESS TOO. A workflow node runs without a card, so the
    // walk below never reaches it - and a tab closed over a live node would leave an agent
    // working with no surface. Stopped first, before the cells, so a node whose turn is still
    // running settles rather than being severed by the container disposal that follows.
    foreach (AgentSessionViewModel detached in tab.DetachedSessions())
    {
      try
      {
        detached.RequestStop();
        await detached.ShutdownAsync().ConfigureAwait(true);
      }
      // Named decision (CA1031): teardown is best effort - a failing persistence write must not
      // keep a closed tab on screen.
#pragma warning disable CA1031 // Do not catch general exception types
      catch { /* teardown never throws */ }
#pragma warning restore CA1031
    }

    foreach (AgentCellViewModel cell in cells)
    {
      // An agent running in its own host owns nothing here (issue #329): there is no session
      // to complete and no container to dispose. Only the poller is ours to stop.
      if (cell.RunsInOwnHost)
      {
        cell.StopFollowing();
        continue;
      }

      // After the guard: a stale double-close must not detach a NEWER watchdog bound to
      // the same root id (a closed session becomes resumable, so the id can be live again).
      _sessionClosed?.Invoke(cell.RootId);

      // Named decision (CA1031): teardown is best effort — a failing persistence
      // write must not prevent the tab from closing.
      try
      {
        await cell.ViewModel.ShutdownAsync();
      }
#pragma warning disable CA1031 // Do not catch general exception types
      catch { /* teardown never throws */ }
#pragma warning restore CA1031
    }

    tab.DetachBranchWatcher();
    tab.DetachAgentCells();
    tab.DetachSessionFacts();
    // Issue #307 D6: the rail belongs to the tab, so the tab's close is what stops its
    // pollers. A cell's shutdown deliberately leaves a SHARED rail running.
    WorkspaceView view = tab.Workbench.SelectedView;
    tab.Workbench.Dispose();
    _ = Tabs.Remove(tab);
    SelectedTab = Tabs.LastOrDefault();
    // THE WORKSPACE'S VIEWS OUTLIVE ITS AGENTS: with the last tab gone the window goes back to
    // the workspace's own services rather than holding a disposed workbench, on the view the
    // closed tab was showing.
    if (Tabs.Count == 0 && !_shuttingDown)
    {
      RestoreWorkspaceView(view);
    }

    foreach (AgentCellViewModel cell in cells)
    {
      if (cell.Container is { } container)
      {
        cell.RetireContainer();
        // ONE DISPOSAL PER SESSION (issue #368): a start that outlived the shutdown disposes
        // its own container, and this walk reaches the same session through its tab.
        _ = await container.TryDisposeContainerAsync().ConfigureAwait(true);
      }
    }
  }

  /// <summary>Closes ONE session by root id (issue #301 D4): a session whose work is over is
  ///     retired, and its card stays in the grid as the record of what ran.
  ///     <para>DISTINCT FROM <see cref="CloseTabAsync"/>: a tab is the WORKSPACE and holds
  ///     1..N agents, so closing one session must not close its siblings or the rail. The cell
  ///     is marked finished and its container disposed; the tab survives.</para>
  ///     <para>THE WHOLE TAB CLOSES ONLY WHEN THAT SESSION IS ITS LAST ONE (issue #332). Before
  ///     every start appended, cell zero WAS the tab, so closing it closed the tab. Now a tab's
  ///     cells are all ordinary agents and the first one finishing is the ordinary case: the
  ///     card is kept and the tab lives on. With nothing left to show, closing the tab is the
  ///     honest outcome.</para>
  ///     <para>Best effort: the transcript is already persisted, so a teardown fault must not
  ///     stop the chain from advancing. Must run on the UI thread.</para></summary>
  /// <summary>Finds the open session with this root id, across every tab and cell, or null when
  ///     it is not open in this shell (issue #323).
  ///     <para>THE HOST PORTS NEED THIS AND NOTHING ELSE: root supervision nudges a session's
  ///     inbox and parks its chain, and both are reached through the session object the shell
  ///     already holds. Exposed as a lookup rather than as two more host delegates because the
  ///     two acts share the one resolution, and a second lookup could answer differently.</para>
  ///     <para>A closed session answers null, which is the honest answer the nudge path turns
  ///     into 'not delivered' - a message to nobody must not consume the wrap-up budget.</para></summary>
  /// <param name="rootId">The session to find.</param>
  public AgentSession? SessionFor(AgentId rootId) => Tabs
      .SelectMany(t => t.Snapshot())
      .FirstOrDefault(c => c.RootId == rootId)?.Container;

  public async Task CloseSessionAsync(AgentId rootId)
  {
    AgentTabViewModel? tab = Tabs.FirstOrDefault(t => t.FindCell(rootId) is not null);
    if (tab is null)
    {
      return; // already gone: the advance has nothing left to retire
    }

    // THE TAB CLOSES ONLY WHEN NOTHING WOULD BE LEFT (issue #332). Cells are all ordinary
    // agents now, so the first one finishing is the ordinary case: its card stays as the record
    // of what ran and the tab lives on. Closing on cell zero - which is what the pre-#332 code
    // did - would destroy every card in the grid the moment the tab's first agent finished,
    // including the ones D7 keeps so the work can be read.
    if (tab.Snapshot().Length <= 1)
    {
      await CloseTabAsync(tab).ConfigureAwait(true);
      return;
    }

    AgentCellViewModel? cell = tab.FindCell(rootId);
    if (cell is null)
    {
      return;
    }

    // An agent running in its own host has no session here to complete (issue #329): its run
    // belongs to that host, which retires it. The card stays as a record of what ran.
    if (cell.RunsInOwnHost)
    {
      cell.MarkFinished();
      return;
    }

    _sessionClosed?.Invoke(rootId);
#pragma warning disable CA1031 // Named decision: teardown is best effort, like CloseTabAsync.
    try
    {
      await cell.ViewModel.ShutdownAsync().ConfigureAwait(true);
    }
    catch
    {
      // Swallowed deliberately: see the named decision above.
    }
#pragma warning restore CA1031

    // The card stays in the grid (D7: position carries meaning) and its container is disposed
    // so the host process dies with it. THE CELL STOPS NAMING IT (issue #332): the tab's own
    // Container resolves through the cells, so a card left holding a disposed provider would
    // hand every later caller a dead session - and the tab re-raises the surfaces that resolve
    // through the cell it just retired.
    AgentSession? container = cell.Container;
    tab.RetireCell(cell);
    if (container is not null)
    {
      _ = await container.TryDisposeContainerAsync().ConfigureAwait(true);
    }
  }

  /// <summary>Synchronous fire-and-forget close used by the tab header's close button.
  ///     Teardown errors are swallowed inside <see cref="CloseTabAsync"/>.</summary>
  public void CloseTab(AgentTabViewModel tab) => _ = CloseTabAsync(tab);

  /// <summary>Shuts the WHOLE app down (issue #274): every open tab's session is stopped
  ///     and every session container is disposed, which is what kills the processes those
  ///     sessions own - the conversation host, the computer-use broker, MCP stdio servers,
  ///     and any exec-spawned tree still alive.
  ///     <para>WHY THIS EXISTS. Closing the window used to run only the graceful session
  ///     completion pass; container disposal lived in the TAB-close paths, so the app
  ///     exited with its containers undisposed and every host process survived it.
  ///     <see cref="RemoteHostSupervisor.DisposeAsync"/> never ran.</para>
  ///     <para>CLOSING IS A DECISION TO KILL EVERYTHING (the user's ruling on #274): an
  ///     in-flight turn is INTERRUPTED rather than awaited, because a close that waits on a
  ///     long turn reads as a hang. The transcript up to the last safe point is already
  ///     persisted, and the root row is still completed gracefully, so the conversation
  ///     stays resumable from the Sessions catalog.</para>
  ///     <para>NO START OUTLIVES THE SHUTDOWN (issue #368). A session start owns a host process
  ///     from the moment its container exists, which is BEFORE any cell names it: a chain step
  ///     or a model's launch builds its container off the UI thread while this walk is already
  ///     running. The walk therefore marks the shell closing, waits for every counted start to
  ///     settle, and only then disposes the tabs - so 'shutdown returned' means no host this
  ///     shell started is still alive. A start that finishes after the mark disposes its own
  ///     session instead of appending a cell into a shell nobody will walk again.</para>
  ///     <para>Best effort per tab, matching every other teardown path: one session's
  ///     failure must never leave the others running. Must run on the UI thread.</para></summary>
  public Task ShutdownAllAsync()
  {
    // ONE TEARDOWN PER SHELL: a second request while the first runs is the same request, so it
    // awaits the walk already in flight instead of walking a half-emptied tab list again.
    _shutdownTask ??= ShutdownTabsAsync();
    return _shutdownTask;
  }

  /// <summary>The walk <see cref="ShutdownAllAsync"/> and <see cref="CloseWorkspaceCommand"/>
  ///     share: closes every tab, which completes each session and disposes each container.</summary>
  private async Task ShutdownTabsAsync()
  {
    _shuttingDown = true;
    await StartsSettledAsync().ConfigureAwait(true);

    List<AgentTabViewModel> tabs = [.. Tabs];
    foreach (AgentTabViewModel tab in tabs)
    {
      // Stop the turn FIRST: the container disposal below tears down the transport the
      // turn is streaming over, and an interrupted turn settles cleanly where a severed
      // one would fault. RequestStop is a no-op when the tab is idle.
      try
      {
        tab.ViewModel.RequestStop();
      }
#pragma warning disable CA1031 // Named decision: teardown is best effort, like CloseTabAsync.
      catch
#pragma warning restore CA1031
      {
        // Swallowed deliberately: see the named decision above.
      }

      // The tab-close path already owns 'complete the session, dispose the container'.
      // Reusing it means app shutdown and tab close can never drift apart.
      await CloseTabAsync(tab).ConfigureAwait(true);
    }

    // THE WORKSPACE UI'S BACKGROUND AGENTS AND WORKFLOW HOST DIE WITH THE WINDOW: each is a
    // host process this shell started, and a shutdown that left them running would outlive the
    // window that opened them.
    await ShutdownWorkspaceUiHostAsync().ConfigureAwait(true);

    // THE WORKSPACE'S OWN SERVICES DIE WITH THE WORKSPACE: the change signal's connection and
    // the MCP pool belong to this window, and a shutdown that left them running would outlive
    // the window that started them.
    Workbench?.Dispose();
    if (!ReferenceEquals(_workspaceWorkbench, Workbench))
    {
      _workspaceWorkbench?.Dispose();
    }

    _workspaceWorkbench = null;
    Workbench = null;
    if (_workspaceServices is { } workspaceServices)
    {
      _workspaceServices = null;
      try
      {
        await workspaceServices.DisposeAsync().ConfigureAwait(true);
      }
#pragma warning disable CA1031 // Named decision: teardown is best effort, like the tab loop above.
      catch
#pragma warning restore CA1031
      {
        // Swallowed deliberately: see the named decision above.
      }
    }

    // THE WORKSPACE'S UI DIES WITH THE WORKSPACE. Its listener, its compiler and the server
    // process that hosts them belong to this window, so a shutdown that left them running
    // would outlive the app that started them.
    if (WorkspaceUi is { } ui)
    {
      try
      {
        await ui.DisposeAsync().ConfigureAwait(true);
      }
#pragma warning disable CA1031 // Named decision: teardown is best effort, like the tab loop above.
      catch
#pragma warning restore CA1031
      {
        // Swallowed deliberately: see the named decision above.
      }
    }
  }

  /// <summary>Closes the workspace this shell is bound to: the same teardown as
  ///     <see cref="ShutdownAllAsync"/>, then <see cref="WorkspaceClosed"/>. The process keeps
  ///     running, so a host that shows a launcher again can do so.
  ///     <para>A second request while the first runs is the same request: both await the one
  ///     teardown, and the event is raised once.</para></summary>
  private Task CloseWorkspaceAsync() =>
      _closeWorkspaceTask ??= CloseWorkspaceCoreAsync();

  /// <summary>Opens the close-workspace confirmation. Nothing is torn down until the
  ///     confirmation's own button runs <see cref="CloseWorkspaceCommand"/>.</summary>
  private void RequestCloseWorkspace()
  {
    if (HasWorkspace)
    {
      IsCloseWorkspaceConfirmOpen = true;
    }
  }

  /// <summary>The close-workspace walk: the teardown, then the one notification that it is
  ///     over. Reached once per shell, because every later request awaits this same task.</summary>
  private async Task CloseWorkspaceCoreAsync()
  {
    IsCloseWorkspaceConfirmOpen = false;
    await ShutdownAllAsync().ConfigureAwait(true);
    WorkspaceClosed?.Invoke(this, EventArgs.Empty);
  }

  /// <summary>Single-session convenience: a shell whose only tab opens over a
  ///     pre-built session (used by hosts/tests that compose the session themselves).</summary>
  public static async Task<MainViewModel> ForPrebuiltSessionAsync(AgentSession session,
      Func<UiStreamEvent, Task>? uiStreamSink = null, MainViewModelOptions? options = null)
  {
    ArgumentNullException.ThrowIfNull(session);
    ProviderOption option = new(session.ProviderName, Providers.DisplayName(session.ProviderName));
    MainViewModel vm = new(
        (_, _) => Task.FromResult(Result.Success(session)),
        new MainViewModelOptions
        {
          AvailableProviders = [option],
          PreferredProviderId = session.ProviderName,
          UiStreamSink = uiStreamSink,
          UiMarshal = options?.UiMarshal,
          LanguageInstaller = options?.LanguageInstaller,
          WorkspaceRoot = options?.WorkspaceRoot,
          WorkspaceServicesFactory = options?.WorkspaceServicesFactory,
        });
    Result<AgentTabViewModel> opened = await vm.OpenAgentAsync(session.WorkspaceRoot, session.ProviderName);
    return !opened.IsSuccess
        ? throw new InvalidOperationException($"prebuilt session failed to open: [{opened.Error.Code}] {opened.Error.Message}")
        : vm;
  }
}
