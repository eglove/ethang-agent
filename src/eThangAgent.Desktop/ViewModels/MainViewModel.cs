using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eThangAgent.Agent.Application;
using eThangAgent.Agent.Application.Sessions;
using eThangAgent.AgentDomain;
using eThangAgent.Cloudflare.ACL;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.Streaming;
using eThangAgent.ModelDomain;
using eThangAgent.OpenRouter.ACL;
using eThangAgent.PlanDomain;
using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;
using eThangAgent.StateDomain;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain;
using eThangAgent.ToolDomain.Mcp;
using eThangAgent.Transport.ACL;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop.ViewModels;

internal delegate Task<Result<string>> TurnRunner(
    SendMessageCommand command,
    CancellationToken ct,
    TurnCallbacks? callbacks,
    Action<string>? onNotice = null);

/// <summary>Session creation WITH a conversation seed (issue #234): the compaction handoff
///     seeds the new session with its summary, so the seeded shape needs its own seam — the
///     plain creation delegate cannot express it. A host that supplies only the plain
///     delegate keeps every other path working and reports the seeded launch as
///     unavailable, which is honest: it has no store to seed.
///     <para>THE CHAIN CONTRACT RIDES THE SAME SEAM (issue #311) because it is the same
///     launch: a chain step's session is seeded with the brief AND told, in its system prompt,
///     which step it is. Two delegates would let a caller seed one and forget the other,
///     producing a session that has the instructions and not the identity. Null means 'not a
///     chain step', which is the ordinary launch.</para></summary>
internal delegate Task<Result<AgentSession>> SeededSessionCreator(
    string workspaceRoot,
    string providerName,
    IReadOnlyList<Message>? seed,
    ChainContract? chainContract,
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

  /// <summary>Whether a compaction hands off to a new session (issue #234), as loaded from
  ///     the preference store at startup — the settings modal's prefill. Null means unset,
  ///     which is OFF (the shipped default). The composition reads the LIVE preference at
  ///     every compaction; this only seeds the checkbox.</summary>
  public bool? CompactionHandoff { get; init; }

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
  public Func<string, string?, string?, Uri?, CancellationToken, Task<Result<ProviderProbeResult>>>?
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

  /// <summary>Session creation that can SEED the new conversation (issue #234): the
  ///     compaction handoff seeds the new session with its summary. Null falls back to the
  ///     plain creation delegate with no seed, which serves every non-handoff path; a
  ///     handoff then reports the seeded launch as unavailable instead of silently
  ///     dropping the summary it exists to carry.</summary>
  public SeededSessionCreator? SeededSessionCreator { get; init; }

  /// <summary>Reopens a persisted session by id (test seam). Null falls back to the session
  ///     factory's own resume, which is the production path; a host that composed its sessions
  ///     itself has no factory and reports resume as unavailable.</summary>
  public Func<AgentId, Task<Result<AgentSession>>>? ResumeSessionCreator { get; init; }

  /// <summary>The mechanical advance (issue #301 D1/D2): answers the advance service for one
  ///     SESSION, or null when that session's container wired no chain machinery. Null (tests,
  ///     headless hosts) means no chain is ever advanced and the shell behaves exactly as
  ///     before.
  ///     <para>WHY PER SESSION AND NOT PER WORKSPACE PATH: the chain store is bound to a
  ///     workspace at construction and lives in the session's own container, so the session IS
  ///     the key. A path-keyed factory would have to re-derive the container it already has.</para></summary>
  public Func<AgentSession, ChainAdvanceService?>? ChainAdvance { get; init; }

  /// <summary>The process's watchdog loop, so root supervision attaches to the loop the shell
  ///     already runs rather than starting a second timer (issue #323). Null (tests, headless
  ///     hosts): a chain step is launched but never supervised, exactly as before.</summary>
  public WatchdogLoop? WatchdogLoop { get; init; }

  /// <summary>The idle threshold and wrap-up budget root supervision reads (issue #323), from the
  ///     same configured knobs the child ladder uses.</summary>
  public WatchdogPolicy? WatchdogPolicy { get; init; }

  /// <summary>Replaces the container's language-server installer for every surface this shell
  ///     builds — the session's per-workspace prompt and the language-servers page both read it,
  ///     so one install action drives both. Null (production) uses the container's own
  ///     registration.</summary>
  public ILanguageServerInstaller? LanguageInstaller { get; init; }
}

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

  /// <summary>The per-session advance service (issue #301). Null: no chain is advanced.</summary>
  private readonly Func<AgentSession, ChainAdvanceService?>? _chainAdvance;

  /// <summary>The process's watchdog loop (issue #323): the same loop that already ticks every
  ///     session's child watchdog. Root supervision attaches HERE rather than starting a second
  ///     timer, so one configured tick interval governs both. Null (tests, headless hosts): no
  ///     root supervision is attached and nothing is nudged or parked.</summary>
  private readonly WatchdogLoop? _watchdogLoop;

  /// <summary>The idle threshold and wrap-up budget root supervision reads (issue #323). The same
  ///     policy the child ladder uses, so one configured knob governs both.</summary>
  private readonly WatchdogPolicy? _watchdogPolicy;

  /// <summary>The root watchdogs attached to this shell's chain-step sessions, by session id,
  ///     so a closed tab's watchdog can be detached from the loop (issue #323). A detached
  ///     watchdog is a supervisor holding a session that no longer exists.</summary>
  private readonly Dictionary<AgentId, RootSessionWatchdog> _rootWatchdogs = [];

  /// <summary>Factory rebound via <see cref="AgentSessionFactory.WithSettings"/> when
  ///     saved keys change; the creation delegate always reads the current instance.</summary>
  private AgentSessionFactory? _sessionFactory;

  /// <summary>Lists resumable sessions for the Sessions dialog (null when the host
  ///     has no shared store — the dialog then reports the catalog unavailable).</summary>
  private readonly SessionCatalogQueryHandler? _sessionCatalog;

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

  /// <summary>True when this shell is bound to a workspace: what enables the rail's New Agent
  ///     entry, and what the empty state and the window title name.</summary>
  public bool HasWorkspace => WorkspaceRoot is not null;

  /// <summary>The window title: the app name alone for an unbound shell, and the app name
  ///     followed by the workspace's folder name for a bound one.</summary>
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
      return "eThang Agent — " + (name.Length > 0 ? name : WorkspaceRoot);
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


  public bool HasTabs => Tabs.Count > 0;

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
  public Func<string, string?, string?, Uri?, CancellationToken, Task<Result<ProviderProbeResult>>>?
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

  /// <summary>The default sub-agent model the settings modal prefills (null when
  ///     unset — spawns must then pass a model explicitly).</summary>
  public string? ConfiguredDefaultModel => _settings?.SubAgents.DefaultModel;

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

  public bool ConfiguredComputerUse => _settings?.ComputerUse ?? false;

  /// <summary>The compaction-handoff choice the settings modal prefills (issue #234).
  ///     Read from the STORE, not from <see cref="_settings"/>: the handoff is a live
  ///     preference the composition reads at every compaction, not a container-build
  ///     setting, so it has no place in the settings snapshot. Off when unset — the
  ///     shipped default. Loaded at construction and updated on save.</summary>
  public bool ConfiguredCompactionHandoff { get; private set; }

  /// <summary>The commit style the settings modal prefills; the stored choice, or the
  ///     Conventional default when none is stored (matching the tool-side default).
  ///     Loaded from preferences at construction; updated when settings save.</summary>
  public CommitStyle ConfiguredCommitStyle { get; private set; }

  /// <summary>The window's '+' control: starts one more agent in the bound workspace. Disabled
  ///     while no workspace is bound, no provider is configured, or an open is in flight.</summary>
  public IAsyncRelayCommand AddAgentCommand { get; }

  /// <summary>Why the last '+' click started nothing, or null when it started an agent. A
  ///     refused click appends no card, so the reason renders beside the control rather than
  ///     in a transcript that does not exist yet.</summary>
  [ObservableProperty]
  public partial string? AddAgentNotice { get; private set; }

  /// <summary>Whether the window renders the '+' refusal.</summary>
  public bool HasAddAgentNotice => !string.IsNullOrWhiteSpace(AddAgentNotice);

  /// <summary>Re-raises the derived visibility flag when the refusal moves.</summary>
  /// <param name="value">The notice just assigned.</param>
  partial void OnAddAgentNoticeChanged(string? value) => OnPropertyChanged(nameof(HasAddAgentNotice));

  public IRelayCommand OpenSessionsCommand { get; }

  public IRelayCommand OpenSettingsCommand { get; }

  /// <summary>The rail's workspace settings entry: opens the window that edits the session
  ///     files, skill directories and trusted directories of the workspace this shell is bound
  ///     to. Disabled while no workspace is bound, because there is nothing to describe.</summary>
  public IRelayCommand OpenWorkspaceSettingsCommand { get; }

  /// <summary>The rail's close-workspace entry: tears every agent down and reports the teardown
  ///     finished through <see cref="WorkspaceClosed"/>, leaving the process alive. Disabled while
  ///     no workspace is bound, because there is nothing to close.</summary>
  public IAsyncRelayCommand CloseWorkspaceCommand { get; }

  public IRelayCommand ChooseModelSettingsCommand { get; }

  public IRelayCommand OpenMcpServersCommand { get; }

  /// <summary>Raised when the shell wants the Sessions dialog shown.</summary>
  public event EventHandler? SessionsRequested;

  /// <summary>Raised when the shell wants the settings modal shown.</summary>
  public event EventHandler? SettingsRequested;

  /// <summary>Raised when the shell wants the workspace settings window shown.</summary>
  public event EventHandler? WorkspaceSettingsRequested;

  /// <summary>Raised once every agent this shell opened has been torn down and every host
  ///     process it started has been stopped. The process stays alive: a host that returns to a
  ///     launcher reacts to this, and only the window's own close ends the process.</summary>
  public event EventHandler? WorkspaceClosed;

  /// <summary>Raised when the shell wants the selected tab's Model Settings window shown.</summary>
  public event EventHandler? ModelSettingsRequested;

  /// <summary>Raised when the shell wants the MCP servers dialog shown (issue #106).</summary>
  public event EventHandler? McpServersRequested;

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
    WorkspaceRoot = NormalizeBoundRoot(options);
    SeedSettingsPrefills(options);
    _streamSink = options?.UiStreamSink;
    _uiMarshal = ResolveUiMarshal(options);
    _languageInstaller = ResolveLanguageInstaller(options);
    _settings = options?.Settings;
    _sessionOpened = options?.SessionOpened;
    _sessionClosed = options?.SessionClosed;
    _chainAdvance = options?.ChainAdvance;
    SeedWatchdogSeams(options, out _watchdogLoop, out _watchdogPolicy);
    _sessionFactory = options?.SessionFactory;
    _keyProtector = options?.ApiKeyProtector;
    ProviderProbe = ProbeFrom(options);
    ProviderSignInFactory = SignInFactoryFrom(options);
    _sessionCatalog = options?.SessionCatalog;
    _createSession = CreateSessionDelegate(createSession);
    _createSeededSession = SeededDelegate(options, createSession);
    _resumeSession = ResolveResumeDelegate(options);

    // Commands exist before the observable properties: setting those raises the
    // changed hooks, which requery command availability.
    AddAgentCommand = CreateAddAgentCommand();
    OpenSessionsCommand = CreateOpenSessionsCommand();
    OpenSettingsCommand = CreateOpenSettingsCommand();
    OpenWorkspaceSettingsCommand = CreateOpenWorkspaceSettingsCommand();
    CloseWorkspaceCommand = new AsyncRelayCommand(CloseWorkspaceAsync, () => HasWorkspace);
    ChooseModelSettingsCommand = CreateChooseModelSettingsCommand();
    OpenMcpServersCommand = CreateOpenMcpServersCommand();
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
  private static Func<string, string?, string?, Uri?, CancellationToken, Task<Result<ProviderProbeResult>>>?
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
  ///     default the tool side uses) and the compaction-handoff choice (off when unset, the
  ///     shipped default).</summary>
  private void SeedSettingsPrefills(MainViewModelOptions? options)
  {
    ConfiguredCommitStyle = options?.CommitStyle ?? CommitStyle.Conventional;
    ConfiguredCompactionHandoff = options?.CompactionHandoff ?? false;
  }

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
              : (root, provider, seed, chainContract, anchorRoot) =>
                  _sessionFactory!.CreateAsync(root, provider, seed, chainContract, anchorRoot, default));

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

  private RelayCommand CreateOpenSettingsCommand() => new(
      () => SettingsRequested?.Invoke(this, EventArgs.Empty));

  /// <summary>The workspace settings entry: gated on a bound workspace, since every list it
  ///     edits is scoped to one.</summary>
  private RelayCommand CreateOpenWorkspaceSettingsCommand() => new(
      () => WorkspaceSettingsRequested?.Invoke(this, EventArgs.Empty),
      () => HasWorkspace);

  /// <summary>The Model entry: gated on a selected tab (every provider has a picker).</summary>
  private RelayCommand CreateChooseModelSettingsCommand() => new(
      () => ModelSettingsRequested?.Invoke(this, EventArgs.Empty),
      () => HasSelectedTab);

  /// <summary>The MCP entry: gated on a selected tab (the dialog is per session).</summary>
  private RelayCommand CreateOpenMcpServersCommand() => new(
      () => McpServersRequested?.Invoke(this, EventArgs.Empty),
      () => HasSelectedTab);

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
    ChooseModelSettingsCommand.NotifyCanExecuteChanged();
    OpenMcpServersCommand.NotifyCanExecuteChanged();

    // Keep-alive tabs: every open tab's view stays built; IsSelected toggles the
    // visibility of exactly one. A null selection hides all.
    foreach (AgentTabViewModel tab in Tabs)
    {
      tab.IsSelected = ReferenceEquals(tab, value);
    }
  }

  private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
  {
    OnPropertyChanged(nameof(HasTabs));
    if (SelectedTab is not null && !Tabs.Contains(SelectedTab))
    {
      SelectedTab = null;
    }
  }

  /// <summary>Menu-bar entry point: raises the settings request. The view shows the
  ///     settings modal and calls <see cref="ApplySettingsAsync"/> with the result.</summary>
  public void RequestOpenSettings() => SettingsRequested?.Invoke(this, EventArgs.Empty);

  /// <summary>The selected tab's workspace key, captured when the settings modal opens
  ///     so the confirmed compaction choice lands on the right (provider, workspace).</summary>
  private string? _compactionWorkspaceKey;

  /// <summary>Builds the compaction-model picker rows for the selected tab: Automatic
  ///     plus the session provider's catalog ids. Empty catalog → Automatic only.</summary>
  public async Task<IReadOnlyList<CompactionModelOption>> GetCompactionOptionsAsync()
  {
    List<CompactionModelOption> options = [CompactionModelOption.Automatic];
    _compactionWorkspaceKey = SelectedTab?.Container.WorkspaceRoot;
    if (_settings is not null && _compactionWorkspaceKey is not null && AppPreferences is not null)
    {
      string? preferred = await AppPreferences.GetAsync(
          CompactionModelResolver.PreferenceKey(PreferredProviderId, _compactionWorkspaceKey));
      if (!string.IsNullOrWhiteSpace(preferred))
      {
        options.Add(new CompactionModelOption(preferred, preferred));
      }
    }

    return options;
  }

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

  /// <summary>The currently-selected compaction model row for the modal's prefill.</summary>
  public Task<CompactionModelOption?> GetSelectedCompactionModelAsync()
  {
    string? preferred = _compactionWorkspaceKey is null || AppPreferences is null
        ? null
        : AppPreferences.GetAsync(CompactionModelResolver.PreferenceKey(PreferredProviderId, _compactionWorkspaceKey)).GetAwaiter().GetResult();
    return Task.FromResult(preferred is null ? null : new CompactionModelOption(preferred, preferred));
  }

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

      return vendors;
    }
  }

  /// <summary>Loads one vendor's catalog for the model picker, or null when no tab is
  ///     selected. The loader escapes collection evaluation in the picker's view-model, which
  ///     runs it off the UI thread.
  ///     <para>A VENDOR WITH NO TRANSPORT IS A NAMED FAILURE, not an exception: the picker
  ///     states that vendor's failure and keeps the other vendor's rows.</para></summary>
  public Func<string, CancellationToken, Task<Result<IReadOnlyList<ModelProviderEntry>>>>? SelectedTabCatalogLoader
  {
    get
    {
      AgentTabViewModel? tab = SelectedTab;
      return tab is null
          ? null
          : (vendor, ct) => ReadCatalogAsync(tab, vendor, ct);
    }
  }


  /// <summary>Joins source revalidation for one vendor, for the selected tab's settings
  ///     dialog.</summary>
  public Func<string, CancellationToken, Task<Result<IReadOnlyList<ModelProviderEntry>>>>? SelectedTabCatalogRefresher
  {
    get
    {
      AgentTabViewModel? tab = SelectedTab;
      return tab is null
          ? null
          : (vendor, ct) => RefreshCatalogAsync(tab, vendor, ct);
    }
  }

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

  /// <summary>Applies a picker choice to the selected tab and persists it per
  ///     workspace + provider (best effort — the same named decision as the other
  ///     preferences). There is no 'no model' value: the picker cannot empty the list and
  ///     <c>ModelSelection.Create</c> refuses an empty one, so every call states a selection.
  ///     <para>THE CHOICE PERSISTS TOGETHER: a list without its routing variant and retention
  ///     tier is half a decision, so the stored value carries all three and a later open
  ///     restores all three.</para>
  ///     </summary>
  /// <param name="entries">The ordered model+vendor list to serve: entry 1 runs, the rest are
  ///     the ordered backups. Never empty - a session with no model has nothing to serve.</param>
  /// <param name="variant">The routing variant, or null for the provider's own routing.</param>
  /// <param name="retention">The retention tier to enforce, or null to keep the session's
  ///     current tier.</param>
  public async Task ApplyModelChoiceAsync(IReadOnlyList<ModelSelectionEntry> entries,
      ModelVariant? variant = null, RetentionPolicy? retention = null)
  {
    ArgumentNullException.ThrowIfNull(entries);
    AgentTabViewModel? tab = SelectedTab;
    if (tab is null)
    {
      return;
    }

    tab.ViewModel.ApplyModelChoice(entries, variant, retention);
    await PersistModelChoiceAsync(tab.ProviderName, tab.WorkspaceRoot,
        entries, variant, retention);
  }

  /// <summary>Applies a choice stated as bare model ids, with every entry naming no vendor so
  ///     the session's own binding serves them.</summary>
  /// <param name="modelIds">The ordered model ids to serve.</param>
  /// <param name="variant">The routing variant, or null for the provider's own routing.</param>
  /// <param name="retention">The retention tier to enforce, or null to keep the session's
  ///     current tier.</param>
  public Task ApplyModelChoiceAsync(IReadOnlyList<string> modelIds, ModelVariant? variant = null,
      RetentionPolicy? retention = null)
      => ApplyModelChoiceAsync([.. modelIds.Select(id => new ModelSelectionEntry(id))], variant,
          retention);

  /// <summary>Applies an effort-picker choice to the selected tab and persists it per
  ///     workspace + provider (best effort — the same named decision as the other
  ///     preferences). Null means the model default and clears the persisted
  ///     preference, so future opens of the same directory start on the provider's
  ///     own reasoning behavior.</summary>
  public async Task ApplyEffortChoiceAsync(ReasoningEffort? effort)
  {
    AgentTabViewModel? tab = SelectedTab;
    if (tab is null)
    {
      return;
    }

    tab.ViewModel.ApplyEffortChoice(effort);
    await PersistEffortChoiceAsync(tab.ProviderName, tab.WorkspaceRoot, effort);
  }

  /// <summary>Applies a Model Settings save to the selected tab and persists it
  ///     per workspace + provider (best effort — the same named decision as the
  ///     other preferences): the knob texts under the sampling_prefs key, the
  ///     serialized OpenRouter settings under the provider_settings key (null
  ///     deletes — an unset value never lingers), and the effort choice under
  ///     the SAME effort_choice key the effort picker uses (a saved Model
  ///     default deletes — a stored level must never outlive an explicit
  ///     Model default save and silently win on reopen). The typed values are
  ///     already on the session's live preferences through the session
  ///     view-model's apply.
  ///     </summary>
  public async Task ApplySamplingSettingsAsync(ModelSettingsSnapshot snapshot)
  {
    ArgumentNullException.ThrowIfNull(snapshot);
    AgentTabViewModel? tab = SelectedTab;
    if (tab is null)
    {
      return;
    }

    tab.ViewModel.ApplySamplingSettings(snapshot.Preferences);
    string providerName = tab.ProviderName;
    string workspaceRoot = tab.WorkspaceRoot;
    // The embedded model section rides the same save: Unchanged leaves the
    // session's model choice (and its persisted preference) untouched; Auto
    // clears it (automatic resolution applies from the next turn); Pinned pins
    // the chosen id. Same apply + per-workspace persistence the old picker used.
    if (snapshot.Model is { Kind: ModelChoiceKind.Pinned } model)
    {
      tab.ViewModel.ApplyModelChoice(model.Entries, model.Variant, model.Retention);
      await PersistModelChoiceAsync(providerName, workspaceRoot, model.Entries, model.Variant,
          model.Retention);
    }

    await PersistEffortChoiceAsync(providerName, workspaceRoot, snapshot.Preferences.ReasoningEffort);
    // Every knob unset means the whole preference is unset: delete the key instead
    // of persisting an empty map (matching the documented null-deletes contract;
    // the restore path already treats a missing key as unset). An all-whitespace
    // map serializes to entries whose values are empty strings — still unset.
    bool allUnset = snapshot.KnobTexts.Count == 0
        || snapshot.KnobTexts.Values.All(value => value.Length == 0);
    string? knobPayload = allUnset ? null : JsonSerializer.Serialize(snapshot.KnobTexts);
    await PersistSamplingPrefsAsync(providerName, workspaceRoot, knobPayload);
    await PersistProviderSettingsAsync(providerName, workspaceRoot, snapshot.ProviderSettingsJson);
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
    ConfiguredCompactionHandoff = update.CompactionHandoff;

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
            persisted.CloudflareGatewayId);
    _sessionFactory = _sessionFactory?.WithSettings(_settings);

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
  /// <param name="vendor">The vendor to read.</param>
  /// <param name="accountId">The Cloudflare account id, or null for a vendor that needs none.
  /// </param>
  /// <param name="apiToken">The Cloudflare API token, or null for a vendor that needs none.
  /// </param>
  /// <param name="openRouterBaseUrl">The OpenRouter host to read, or null for the default.
  /// </param>
  /// <param name="ct">Cancellation.</param>
  public async Task<Result<ProviderProbeResult>> ProbeProviderAsync(string vendor, string? accountId,
      string? apiToken, Uri? openRouterBaseUrl, CancellationToken ct = default)
  {
    if (ProviderProbe is not { } probe)
    {
      return Result.Failure<ProviderProbeResult>(new DomainError("ProbeUnavailable",
          "this host has no catalog probe wired, so a credential cannot be tested here."));
    }

    Result<ProviderProbeResult> pulled = await probe(vendor, accountId, apiToken,
        openRouterBaseUrl, ct).ConfigureAwait(true);
    if (!pulled.IsSuccess)
    {
      return pulled;
    }

    PushLiveCredential(vendor, accountId, apiToken);
    await AdoptPulledCatalogAsync(vendor, pulled.Value.Entries, ct).ConfigureAwait(true);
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
          Normalize(update.DefaultModelText),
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
        Cloudflare: BindCloudflare(update));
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
    // Trusted directories (issue #96) are WORKSPACE-scoped: an approval says 'in THIS
    // workspace the agent may reach this external root', and a global list would widen
    // every other workspace's reach the moment one approves something.
    await PersistTrustedDirectoriesAsync(TrustedDirectoryPreferences.WorkspaceKey(root.Value),
        save.TrustedDirectories);

    return Result.Success(true);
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
            new AppendOptions(Supersedes: false)).ConfigureAwait(true);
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

  /// <summary>Starts a NEW session in <paramref name="tab"/>'s workspace, IN PLACE (issue
  ///     #234): the tab is not added beside the old one — its session is replaced, so the
  ///     user sees one tab whose conversation restarted and whose status bar names a new
  ///     session id. The old session closes gracefully first (Completed, so the Sessions
  ///     dialog can resume it) and its container is disposed; its host process dies with it.
  ///     <para>REFUSE-WHEN-BUSY: a turn in flight is a refusal, not a race. Replacing a
  ///     session mid-turn would dispose the container under the running turn, and the
  ///     transcript the user is reading would be destroyed while the model was still
  ///     producing it.</para>
  ///     <para><paramref name="handoffSummary"/> seeds the new conversation (the compaction
  ///     handoff); <paramref name="prompt"/> is its first turn — EMPTY means seed-only, no
  ///     turn is fired (a handoff continues from the summary, it does not re-ask).</para>
  ///     <para>Must run on the UI thread: it mutates <see cref="Tabs"/>.</para></summary>
  public Task<Result<AgentTabViewModel>> StartNewSessionAsync(AgentTabViewModel tab,
      string? prompt, string? handoffSummary = null)
    => StartNewSessionAsync(tab, prompt, SessionHandoffSeed.Build(handoffSummary));

  /// <summary>The same start, seeded with an ALREADY-BUILT message list (issue
  ///     #302). A chain brief is rendered from the records, so it arrives as messages rather
  ///     than as a summary string — flattening it back to text and re-wrapping it would lose
  ///     the shape the renderer chose and give the caller a second way to state the seed.
  ///     <para>An EMPTY or null seed is a plain launch: no seed message, no turn.</para>
  ///     <para>Must run on the UI thread: it mutates <see cref="Tabs"/>.</para></summary>
  /// <param name="tab">The tab the new session lands in.</param>
  /// <param name="prompt">The first turn's text; EMPTY means seed-only.</param>
  /// <param name="seed">The seeded prefix, or null for a plain launch.</param>
  /// <param name="chainContract">The chain step this session executes, or null when it is not
  ///     a chain step (issue #311). It travels with the seed because both describe the SAME
  ///     launch: the seed is the brief the session works from, the contract is the standing
  ///     rule its system prompt carries.</param>
  /// <param name="role">The chain step's assigned role, or null when this launch is not a chain
  ///     step. The role decides what the session is asked to do; its model is the workspace's
  ///     choice, like every other session's.</param>
  public async Task<Result<AgentTabViewModel>> StartNewSessionAsync(AgentTabViewModel tab,
      string? prompt, IReadOnlyList<Message>? seed, ChainContract? chainContract = null,
      ChainStepRole? role = null)
  {
    Result<StartedSession> started =
        await StartSessionAsync(tab, prompt, seed, chainContract, role, placement: null)
            .ConfigureAwait(true);
    return started.IsSuccess
        ? Result.Success(started.Value.Tab)
        : Result.Failure<AgentTabViewModel>(started.Error);
  }

  /// <summary>The same start, also told which chain step the new session executes (issue #329),
  ///     so the cell it lands in can state its position.</summary>
  /// <param name="tab">The tab whose session is started.</param>
  /// <param name="prompt">The first turn's text; EMPTY means seed-only.</param>
  /// <param name="seed">The seeded prefix, or null for a plain launch.</param>
  /// <param name="chainContract">The chain step this session executes, or null.</param>
  /// <param name="role">The chain step's assigned role, or null.</param>
  /// <param name="placement">Where the new session sits in its chain, or null when it is not a
  ///     chain step.</param>
  /// <param name="launch">How this launch sits in its chain: where it retires from, and which
  ///     checkout it works in.</param>
  private async Task<Result<StartedSession>> StartSessionAsync(AgentTabViewModel tab,
      string? prompt, IReadOnlyList<Message>? seed, ChainContract? chainContract,
      ChainStepRole? role, ChainPlacement? placement, LaunchSlot? launch = null)
  {
    AgentId? predecessorId = launch?.PredecessorId;
    string? anchorRoot = launch?.AnchorRoot;
    ArgumentNullException.ThrowIfNull(tab);
    Result<StartedSession>? refusal = RefuseUnlaunchable(tab, predecessorId);
    if (refusal is not null)
    {
      return refusal;
    }

    if (seed is { Count: 0 })
    {
      seed = null;
    }

    SeededSessionCreator? creator = _createSeededSession;
    // A CONTRACT WITHOUT A CREATOR IS REFUSED TOO (issue #311): the contract is prompt text on
    // a session that would otherwise be created by the plain delegate, so a host that cannot
    // take it would start a chain step with no idea which step it is.
    bool seeded = seed is not null || chainContract is not null;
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
              ? creator(workspaceRoot, providerName, seed, chainContract, anchorRoot)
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
          new AppendOptions(Role: role, ChainStep: placement, PredecessorId: predecessorId)));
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
    => (sessionId is { } id ? tab.FindCell(id)?.ViewModel : null)
        ?? tab.LiveViewModel
        ?? tab.Snapshot()[0].ViewModel;

  /// <summary>The refusal a launch earns when the tab cannot receive it, or null when it can:
  ///     a closed tab has nowhere to put the session, and a busy cell is a turn in flight that
  ///     replacing would tear down mid-stream.
  ///     <para>THE BUSY SESSION IS THE ONE BEING RETIRED (issue #329), not the tab's primary: a
  ///     chain step occupies its own cell, so the cell that must be idle is the predecessor's.
  ///     Checking the primary there would test an agent the launch does not touch.</para></summary>
  /// <param name="tab">The tab the launch lands in.</param>
  /// <param name="predecessorId">The session this launch retires, or null for the primary cell.</param>
  private Result<StartedSession>? RefuseUnlaunchable(AgentTabViewModel tab, AgentId? predecessorId) =>
      Tabs.Contains(tab) ? RefuseBusyCell(tab, predecessorId) : TabClosed();

  /// <summary>The refusal for a tab that is no longer open: the session has nowhere to land.</summary>
  private static Result<StartedSession> TabClosed() =>
      Result.Failure<StartedSession>(new DomainError("TabClosed",
          "that tab is no longer open; no session was started."));

  /// <summary>The refusal for a cell with a turn in flight: replacing it would tear the running
  ///     turn down mid-stream, so the launch is refused instead of racing it.</summary>
  /// <param name="tab">The tab the launch lands in.</param>
  /// <param name="predecessorId">The session this launch retires, or null for the primary cell.</param>
  private static Result<StartedSession>? RefuseBusyCell(AgentTabViewModel tab, AgentId? predecessorId) =>
      SessionViewModelOf(tab, predecessorId).IsBusy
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

  /// <summary>Where a launch lands and what it works on: the session it retires, and the
  ///     checkout its work happens in.
  ///     <para>BOTH ARE NULL FOR THE ORDINARY LAUNCH. <paramref name="PredecessorId"/> null
  ///     means the launch replaces the tab's primary cell; <paramref name="AnchorRoot"/> null
  ///     means the session works in the workspace itself, which is every session but a group
  ///     member's.</para></summary>
  /// <param name="PredecessorId">The session this launch retires, or null.</param>
  /// <param name="AnchorRoot">The checkout the session works in, or null for the workspace.</param>
  private sealed record LaunchSlot(AgentId? PredecessorId, string? AnchorRoot);

  /// <summary>What a model's own launch tells the app about the cell it produces (issue
  ///     #338): the caption the caller named, and the model it asked to serve that agent.
  ///     <para>ITS PRESENCE IS THE SIBLING FLAG. A launch carries this and therefore supersedes
  ///     no cell; a chain advance, a handoff, and `/new` pass null and keep retiring the agent
  ///     they continue. One nullable value, so the two routes cannot disagree about which one
  ///     they are.</para></summary>
  /// <param name="Label">The caption the new cell shows, or null for the workspace name.</param>
  /// <param name="Model">The model the launch named, or null to inherit the workspace's own
  ///     ordered selection.</param>
  private sealed record AgentLaunchPresentation(string? Label, string? Model);

  /// <summary>Applies the model a launch named to the session it started (issue #338). A
  ///     launch that named none inherits the workspace's own ordered model list, because the
  ///     restore that runs before this one already landed it; one that named a model the
  ///     session cannot apply (no preference carrier) says so in its own transcript rather
  ///     than reporting a model it never set.</summary>
  /// <param name="session">The session just started.</param>
  /// <param name="sessionVm">Its view-model, whose live preferences carry the choice.</param>
  /// <param name="launch">The launch, or null when this was not one.</param>
  private static void ApplyLaunchModel(AgentSession session, AgentSessionViewModel sessionVm,
      AgentLaunchPresentation? launch)
  {
    if (launch?.Model is not { Length: > 0 } model || session.Preferences is null)
    {
      return;
    }

    sessionVm.ApplyModelChoice([model], variant: null);
  }

  /// <summary>Everything one append needs beyond the session (issue #338): the role and chain
  ///     placement a chain step states, the session this launch SUPERSEDES, and the
  ///     presentation a model's own launch names.
  ///     <para>ONE VALUE RATHER THAN FOUR OPTIONAL PARAMETERS. The routes differ in which of
  ///     these they set, and a sibling sets the opposite of every other route on the
  ///     supersede question - which is a fact about the ROUTE, not four independent switches a
  ///     caller could combine into a shape no route means.</para></summary>
  /// <param name="Role">The chain step's assigned role, or null when not a chain step.</param>
  /// <param name="ChainStep">Where the new session sits in its chain, or null.</param>
  /// <param name="PredecessorId">The session this launch supersedes, or null when the caller
  ///     names none and the tab's first live cell is the one replaced.</param>
  /// <param name="Launch">The presentation a model's own launch names (issue #338). PRESENT
  ///     MEANS SIBLING: that launch supersedes nothing and retires no cell.</param>
  /// <param name="Supersedes">Whether this launch replaces an agent already in the grid. False
  ///     for a resume, which brings a session BACK beside the ones there rather than continuing
  ///     one of them.</param>
  private sealed record AppendOptions(ChainStepRole? Role = null, ChainPlacement? ChainStep = null,
      AgentId? PredecessorId = null, AgentLaunchPresentation? Launch = null, bool Supersedes = true);

  /// <summary>The cell this launch supersedes, or null when it supersedes nothing (issue
  ///     #338). A sibling retires no cell: it continues no session, so the caller keeps its
  ///     own card and transcript.
  ///     <para>EVERY OTHER ROUTE SUPERSEDES ONE: a chain advance names the step that just
  ///     completed, and a handoff or `/new` names the session that asked. A caller that names
  ///     none falls back to the tab's first LIVE cell, skipping an already-retired card - its
  ///     container is gone, and retiring it again would report the wrong cell as the one this
  ///     launch replaced.</para></summary>
  /// <param name="tab">The tab the launch lands in.</param>
  /// <param name="options">The launch's own facts.</param>
  private static AgentCellViewModel? SupersededCell(AgentTabViewModel tab, AppendOptions options)
    => options.Launch is not null || !options.Supersedes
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
  ///     <para>WHY APPEND AND NOT REPLACE, for EVERY route. A chain advance, a compaction
  ///     handoff, and `/new` all start a SECOND agent in a workspace that already had one.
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
        vendor => freshVmRef!.Status.ServingVendor = vendor,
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
    ApplyLaunchModel(session, freshVm, options.Launch);
    await freshVm.SeedUsageAsync().ConfigureAwait(true);
    freshVm.Transcript.Restore(session.Conversation.Messages);

    // THE NEW SESSION GETS ITS OWN CELL (issue #332), whichever route started it: a chain step,
    // a compaction handoff, and `/new` all append. The session that was there keeps its cell and
    // its transcript, so the grid accumulates the record of what ran instead of morphing one
    // cell through every agent the workspace has ever had.
    _ = tab.AddCell(session, freshVm, options.ChainStep, options.Launch?.Label);
    AttachTabWiring(session, tab, freshVm);

    await RetireSupersededAsync(tab, retiredCell);

    if (!string.IsNullOrWhiteSpace(prompt))
    {
      // Fire the first turn and DO NOT await it here: the caller (the slash command path,
      // or the host's session-request) must return so the UI keeps painting the stream. The
      // view-model owns the turn task and surfaces its own faults.
      _ = freshVm.SubmitAsync(prompt);
    }

    return new StartedSession(tab, session.RootId);
  }

  /// <summary>Finishes the card of the session this launch supersedes (issue #332), or does
  ///     nothing when it supersedes none - a model's own sibling launch (issue #338).
  ///     <para>THE CARD IS FINISHED AND STOPS NAMING ITS CONTAINER (D7): it stays in the grid
  ///     as the record of what ran, and the tab resolves its own session through the cells, so
  ///     a card left holding a disposed provider would answer every later lookup with a dead
  ///     session.</para></summary>
  /// <param name="tab">The tab the launch landed in.</param>
  /// <param name="retiredCell">The cell being superseded, or null when nothing is.</param>
  private async Task RetireSupersededAsync(AgentTabViewModel tab, AgentCellViewModel? retiredCell)
  {
    if (retiredCell is not { Container: { } closing } cell)
    {
      return;
    }

    tab.RetireCell(cell);
    await CloseSupersededSessionAsync(cell.ViewModel, closing);
  }
  /// <summary>Starts the session for a chain step (issue #301 D2, seeded by #302): a SEED-ONLY
  ///     advance that APPENDS a cell in the tab whose session completed the previous step, so
  ///     every step keeps its own card in step order (issue #332).
  ///     <para>SEED-ONLY AND BRIEF-SEEDED. The successor starts with the rendered brief as its
  ///     first message and no prompt: the brief IS what it works from, and firing a turn with
  ///     text this harness invents would be a handoff written by a model, which D5 forbids.</para>
  ///     <para>A BRIEF THAT CANNOT BE RENDERED STARTS NOTHING. A chain step whose plan step is
  ///     gone is a plan defect (#302 D5); starting a session with no brief would leave it idle
  ///     until the watchdog parked the chain, which reports the symptom instead of the cause.
  ///     The caller releases the claim on any failure, so the step stays available.</para>
  ///     <para>THE TAB IS FOUND BY THE COMPLETING SESSION, which is what makes the advance
  ///     land in the right workspace: a chain belongs to one workspace, and the session that
  ///     completed its step is running in that workspace's tab.</para>
  ///     <para>THE LAUNCH HAPPENS MID-TURN, SO IT WAITS (issue #322). The completion fact is
  ///     published by the <c>plan.update-step ... status=Done</c> write, which happens INSIDE
  ///     the step's own exec call - so the session that reported the completion is busy running
  ///     the very turn that reported it. <see cref="StartSessionAsync"/> refuses a busy retired
  ///     session with <c>TurnBusy</c>, and the creation path
  ///     (<see cref="WaitForIdleAndReplaceAsync"/>) already solves exactly this by answering
  ///     first and waiting. The advance had no such wait, so every advance was refused and
  ///     nothing retried: the chain sat Running with the next step Pending and no session,
  ///     forever. Waiting costs nothing here because the claim is already held - the step is
  ///     owned for the whole window.</para>
  ///     <para>THE WAIT AND THE RETIREMENT ADDRESS THE SAME SESSION: the predecessor named by
  ///     <paramref name="predecessorSessionId"/>, whose container this launch disposes. Neither
  ///     is the tab's primary once a chain step occupies its own cell (issue #329).</para>
  ///     <para>Returns the new session's id, or a typed failure. The caller (the advance) has
  ///     already claimed the step, so a failure here releases it rather than leaking it.</para></summary>
  /// <param name="assignment">The chain step the new session is started for.</param>
  /// <param name="predecessorSessionId">The session whose completion triggered the advance.</param>
  public async Task<Result<string>> StartChainStepSessionAsync(ChainStepAssignment assignment,
      string predecessorSessionId)
  {
    ArgumentNullException.ThrowIfNull(assignment);
    ArgumentException.ThrowIfNullOrWhiteSpace(predecessorSessionId);
    AgentTabViewModel? tab = Guid.TryParse(predecessorSessionId, out Guid predecessor)
        ? Tabs.FirstOrDefault(t => t.FindCell(new AgentId(predecessor)) is not null)
        : null;
    if (tab is null)
    {
      return Result.Failure<string>(new DomainError("TabClosed",
          "the tab that completed the previous chain step is no longer open; the next step was not started."));
    }

    // The brief is rendered from the records by the session's own container, so the tab that
    // is about to be replaced supplies the stores it already holds.
    ChainBriefService? briefs = tab.Container.Services.GetService<ChainBriefService>();
    if (briefs is null)
    {
      return Result.Failure<string>(new DomainError("BriefUnsupported",
          "this host cannot render a chain brief; the next step was not started."));
    }

    // ONE READ, TWO USES (issue #311): the brief facts are what the contract is derived from,
    // so the ledger key and the gate in the system prompt are the values the brief was rendered
    // with rather than a second derivation that happens to agree.
    Result<ChainBriefLaunch> launch = await briefs.BuildLaunchAsync(assignment).ConfigureAwait(true);
    return !launch.IsSuccess
      ? Result.Failure<string>(launch.Error)
      : await StartSessionInTabAsync(tab, launch.Value, predecessorSessionId, ChainKickoff.Line,
        assignment.Role, await ReadPlacementAsync(tab, assignment).ConfigureAwait(true),
        assignment.WorktreePath).ConfigureAwait(true);
  }

  /// <summary>Starts the session for a step a HUMAN unblocked by resuming a parked chain
  ///     (issue #303's missing exit).
  ///     <para>NO PREDECESSOR, unlike <see cref="StartChainStepSessionAsync"/>. A resume happens
  ///     long after the step's session stopped - it may be closed, or it may never have existed
  ///     - so there is no cell to continue and none to retire. The new session APPENDS, which is
  ///     the same shape every other chain step takes.</para>
  ///     <para>THE TAB IS FOUND BY WORKSPACE. The chain belongs to a workspace, and a resume can
  ///     be asked for from a session that is not in that tab - so the record's own workspace is
  ///     what decides where the session lands.</para></summary>
  /// <param name="assignment">The chain step the session is started for.</param>
  public async Task<Result<string>> StartResumedChainStepSessionAsync(ChainStepAssignment assignment)
  {
    ArgumentNullException.ThrowIfNull(assignment);
    AgentTabViewModel? tab = TabForChain(assignment.ChainId);
    if (tab is null)
    {
      return Result.Failure<string>(new DomainError("TabClosed",
          "the workspace this chain belongs to has no open tab; the resumed step was not started."));
    }

    ChainBriefService? briefs = tab.Container.Services.GetService<ChainBriefService>();
    if (briefs is null)
    {
      return Result.Failure<string>(new DomainError("BriefUnsupported",
          "this host cannot render a chain brief; the resumed step was not started."));
    }

    Result<ChainBriefLaunch> launch = await briefs.BuildLaunchAsync(assignment).ConfigureAwait(true);
    if (!launch.IsSuccess)
    {
      return Result.Failure<string>(launch.Error);
    }

    ChainPlacement placement = await ReadPlacementAsync(tab, assignment).ConfigureAwait(true);
    Result<StartedSession> started = await StartSessionAsync(tab, prompt: ChainKickoff.Line,
        seed: launch.Value.Seed, chainContract: launch.Value.Contract, role: assignment.Role,
        placement: placement, launch: new LaunchSlot(null, assignment.WorktreePath))
        .ConfigureAwait(true);
    return started.IsSuccess
        ? Result.Success(started.Value.RootId.ToString())
        : Result.Failure<string>(started.Error);
  }

  /// <summary>The tab whose workspace holds chain <paramref name="chainId"/>, or null when no open
  ///     tab can read it.
  ///     <para>A RESUME NAMES NO SESSION, so unlike an advance there is no predecessor cell to
  ///     find the tab by. The chain record IS workspace-scoped, so asking each open tab whether
  ///     its container can read the chain is the one answer that cannot be wrong - a tab whose
  ///     store returns the record is the tab the chain belongs to.</para></summary>
  /// <param name="chainId">The chain being resumed.</param>
  private AgentTabViewModel? TabForChain(int chainId)
  {
    foreach (AgentTabViewModel tab in Tabs)
    {
      if (ChainStoreFor(tab) is not { } chains)
      {
        continue;
      }

      Result<Chain> found = chains.GetAsync(chainId).GetAwaiter().GetResult();
      if (found.IsSuccess)
      {
        return tab;
      }
    }

    return null;
  }

  /// <summary>Starts the FINAL agent for a completed chain: a new agent seeded with the final
  ///     brief (a summary of the work done and the hardening rule), which hands control back
  ///     to the user. It executes no step, so it carries no contract and no role.</summary>
  /// <param name="chain">The completed chain.</param>
  /// <param name="predecessorSessionId">The session whose completion completed the chain.</param>
  public async Task<Result<string>> StartFinalSessionAsync(Chain chain, string predecessorSessionId)
  {
    ArgumentNullException.ThrowIfNull(chain);
    ArgumentException.ThrowIfNullOrWhiteSpace(predecessorSessionId);
    AgentTabViewModel? tab = Guid.TryParse(predecessorSessionId, out Guid predecessor)
        ? Tabs.FirstOrDefault(t => t.FindCell(new AgentId(predecessor)) is not null)
        : null;
    if (tab is null)
    {
      return Result.Failure<string>(new DomainError("TabClosed",
          "the tab that completed the chain is no longer open; the final agent was not started."));
    }

    ChainBriefService? briefs = tab.Container.Services.GetService<ChainBriefService>();
    if (briefs is null)
    {
      return Result.Failure<string>(new DomainError("BriefUnsupported",
          "this host cannot render a final brief; the final agent was not started."));
    }

    Result<ChainBriefLaunch> launch = await briefs.BuildFinalLaunchAsync(chain).ConfigureAwait(true);
    if (!launch.IsSuccess)
    {
      return Result.Failure<string>(launch.Error);
    }

    ChainPlacement placement = await ReadPlacementAsync(tab, chain).ConfigureAwait(true);
    return await StartSessionInTabAsync(tab, launch.Value, predecessorSessionId, ChainKickoff.Line,
        null, placement).ConfigureAwait(true);
  }

  /// <summary>Starts one chain step's session in <paramref name="tab"/>, once the session that
  ///     completed the previous step has gone idle.
  ///     <para><paramref name="anchorRoot"/> IS THE CHECKOUT THE STEP WORKS IN, which is the
  ///     workspace for every sequential step and the member's own worktree for a group member.
  ///     Null means the workspace, so an ordinary step launches exactly as it always did.</para></summary>
  /// <param name="tab">The tab the new session lands in.</param>
  /// <param name="launch">The rendered brief and the contract it implies.</param>
  /// <param name="predecessorSessionId">The session whose cell this launch retires.</param>
  /// <param name="prompt">The first turn's text.</param>
  /// <param name="role">The step's assigned role, or null.</param>
  /// <param name="placement">Where the new session sits in its chain.</param>
  /// <param name="anchorRoot">The checkout the step works in, or null for the workspace.</param>
  private async Task<Result<string>> StartSessionInTabAsync(AgentTabViewModel tab, ChainBriefLaunch launch,
      string predecessorSessionId, string prompt, ChainStepRole? role, ChainPlacement placement,
      string? anchorRoot = null)
  {

    // THE COMPLETING TURN MUST FINISH FIRST (issue #322), for the reason in the summary above:
    // the fact that requested this advance was published from inside that turn, so the session it
    // came from is busy by construction and the launch would refuse it with TurnBusy. This is the
    // same wait the creation path performs, in the place the advance needs it. A faulted turn is
    // already surfaced in the transcript and must not strand the chain.
    // THE WAIT ADDRESSES THE PREDECESSOR'S OWN CELL (issue #329): a chain step is its own agent,
    // so the session that must go idle is the one named by predecessorSessionId - never the tab's
    // primary, which is the agent that started the chain and is idle throughout.
    AgentSessionViewModel predecessorVm = SessionViewModelOf(tab,
        Guid.TryParse(predecessorSessionId, out Guid waiting) ? new AgentId(waiting) : null);
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      await predecessorVm.WaitForTurnAsync().ConfigureAwait(true);
    }
    catch (Exception)
    {
      // Swallowed deliberately: see the named decision above.
    }
#pragma warning restore CA1031

    // The tab may have closed while that turn finished; a replacement for a gone tab must not
    // resurrect it (the same re-check the creation path performs after its own wait).
    if (!Tabs.Contains(tab))
    {
      return Result.Failure<string>(new DomainError("TabClosed",
          "the tab that completed the previous chain step was closed while its turn finished; the next step was not started."));
    }

    // THE KICKOFF LINE IS THE FIRST TURN (issue #323): a chain step is launched FOR work, so
    // it begins on its own. The brief stays the seeded prefix and the contract stays in the
    // system prompt - this line adds no instruction, it only says 'begin'.
    // THE PREDECESSOR IS THE SESSION THAT COMPLETED THE PREVIOUS STEP (issue #329): it is the one
    // this launch retires, and the agent that started the chain keeps its own cell.
    AgentId? previousStep = Guid.TryParse(predecessorSessionId, out Guid previousId)
        ? new AgentId(previousId)
        : null;
    Result<StartedSession> started = await StartSessionAsync(tab, prompt: prompt,
        seed: launch.Seed, chainContract: launch.Contract,
        role: role, placement: placement, launch: new LaunchSlot(previousStep, anchorRoot))
        .ConfigureAwait(true);
    return started.IsSuccess
        ? Result.Success(started.Value.RootId.ToString())
        : Result.Failure<string>(started.Error);
  }


  /// <summary>The placement a chain step's cell states (issue #329): the chain's title, the
  ///     step's 1-based position, and how many steps the chain has.
  ///     <para>READ FROM THE CHAIN RECORD, not from the assignment: the advance knows the chain
  ///     and the position, but only the record knows how many steps there are - and 'step 2 of'
  ///     with no total is the caption this exists to avoid. A record that cannot be read yields
  ///     the assignment's own facts, so the cell still states its position.</para></summary>
  /// <param name="tab">The tab whose workspace scopes the chain records.</param>
  /// <param name="assignment">The chain step being started.</param>
  private static async Task<ChainPlacement> ReadPlacementAsync(AgentTabViewModel tab,
      ChainStepAssignment assignment)
  {
    ArgumentNullException.ThrowIfNull(tab);
    ArgumentNullException.ThrowIfNull(assignment);
    if (ChainStoreFor(tab) is { } chains)
    {
      Result<Chain> chain = await chains.GetAsync(assignment.ChainId).ConfigureAwait(false);
      if (chain.IsSuccess)
      {
        return new ChainPlacement(chain.Value.Id, chain.Value.Title, assignment.Position,
            chain.Value.Steps.Count)
        {
          Siblings = ChainPlacement.SiblingsOf(chain.Value, assignment.Position),
        };
      }
    }

    return new ChainPlacement(assignment.ChainId, string.Empty, assignment.Position, null);
  }

  /// <summary>The placement the final agent's cell states: the chain is complete, so the cell
  ///     states the chain and its total, with no step position of its own.</summary>
  /// <param name="tab">The tab whose workspace scopes the chain records.</param>
  /// <param name="chain">The completed chain.</param>
  private static async Task<ChainPlacement> ReadPlacementAsync(AgentTabViewModel tab, Chain chain)
  {
    ArgumentNullException.ThrowIfNull(tab);
    ArgumentNullException.ThrowIfNull(chain);
    if (ChainStoreFor(tab) is { } chains)
    {
      Result<Chain> stored = await chains.GetAsync(chain.Id).ConfigureAwait(false);
      if (stored.IsSuccess)
      {
        return new ChainPlacement(stored.Value.Id, stored.Value.Title, 0, stored.Value.Steps.Count);
      }
    }

    return new ChainPlacement(chain.Id, chain.Title, 0, chain.Steps.Count);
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

  /// <summary>Re-enters an IDLE chain step's session with a turn (stakeholder decision,
  ///     2026-10-31), which is what makes root supervision's nudge rung real.
  ///     <para>WHY A TURN AND NOT AN INBOX POST: the inbox is drained DURING a turn, and the
  ///     premise of the nudge is a session that has stopped - so a queued message would wait for
  ///     a turn that may never come. See <see cref="RootSessionHost"/> for the full reasoning.</para>
  ///     <para>FALSE WHEN THE CELL IS BUSY OR GONE, and the caller acts on it: a busy session is
  ///     working (queue the nudge behind its turn), and a gone one spends no attempt.</para>
  ///     <para>Must run on the UI thread: it touches the cell's view-model.</para></summary>
  /// <param name="rootId">The session to re-enter.</param>
  /// <param name="message">The nudge text.</param>
  public bool NudgeChainStepSession(AgentId rootId, string message)
  {
    AgentCellViewModel? cell = Tabs
        .SelectMany(t => t.Snapshot())
        .FirstOrDefault(c => c.RootId == rootId);
    if (cell is null || cell.ViewModel.IsBusy)
    {
      return false;
    }

    // Fire and forget, exactly like the kickoff: the view-model owns the turn task and
    // surfaces its own faults.
    _ = cell.ViewModel.SubmitAsync(message);
    return true;
  }

  /// <summary>Re-enters a live session with a message, keeping its transcript (issue #303 D1).
  ///     <para>THIS IS A RETRY, NOT A RESTART: the cell already exists, its conversation is
  ///     intact, and the message is simply the next thing it reads. A session that is gone
  ///     answers false, so the caller parks the chain instead of spending an attempt on a
  ///     resume nobody received.</para>
  ///     <para>Must run on the UI thread: it touches the cell's view-model.</para></summary>
  /// <param name="rootId">The session to resume.</param>
  /// <param name="message">The failure note the session is re-entered with (D7).</param>
  public bool ResumeChainStepSessionAsync(AgentId rootId, string message)
  {
    AgentCellViewModel? cell = Tabs
        .SelectMany(t => t.Snapshot())
        .FirstOrDefault(c => c.RootId == rootId);
    if (cell is null)
    {
      return false; // closed, or never open in this shell: nothing to resume
    }

    // A turn already running means the session is NOT failed - it is working. Resuming it
    // would queue a second turn behind the first and double-report the step.
    if (cell.ViewModel.IsBusy)
    {
      return false;
    }

    _ = cell.ViewModel.SubmitAsync(message);
    return true;
  }

  /// <summary>Adds a NEW agent cell to <paramref name="tab"/>'s grid (issue #307 D2): an agent
  ///     the user starts beside the ones already there.
  ///     <para>THE TAB'S OTHER ROUTES COME THROUGH <see cref="AppendSessionAsync"/> INSTEAD
  ///     (issue #332): a chain advance, a compaction handoff, and `/new` all start a session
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
          vendor => cellVmRef!.Status.ServingVendor = vendor,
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

  /// <summary>Handles one host session-request (issue #234) for a tab: a compaction handoff
  ///     or a chain launch asked for a session in this tab's workspace. The HOST IS
  ///     BLOCKED awaiting the answer, so the request is answered with the new session's id
  ///     as soon as the container exists — BEFORE its cell is appended, which waits for the
  ///     current turn to go idle (a session cannot be retired mid-turn).
  ///     <para>A CHAIN LAUNCH IS ANSWERED FIRST AND APPENDED LAST (issue #313): the
  ///     <c>chain.create</c> action asked for step 1's session, so the answer is the id the
  ///     chain must record, and the append waits for the creating turn to go idle exactly as a
  ///     handoff does. The creating session is NOT the chain's owner (D5) — its card is retired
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

    if (!Tabs.Contains(tab))
    {
      Answer(channel, request, failure: new DomainError("TabClosed",
          "the tab that requested a new session is no longer open."));
      return;
    }

    // A MODEL'S OWN LAUNCH IS A SIBLING AND TAKES NO TAB SLOT (issue #338): it continues no
    // session, so it neither waits for this tab's turn nor retires a cell, and the pending-
    // replacement gate below - which exists to stop two REPLACEMENTS racing for one tab slot -
    // does not apply to it. Answering it here keeps a launch independent of whatever else this
    // tab happens to be doing.
    if (request.SiblingOfWorkspaceId is { Length: > 0 })
    {
      await AnswerSiblingLaunchAsync(tab, request, requestingSessionId).ConfigureAwait(true);
      return;
    }

    // A CHAIN LAUNCH IS NOT GATED BY ANOTHER CHAIN LAUNCH (D2): a group starts its members at the
    // same moment, so two of them arrive here concurrently and each is a separate cell with its
    // own session. What the guard still protects is the REPLACEMENT slot - a handoff or `/new`
    // that supersedes a cell - so it refuses only when one of those is already in flight.
    if (_pendingReplacements.ContainsKey(tab) && request.ChainStep is null)
    {
      Answer(channel, request, failure: new DomainError("SessionRequestPending",
          "a previous new-session request for this tab is still being applied."));
      return;
    }

    Result<AgentSession> created;
    try
    {
      created = await CreateForSessionRequestAsync(tab, request);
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

    // A RESUME RETIRES NOTHING (issue #303's exit): the session that would have been replaced is
    // the one that failed, and it may be closed or never have existed. The new session APPENDS,
    // beside whatever else the tab holds, exactly as a hand-started agent does.
    if (request.Resumed)
    {
      // ANSWER FIRST: the id is the thing the blocked tool is waiting for, and the append
      // must not delay it. A resume takes no tab slot, so nothing races this answer.
      Answer(channel, request, sessionId: created.Value.RootId.ToString());
      await AppendResumedAsync(tab, created.Value, request).ConfigureAwait(true);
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
    await WaitForIdleAndReplaceAsync(tab, created.Value, request, requestingSessionId)
        .ConfigureAwait(true);
  }

  /// <summary>Appends a resumed chain step's session, retiring nothing (issue #303's exit).
  ///     <para>IT WAITS FOR NOTHING. A resume's request is emitted from inside the model's own
  ///     turn when a model asks for it, so waiting for that turn would deadlock the request it
  ///     is answering - the <see cref="AnswerSiblingLaunchAsync"/> rule, for the same reason.
  ///     </para>
  ///     <para>A FAILED APPEND IS REPORTED, not thrown: the request is already answered, so
  ///     there is no tool left to report to and the transcript is where the user will look.
  ///     </para></summary>
  /// <param name="tab">The tab the session lands in.</param>
  /// <param name="session">The session the app just created.</param>
  /// <param name="request">The resume request it answered.</param>
  private async Task AppendResumedAsync(AgentTabViewModel tab, AgentSession session,
      SessionRequestPayload request)
  {
    int index = Tabs.IndexOf(tab);
    if (index < 0)
    {
      await DisposeOrphanedSessionAsync(session).ConfigureAwait(true);
      return;
    }

    ChainPlacement? placement = request.ChainStep is { } step
        ? await ReadPlacementAsync(tab,
            new ChainStepAssignment(step.ChainId, step.PlanId, step.Position, null))
            .ConfigureAwait(true)
        : null;
    try
    {
      _ = await AppendSessionAsync(tab, session, index, request.Prompt,
          new AppendOptions(RoleOf(request), placement)).ConfigureAwait(true);
    }
    // Named decision (CA1031): the launch is already answered, so a presentation fault must
    // surface as a notice - there is no tool left to report to.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
#pragma warning restore CA1031
    {
      SessionViewModelOf(tab, null).AddSystemNotice(
          "Error [SessionStartFailed]: the resumed chain step's session could not be opened in this tab: " + ex.Message);
      await DisposeOrphanedSessionAsync(session).ConfigureAwait(true);
    }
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
    if (!tab.OwnsWorkspace(request.SiblingOfWorkspaceId!))
    {
      Answer(channel, request, failure: new DomainError("SessionRequestWrongWorkspace",
          "this launch named workspace '" + request.SiblingOfWorkspaceId
          + "', which the tab that received it does not own; no agent was started."));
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
          new AppendOptions(Launch: new AgentLaunchPresentation(request.Label, request.Model)))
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
  /// <summary>The tab's session-request creation: seeded when the request carries a
  ///     handoff summary OR a chain step assignment, plain otherwise. Runs off the UI thread
  ///     through the same suppressed-context schedule every other container build uses.
  ///     <para>A CHAIN LAUNCH IS BRIEF-SEEDED (issue #313): the request names the chain step,
  ///     the tab's own container renders the brief from the records, and the new session
  ///     starts seed-only. A brief that cannot be rendered starts NOTHING — a session with no
  ///     brief would idle until the watchdog parked the chain, reporting the symptom instead
  ///     of the cause (the #302 rule, applied at creation).</para></summary>
  private async Task<Result<AgentSession>> CreateForSessionRequestAsync(AgentTabViewModel tab,
      SessionRequestPayload request)
  {
    // THE TAB'S WORKSPACE, NOT ITS LIVE CELL'S CHECKOUT. A group member's cell is anchored at
    // its own worktree, so once one is appended the tab's live container names that directory -
    // and a launch built from it would put the next session's stores, plan and chain alike,
    // under the worktree's identity instead of the workspace's. The tab records the workspace
    // it was opened on, which is the fact a launch into it needs.
    string workspaceRoot = tab.WorkspaceRoot;
    string providerName = tab.ProviderName;
    Result<ChainBriefLaunch> launch = await SeedForAsync(tab, request).ConfigureAwait(true);
    if (!launch.IsSuccess)
    {
      return Result.Failure<AgentSession>(launch.Error);
    }

    IReadOnlyList<Message>? messages = launch.Value.Seed.Count == 0 ? null : launch.Value.Seed;
    ChainContract? contract = launch.Value.Contract;
    // THE CHECKOUT THE STEP WORKS IN (D3): a group member's session is anchored at its own
    // worktree, so every path-rooted tool and the exec workspace name that directory. Null for a
    // sequential step, which runs in the workspace exactly as it always did.
    string? anchorRoot = request.ChainStep is { } step
        ? await WorktreePathAsync(tab, step).ConfigureAwait(true)
        : null;
    SeededSessionCreator? creator = _createSeededSession;
    if ((messages is not null || contract is not null) && creator is null)
    {
      return Result.Failure<AgentSession>(new DomainError("SeedUnsupported",
          "this host cannot seed a new session's conversation; the seed would be lost."));
    }

    Task<Result<AgentSession>> scheduled;
    using (ExecutionContext.SuppressFlow())
    {
      scheduled = Task.Run(() => creator is not null && (messages is not null || contract is not null)
          ? creator(workspaceRoot, providerName, messages, contract, anchorRoot)
          : _createSession(workspaceRoot, providerName));
    }

    return await scheduled;
  }

  /// <summary>The seed a session-request's launch carries: a chain step's rendered brief
  ///     when the request names one, else the compaction handoff's summary, else nothing.
  ///     <para>THE CHAIN BRANCH WINS when both are present, and the two cannot legitimately
  ///     both be: a chain step's session continues a CHAIN, not an earlier conversation, and
  ///     a seed that mixed the two provenances would misstate what the session is.</para>
  ///     <para>A container with no brief service refuses rather than launching unseeded: the
  ///     brief IS the step's instructions, so dropping it starts a session with nothing to
  ///     do.</para></summary>
  private static async Task<Result<ChainBriefLaunch>> SeedForAsync(AgentTabViewModel tab,
      SessionRequestPayload request)
  {
    if (request.ChainStep is not { } step)
    {
      // A handoff carries no contract: it continues a CONVERSATION, not a chain step, so its
      // session is not part of any chain and its prompt must say nothing about one.
      return Result.Success(new ChainBriefLaunch(
          SessionHandoffSeed.Build(request.HandoffSummary) ?? [], Contract: null));
    }

    ChainBriefService? briefs = tab.Container.Services.GetService<ChainBriefService>();
    // THE ROLE SURVIVES THE LAUNCH (issue #306). It crossed the wire on the request and was
    // discarded here, so every review step's session was seeded as an implementer - which is
    // the defect this issue exists for. A role that does not parse is an IMPLEMENT step, the
    // same default the chain record applies, rather than a failed launch.
    ChainStepRole role = RoleOf(request) ?? ChainStepRole.Implement;
    if (briefs is null)
    {
      return Result.Failure<ChainBriefLaunch>(new DomainError("BriefUnsupported",
          "this host cannot render a chain brief; the chain step's session was not started."));
    }

    // THE CHECKOUT TRAVELS WITH THE ASSIGNMENT (D3): a group member's session is anchored at its
    // own worktree, and the record is the only source that path - it was written when the
    // checkout was made, before this launch. A sequential step's record names none, so its
    // session runs in the workspace exactly as it always did.
    ChainStepAssignment assignment = new ChainStepAssignment(step.ChainId, step.PlanId,
        step.Position, null).WithRole(role);
    if (await WorktreePathAsync(tab, step).ConfigureAwait(true) is { } checkout)
    {
      assignment = assignment.WithWorktree(checkout);
    }

    return await briefs.BuildLaunchAsync(assignment).ConfigureAwait(true);
  }

  /// <summary>The checkout a chain step's session runs in, read from the chain record, or null
  ///     for a step that runs in the workspace.
  ///     <para>A RECORD THAT CANNOT BE READ NAMES NO CHECKOUT, which is the workspace default:
  ///     the alternative is refusing a launch over a read the brief already made, and a step with
  ///     no worktree is the ordinary case.</para></summary>
  /// <param name="tab">The tab whose workspace scopes the chain records.</param>
  /// <param name="step">The chain step the request names.</param>
  private static async Task<string?> WorktreePathAsync(AgentTabViewModel tab,
      SessionRequestChainStep step)
  {
    if (ChainStoreFor(tab) is not { } chains)
    {
      return null;
    }

    Result<Chain> chain = await chains.GetAsync(step.ChainId).ConfigureAwait(false);
    return chain.IsSuccess ? chain.Value.StepAt(step.Position)?.WorktreePath : null;
  }

  /// <summary>Awaits the requesting tab's turn going idle, then swaps. The wait is the
  ///     window between the answer and the replacement: the host emitted the request from
  ///     INSIDE its turn, so the turn is still running here. The tab is re-checked after the
  ///     wait — it may have been closed, and a pending replacement for a gone tab must not
  ///     resurrect it.</summary>
  private async Task WaitForIdleAndReplaceAsync(AgentTabViewModel tab, AgentSession session,
      SessionRequestPayload request, AgentId? requestingSessionId)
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

    // A CHAIN LAUNCH'S CELL STATES THE STEP IT RUNS (issue #329); a handoff's states nothing.
    ChainPlacement? placement = request.ChainStep is { } step
        ? await ReadPlacementAsync(tab,
            new ChainStepAssignment(step.ChainId, step.PlanId, step.Position, null))
            .ConfigureAwait(true)
        : null;
    try
    {
      // THE SESSION THAT ASKED IS THE ONE THIS SUPERSEDES (issue #332), on both routes: it is
      // the agent whose turn emitted the request, so it is the agent whose card becomes the
      // finished record this launch continues from. A caller that cannot name it falls back to
      // the tab's first live cell inside the append.
      _ = await AppendSessionAsync(tab, session, index, request.Prompt,
          new AppendOptions(RoleOf(request), placement, requestingSessionId)).ConfigureAwait(true);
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

  /// <summary>The role a session-request's chain step was assigned, or null when the request is
  ///     not a chain launch. One decode, used by both the seed and the placement, so the brief
  ///     and the cell cannot disagree about the role.</summary>
  private static ChainStepRole? RoleOf(SessionRequestPayload request) =>
      request.ChainStep is { } step
          && ChainStepRole.TryDecode(step.Role, out ChainStepRole? decoded)
          ? decoded
          : null;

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
    WorkbenchViewModel workbench = BuildWorkbench(session);
    AgentSessionViewModel sessionVm = BuildSessionViewModel(session, workbench,
        () => sessionVmRef ??
            throw new InvalidOperationException("session view-model not initialized"),
        id => sessionVmRef!.Status.ModelId = id,
        vendor => sessionVmRef!.Status.ServingVendor = vendor,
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

  /// <summary>Builds ONE workbench rail for a workspace tab (issue #307 D6). The rail is
  ///     workspace-scoped - plans, git, PRs, and the database are the workspace's, not any one
  ///     agent's - so it is built per TAB and shared by every cell in it.
  ///     <para>Every view renders its own unavailable state when its seam is null, so a host
  ///     without one of these services gets a working rail rather than a blank pane.</para></summary>
  private WorkbenchViewModel BuildWorkbench(AgentSession session) => new(
      new PlansViewViewModel(
          session.Services.GetService<PlanService>(),
          session.Services.GetService<IChangeSignal>(),
          render => Avalonia.Threading.Dispatcher.UIThread.Post(render),
          events: session.Services.GetService<IAgentEvents>()),
      // The git view watches the WORKSPACE ROOT (never .git): working-tree edits are the thing
      // it exists to show, and they never touch .git.
      new GitViewViewModel(
          session.WorkspaceRoot,
          session.Services.GetService<IGitQueryAccess>(),
          render => Avalonia.Threading.Dispatcher.UIThread.Post(render)),
      // The GitHub view (issue #10) polls the gh CLI on a long interval and ONLY while
      // visible: each read is a subprocess, and no push channel exists (design D6).
      new PullRequestPaneViewModel(
          session.WorkspaceRoot,
          session.Services.GetService<IGitHubAccess>(),
          render => Avalonia.Threading.Dispatcher.UIThread.Post(render)),
      // The CHAIN view (issue #312): the chain store is workspace-scoped, so the view is the
      // tab's. Its PRIMARY source is the ChainChangedEvent the host forwards over the wire; the
      // change signal is the backstop for a write that published no fact.
      BuildChainsView(session),
      // The LEDGER view (issue #318): the state keys are workspace-scoped too, and its primary
      // source is the StateChangedEvent the host forwards over the wire.
      BuildLedgerView(session));

  /// <summary>The tab's chain view (issue #312): the workspace's chains, event-driven off
  ///     <see cref="ChainChangedEvent"/> with the change signal as a backstop, and the one action
  ///     opening a chain step's session through the same resume path the Sessions menu uses.
  ///     <para>EVERY SEAM IS OPTIONAL, so a container that wired no chain machinery renders the
  ///     view's unavailable state rather than a blank pane - the shape every other rail view
  ///     follows.</para></summary>
  private ChainsViewViewModel BuildChainsView(AgentSession session)
  {
    ChainsViewViewModel view = new(
        session.Services.GetService<ChainService>(),
        session.Services.GetService<IChangeSignal>(),
        render => Avalonia.Threading.Dispatcher.UIThread.Post(render),
        events: session.Services.GetService<IAgentEvents>(),
        // The ONE action (D8): opening a chain step's session is the Sessions menu's own
        // operation, so the view drives the same resume path rather than a second one.
        resumeSession: sessionId => Guid.TryParse(sessionId, out Guid id)
            ? ResumeChainStepSessionAsync(new AgentId(id))
            : Task.CompletedTask,
        // THE EXIT FROM A PARKED CHAIN (issue #303): the one action that un-parks a chain, re-arms
        // the step that stopped it, and starts a fresh session for it. It is the same act the
        // chain.resume capability performs, through the same service, so the two cannot disagree.
        resumeChain: chainId => ResumeChainAsync(chainId));
    // The parked count is needed BEFORE anyone opens the rail (D6), so the read starts with the
    // tab rather than with the first selection of the view.
    view.Start();
    return view;
  }

  /// <summary>The tab's ledger view (issue #318): the workspace's experiment ledgers, event-driven
  ///     off <see cref="StateChangedEvent"/> with the change signal as a backstop.
  ///     <para>EVERY SEAM IS OPTIONAL, so a container that wired no state machinery renders the
  ///     view's unavailable state rather than a blank pane - the shape every other rail view
  ///     follows.</para></summary>
  private static LedgerViewViewModel BuildLedgerView(AgentSession session)
  {
    LedgerViewViewModel view = new(
        session.Services.GetService<IExperimentLedgerAccess>(),
        session.Services.GetService<IChangeSignal>(),
        render => Avalonia.Threading.Dispatcher.UIThread.Post(render),
        events: session.Services.GetService<IAgentEvents>());
    view.Start();
    return view;
  }

  /// <summary>Resumes a parked chain from the rail (issue #303's exit): un-park it, re-arm the
  ///     step that stopped it, and start a fresh session for what is now available.
  ///     <para>IT GOES THROUGH THE SAME SERVICE THE <c>chain.resume</c> CAPABILITY USES, so a
  ///     click and a model's request perform one operation and cannot diverge.</para>
  ///     <para>BEST EFFORT AND REPORTED: the click comes from the UI thread and the resume builds
  ///     a container and launches a host, so a failure must land as a notice rather than as an
  ///     escaping exception with no handler.</para></summary>
  /// <param name="chainId">The chain to resume.</param>
  private async Task ResumeChainAsync(int chainId)
  {
    if (SelectedTab is not { } tab || tab.Container.Services.GetService<ChainService>() is not { } chains)
    {
      SelectedTab?.ViewModel.AddSystemNotice(
          "[chain] that chain cannot be resumed: this tab has no chain machinery.");
      return;
    }

    ChainResumeService resume = new(chains, new ChainResumeLaunch(() => this));
    Result<ChainResumeOutcome> outcome = await resume
        .ResumeAsync(chainId, ChainActor.User, DateTimeOffset.UtcNow).ConfigureAwait(true);
    if (!outcome.IsSuccess)
    {
      SelectedTab?.ViewModel.AddSystemNotice(
          $"[chain] chain #{chainId} could not be resumed: {outcome.Error.Message}");
    }
  }

  /// <summary>Opens a chain step's session from the rail: the same act the Sessions menu
  ///     performs, which is what keeps the view read-only except for this one operation.
  ///     <para>BEST EFFORT AND REPORTED: the click comes from the UI thread and the resume
  ///     builds a container and launches a host, so a failure must land as a notice rather than
  ///     as an escaping exception with no handler.</para></summary>
  /// <param name="sessionId">The session to resume.</param>
  private async Task ResumeChainStepSessionAsync(AgentId sessionId)
  {
    Result<AgentTabViewModel> resumed = await ResumeSessionAsync(sessionId).ConfigureAwait(true);
    if (!resumed.IsSuccess)
    {
      SelectedTab?.ViewModel.AddSystemNotice(
          "[chain] that chain step's session could not be opened: " + resumed.Error.Message);
    }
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

  private AgentSessionViewModel BuildSessionViewModel(AgentSession session,
      WorkbenchViewModel workbench, Func<AgentSessionViewModel> currentViewModel,
      Action<string> updateStatusModel, Action<string> updateServingVendor,
      Func<AgentTabViewModel?> currentTab)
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
        Providers.DisplayName(session.ProviderName),
        session.ModelId,
        new AgentSessionViewModelOptions
        {
          WorkspaceRoot = session.WorkspaceRoot,
          SystemPrompt = session.SystemPrompt,
          // The shell's own marshal, the same one every cell receives: a headless host injects
          // a synchronous executor, and a fresh dispatcher post here would leave the tab's own
          // UI-bound work (the language prompt's detection pass) queued on a loop nobody runs.
          UiMarshal = _uiMarshal,
          UiStreamSink = _streamSink ?? (evt => currentViewModel()
              .ApplyUiStreamEventOnUIThreadAsync(evt)),
          Inbox = session.Inbox,
          ChildRuntime = session.ChildRuntime,
          StatusModelUpdater = updateStatusModel,
          ServingVendorUpdater = updateServingVendor,
          ModelPreferences = session.Preferences,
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
              ? StartNewSessionAsync(newSessionTab, prompt)
              : Task.CompletedTask,
          // THE REQUESTING SESSION TRAVELS WITH THE REQUEST (issue #329): a chain launch retires
          // the cell of the step that just completed, which is this session - not the tab's
          // primary, which is the agent that started the chain and keeps its own cell.
          SessionRequestHandler = request => currentTab() is { } requestTab
              ? HandleSessionRequestAsync(requestTab, request, session.RootId)
              : Task.CompletedTask,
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
          // Issue #8: the workbench's Plans view reads plans through the session's own
          // store and detects the ChildHost's writes through the cross-process change
          // signal. A container missing either (a headless stub) renders the view's
          // unavailable state, never a blank pane.
          Plans = session.Services.GetService<PlanService>(),
          ChangeSignal = session.Services.GetService<IChangeSignal>(),
          // The INSTANT path for the Plans view: plan-change facts ride the session's
          // event stream, which the ChildHost forwards over the wire.
          Events = session.Services.GetService<IAgentEvents>(),
          // Issue #9: the workbench's Git view reads through the same read-only git
          // seam the statusline's branch watcher uses.
          Git = session.Services.GetService<IGitQueryAccess>(),
          // Issue #10: the GitHub view drives the gh CLI (design D6) - no API client and no
          // token storage, so a container without the seam renders the view's own unavailable
          // state instead of a blank pane.
          GitHub = session.Services.GetService<IGitHubAccess>(),
          // Issue #312: the chain view's seams, so a session that builds its OWN rail (a
          // headless host) renders chains rather than the unavailable state.
          Chains = session.Services.GetService<ChainService>(),
          // Issue #318: the ledger view's read-only seam, same reason.
          Ledgers = session.Services.GetService<IExperimentLedgerAccess>(),
          ResumeSession = sessionId => Guid.TryParse(sessionId, out Guid id)
              ? ResumeChainStepSessionAsync(new AgentId(id))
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

    ModelSelection? restoredChoice = await ReadModelChoiceAsync(session.ProviderName, session.WorkspaceRoot);
    if (restoredChoice is not null)
    {
      // The selection restores whole: a reopened workspace serves the same models in the same
      // order, under the same vendor, the same variant and the same retention tier.
      //
      // THE ENTRIES ARE WHAT RESTORES. Assigning ModelIds would replace the list with
      // vendor-unset entries, so a Cloudflare model would come back as an anonymous id and the
      // walk would serve it with whichever provider the session happened to record.
      preferences.Entries = restoredChoice.Entries;
      sessionVm.Status.BackupCountText = AgentSessionViewModel.BackupCountText(restoredChoice.Entries.Count);
      preferences.ModelVariant = restoredChoice.Variant == ModelVariant.Standard
          ? null
          : restoredChoice.Variant;
      preferences.Retention = restoredChoice.Retention;
      sessionVm.Status.ModelId = restoredChoice.Head;
      // The bar's vendor follows the restored head: the entry that will serve the next turn is
      // what attributes the model, not the session's recorded binding.
      sessionVm.RefreshServingVendor(restoredChoice.Head);
      sessionVm.Status.ServingVariant = restoredChoice.Variant == ModelVariant.Standard
          ? string.Empty
          : ModelVariants.Describe(restoredChoice.Variant);
      sessionVm.Status.ServingRetention = AgentSessionViewModel.RetentionBadge(restoredChoice.Retention);
    }

    ReasoningEffort? restoredEffort = await ReadEffortChoiceAsync(session.ProviderName, session.WorkspaceRoot);
    if (restoredEffort is { } effort)
    {
      preferences.ReasoningEffort = effort;
      sessionVm.Status.Effort = EffortLevels.DisplayName(effort);
    }

    // Restored sampling knobs and serialized OpenRouter settings ride the same
    // live preferences: the first turn resolves straight to them, no re-pick.
    IReadOnlyDictionary<string, string>? restoredKnobs =
        await ReadSamplingPrefsAsync(session.ProviderName, session.WorkspaceRoot);
    if (restoredKnobs is { } knobs)
    {
      ApplyRestoredKnobs(preferences, knobs);
    }

    string? restoredSettings = await ReadProviderSettingsAsync(session.ProviderName, session.WorkspaceRoot);
    if (restoredSettings is not null)
    {
      preferences.ProviderSettings = restoredSettings;
    }

    // The restored selection is what the next turn will use, so the session's vision fact is
    // resolved from it now: an image surface answered before any turn runs must not disagree
    // with the model that will serve.
    if (session.Services.GetService<SessionVisionCache>() is { } vision)
    {
      await vision.RefreshAsync(CancellationToken.None).ConfigureAwait(true);
    }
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
    tab.AttachBranchWatcher(session.Services.GetService<IGitQueryAccess>());
    tab.AttachCloseCell(CloseCellAsync);
    // ROOT SUPERVISION IS THE SESSION'S OWN (issue #329): its clock is the turn facts of the
    // view-model passed here, which is the cell THIS session occupies - never the tab's primary.
    if (AttachRootSupervision(session, sessionVm) is { } rootWatchdog)
    {
      _rootWatchdogs[session.RootId] = rootWatchdog;
    }

    AttachChainAdvance(session, tab, sessionVm);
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
        ChainStoreFor,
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

  /// <summary>The chain store of the workspace a tab shows, which is where an agent's chain step
  ///     is recorded. Null when that container wired no chain machinery.</summary>
  /// <param name="tab">The tab whose workspace scopes the chain records.</param>
  private static IChainStore? ChainStoreFor(AgentTabViewModel tab)
    => tab.Container.Services.GetService<IChainStore>();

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
      AgentId agentId, string label, ChainPlacement? placement, IAgentStore? store)
  {
    ArgumentNullException.ThrowIfNull(tab);
    ArgumentNullException.ThrowIfNull(store);
    _ = label;
    _ = placement;
    return new AgentSessionViewModel(
        // A host agent's turns belong to its own host: this runner refuses every call rather
        // than pretending to serve one. The cell's submit never arrives here - it steers the
        // live run or resumes the settled agent through the steering seam below (issue #330).
        static (_, _, _, _) => Task.FromResult(Result.Failure<string>(new DomainError(
            "RunsInOwnHost", "this agent's turns run in its own host process."))),
        new RootSessionLifecycle(store),
        agentId,
        new Conversation(),
        provider: tab.ProviderName,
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

  /// <summary>Subscribes the tab's session stream to the mechanical advance (issue #301 D1).
  ///     <para>EVERY CELL IS SUBSCRIBED, not just the primary: a chain step's session may be
  ///     any cell, and the completion fact names its author. The subscriber resolves the
  ///     advance service per WORKSPACE, so a tab whose host wired none is a no-op.</para>
  ///     <para>The lease is held by the tab and disposed with it, so a closed tab cannot keep
  ///     advancing a chain.</para></summary>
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

  /// <summary>Seeds the root-supervision seams (issue #323). Extracted from the constructor
  ///     because S1541 counts branches and this is two assignments: a constructor that grew past
  ///     the limit for two field seeds would be split for the metric's sake, not for clarity.</summary>
  /// <param name="options">The shell configuration, or null.</param>
  /// <param name="loop">The process's watchdog loop, or null when the host wired none.</param>
  /// <param name="policy">The idle threshold and wrap-up budget, or null.</param>
  private static void SeedWatchdogSeams(MainViewModelOptions? options, out WatchdogLoop? loop,
      out WatchdogPolicy? policy)
  {
    loop = options?.WatchdogLoop;
    policy = options?.WatchdogPolicy;
  }

  /// <summary>Detaches a closed session's root watchdog (issue #323). A watchdog left attached
  ///     keeps a supervisor holding a session that no longer exists, and would keep ticking
  ///     against it - nudging an inbox nobody reads and parking a chain by a ghost.</summary>
  /// <param name="rootId">The session that closed.</param>
  private void DetachRootSupervision(AgentId rootId)
  {
    if (_rootWatchdogs.Remove(rootId))
    {
      _watchdogLoop?.Detach(rootId);
    }
  }

  /// <summary>Attaches ROOT SUPERVISION to a session that is executing a chain step (issue #301
  ///     D5, wired by #323).
  ///     <para>ONLY A CHAIN STEP GETS ONE, and the container says which sessions those are:
  ///     <see cref="ChainContractCarrier"/> is filled at container build for exactly the launches
  ///     made FOR a chain step, so a session a human started by hand carries no contract and gets
  ///     no watchdog. That is the honest shape - a session that owes no completion cannot be idle
  ///     IN THE SENSE THAT MATTERS, and nudging it would be a message about work it never had.</para>
  ///     <para>THE CLOCK IS THE SESSION'S OWN TURN FACTS (<c>RootTurnActivity</c>): turn started,
  ///     tool started, streamed, turn settled. Those are facts the view-model already produces.
  ///     Never <c>AgentProgressEvent</c> (#305/#316 retired that runtime) and never a wall-clock
  ///     timer (the mechanism <c>ChildTimeout</c> was deleted for).</para>
  ///     <para>NULL IS A FIRST-CLASS ANSWER: a container without the watchdog store, or a session
  ///     that is not a chain step, gets no watchdog and the shell behaves exactly as it did before
  ///     this wiring existed.</para></summary>
  /// <param name="session">The session whose turn facts to supervise.</param>
  /// <param name="sessionVm">That session's own view-model, which is where its turn facts are
  ///     produced - the cell it occupies, which is not the tab's primary once a chain step has
  ///     its own cell.</param>
  private RootSessionWatchdog? AttachRootSupervision(AgentSession session,
      AgentSessionViewModel sessionVm)
  {
    ArgumentNullException.ThrowIfNull(sessionVm);
    if (_watchdogLoop is null || _watchdogPolicy is null)
    {
      return null; // no loop to attach to (tests, headless hosts)
    }

    if (session.Services.GetService<ChainContractCarrier>() is not { Contract: { } contract })
    {
      return null; // not a chain step: nothing to complete, so nothing to supervise
    }

    if (session.Services.GetService<IWatchdogEventStore>() is not { } events)
    {
      return null; // no audit sink: a decision nobody can read is not a decision
    }

    // THE CLOCK STARTS AT THE LAUNCH, not at the first turn fact. A step's kickoff turn is
    // fired without being awaited, so a kickoff that never reached the model leaves a session
    // with its brief and no fact at all - and a supervisor that waits for one reads that
    // session as 'never started' instead of 'idle', which is the one state the ladder cannot
    // reach. This is the moment the session exists, so it is the moment its clock starts.
    RootSessionSupervisor supervisor = new(session.RootId, DateTimeOffset.UtcNow);
    RootSessionWatchdog watchdog = new(
        session.RootId, supervisor,
        new ChainStepAssignment(contract.ChainId, contract.PlanId, contract.Position, null),
        new RootSessionHost(() => this), _watchdogPolicy, events, TimeProvider.System);

    // THE FACTS FLOW FROM THIS SESSION'S OWN VIEW-MODEL, which is the only thing that knows when
    // its turns actually start and settle; the loop only asks whether it has gone quiet. The tab's
    // primary view-model is NOT this session's whenever a chain step occupies its own cell, and
    // each view-model's sink is a single slot, so binding through the tab would both watch the
    // wrong session and clobber a previous step's clock.
    sessionVm.AttachRootActivity(supervisor.OnActivity);
    _watchdogLoop.Attach(session.RootId, watchdog);
    return watchdog;
  }

  private void AttachChainAdvance(AgentSession session, AgentTabViewModel tab,
      AgentSessionViewModel sessionVm)
  {
    ArgumentNullException.ThrowIfNull(sessionVm);
    if (_chainAdvance is not { } resolve
        || resolve(session) is not { } advance
        || session.Services.GetService<IAgentEvents>() is not { } events)
    {
      return;
    }

    // THE FAILED PATH (issue #303, wired by #323). Same stream, same session, one more fact:
    // a step whose session settles TERMINALLY has failed, and the lifecycle decides retry
    // versus park. It lives beside the advance because both are reactions to the same session's
    // stream, and #323 measured what happens when a chain reaction is written and never attached.
    // THE NOTICE LANDS IN THIS SESSION'S CELL (issue #329), not the tab's primary: a chain step
    // occupies its own cell, so a report about it belongs where that step is shown.
    if (ChainAdvanceFactory.LifecycleFor(session, () => this) is { } lifecycle)
    {
      ChainFailureSubscriber failures = new(lifecycle,
          message => Avalonia.Threading.Dispatcher.UIThread.Post(() => sessionVm.AddSystemNotice(message)));
      tab.AttachChainAdvance(session.RootId,
          events.Subscribe(new ChainFailureEventSink(failures, session.RootId)));
    }

    ChainAdvanceSubscriber subscriber = new(
        _ => advance,
        message => Avalonia.Threading.Dispatcher.UIThread.Post(() => sessionVm.AddSystemNotice(message)));
    tab.AttachChainAdvance(session.RootId,
        events.Subscribe(new ChainAdvanceEventSink(subscriber, session.WorkspaceRoot)));
  }

  /// <summary>Adapts the session's event stream to the advance subscriber: the stream is
  ///     synchronous and the advance is async, so each fact is dispatched and its task
  ///     observed. A fault is contained by the subscriber itself.
  ///     <para>THE HOST'S OWNER RIDES THE DISPATCH. The advance starts the next step's session,
  ///     and it runs on a thread-pool flow that never carried the claim made where the session
  ///     was attached - so a host spawned by an advance would be recorded with no owner and a
  ///     leak would name a pid and nothing a reader could act on. The claim is captured on the
  ///     flow that wires the sink and restored inside the dispatch.</para></summary>
  private sealed class ChainAdvanceEventSink(ChainAdvanceSubscriber subscriber, string workspaceId)
      : IAgentEventSubscriber
  {
    private readonly OwnerScope? _owner = HostProcessLedger.CaptureOwner();

    public void OnEvent(AgentEvent evt)
      => _ = Task.Run(() =>
      {
        HostProcessLedger.RestoreOwner(_owner);
        return subscriber.OnEventAsync(evt, workspaceId, CancellationToken.None);
      });
  }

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

  /// <summary>The selected tab's MCP seams (issue #106): the store the dialog's form
  ///     writes through, the SHARED pooled access its status view reads (the same
  ///     object the session's mcp tool dispatches through), and the workspace id the
  ///     store scopes rows by. Null when no tab is selected (the menu entry is hidden
  ///     then) or the host wired no MCP store (headless stubs).</summary>
  public Func<(IMcpServerStore Store, IMcpServerAccess Access, string WorkspaceId)>? SelectedMcpServersLoader
  {
    get
    {
      IMcpServerStore? store = SelectedTab?.Container.Services.GetService<IMcpServerStore>();
      IMcpServerAccess? access = SelectedTab?.Container.Services.GetService<IMcpServerAccess>();
      return store is null || access is null
          ? null
          : () => (store, access, SelectedTab!.Container.Services
              .GetRequiredService<IWorkspaceContext>().WorkspaceId);
    }
  }

  /// <summary>The ids of the sessions currently open in this window — the Sessions dialog
  ///     greys these out, since resuming an open session would fork it.
  ///     <para>EVERY CARD, not the grid's first one: a window holds one grid of several
  ///     agents, and a card past the first is just as open as the one the grid resolves to.
  ///     </para></summary>
  public IReadOnlySet<AgentId> OpenSessionIds =>
      Tabs.SelectMany(t => t.Snapshot()).Select(cell => cell.RootId).ToHashSet();

  /// <summary>Composite preference key of the per-workspace model + provider choice: the
  ///     same directory may be open under both providers, and their lineups differ, so the
  ///     key is scoped to the (provider, workspace) pair. Keys are only ever read back
  ///     verbatim — never parsed — so path colons need no escaping.
  ///     <para>THE PAIR LIVES UNDER ITS OWN KEY (issue #296, D7). The former
  ///     <c>model_choice</c> key held a bare model id; it is still READ (the model comes back
  ///     and the provider stays unset) and is dropped on the next commit, so no migration
  ///     pass is needed and no session silently gains a provider it never chose.</para></summary>
  private static string ModelChoiceKey(string providerName, string workspaceRoot)
      => $"model_provider_choice:{providerName}:{workspaceRoot}";

  /// <summary>The retired key that stored a bare model id. Read-only now: a value found here
  ///     restores the MODEL and leaves the provider unset (issue #296, D7's legacy rule),
  ///     because a provider the user never chose must never be invented for them.</summary>
  private static string LegacyModelChoiceKey(string providerName, string workspaceRoot)
      => $"model_choice:{providerName}:{workspaceRoot}";

  /// <summary>Reads the per-workspace model + routing-variant choice, or null when unset (or
  ///     the store is unavailable - a failed read degrades to the session default, never fails
  ///     the open; named decision, CA1031).
  ///     <para>THE LEGACY KEY IS THE FALLBACK, NOT A SECOND SOURCE: a workspace that has not
  ///     committed a choice since this change still restores its MODEL from the retired key. The
  ///     codec drops the retired provider member and reads a variant suffix on the id, so an old
  ///     row comes back as a model on Standard - never a resurrected pin, and never a silently
  ///     dropped model.</para></summary>
  private async Task<ModelSelection?> ReadModelChoiceAsync(string providerName, string workspaceRoot)
  {
    if (AppPreferences is null)
    {
      return null;
    }

    // Named decision (CA1031): preference reads must not take the shell down.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      string? stored = await AppPreferences.GetAsync(ModelChoiceKey(providerName, workspaceRoot))
          ?? await AppPreferences.GetAsync(LegacyModelChoiceKey(providerName, workspaceRoot));
      if (stored is null)
      {
        return null;
      }

      Result<ModelSelection> parsed = ModelSelection.Parse(stored);
      return parsed.IsSuccess ? parsed.Value : null;
    }
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync($"model choice preference read failed: {ex.Message}");
      return null;
    }
#pragma warning restore CA1031
  }

  /// <summary>Persists (or, for the default choice, clears) the per-workspace model + routing-
  ///     variant choice. Best effort - a failed write logs to stderr and never fails the pick
  ///     (named decision, CA1031; same reasoning as the provider preference).
  ///     <para>THE RETIRED KEY IS DROPPED ON EVERY COMMIT: leaving it behind would let a
  ///     cleared choice come back from the legacy value on the next open, which is the silent
  ///     resurrection the null-deletes contract exists to prevent.</para></summary>
  private async Task PersistModelChoiceAsync(string providerName, string workspaceRoot,
      IReadOnlyList<ModelSelectionEntry> entries, ModelVariant? variant,
      RetentionPolicy? retention = null)
  {
    if (AppPreferences is null)
    {
      return;
    }

    // Named decision (CA1031): preference persistence must not take the shell down.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      string key = ModelChoiceKey(providerName, workspaceRoot);
      Result<ModelSelection> created = ModelSelection.Create(entries,
          variant ?? ModelVariant.Standard, retention ?? RetentionPolicy.ZeroDataRetention);
      if (!created.IsSuccess)
      {
        // A refused list is NEVER written and NEVER reported as written: the save still
        // succeeds (best effort), and the refusal is named where a failed write goes.
        await Console.Error.WriteLineAsync(
            $"model choice preference write refused for '{key}': {created.Error.Message}");
        return;
      }

      if (!await AppPreferences.SetAsync(key, created.Value.Serialize()))
      {
        await Console.Error.WriteLineAsync($"model choice preference write failed for '{key}'");
      }

      _ = await AppPreferences.DeleteAsync(LegacyModelChoiceKey(providerName, workspaceRoot));
    }
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync($"model choice preference write failed: {ex.Message}");
    }
#pragma warning restore CA1031
  }

  /// <summary>Composite preference key of the per-workspace effort choice: the same
  ///     directory may be open under both providers, so the key is scoped to the
  ///     (provider, workspace) pair. The key itself is only ever read verbatim — never
  ///     parsed — so path colons need no escaping; the stored value (an enum name) is
  ///     what the read path parses.</summary>
  private static string EffortChoiceKey(string providerName, string workspaceRoot)
      => $"effort_choice:{providerName}:{workspaceRoot}";

  /// <summary>Reads the per-workspace effort choice, or null when unset. A stale or
  ///     corrupt stored value degrades to null (the provider default) — it is never
  ///     coerced to a level. Also null when the store is unavailable — a failed read
  ///     never fails the open (named decision, CA1031).</summary>
  private async Task<ReasoningEffort?> ReadEffortChoiceAsync(string providerName, string workspaceRoot)
  {
    if (AppPreferences is null)
    {
      return null;
    }

    // Named decision (CA1031): preference reads must not take the shell down.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      string? stored = await AppPreferences.GetAsync(EffortChoiceKey(providerName, workspaceRoot));
      return Enum.TryParse(stored, ignoreCase: true, out ReasoningEffort effort)
          ? effort
          : null;
    }
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync($"effort choice preference read failed: {ex.Message}");
      return null;
    }
#pragma warning restore CA1031
  }

  /// <summary>Persists (or, for the model default, clears) the per-workspace effort
  ///     choice. Best effort — a failed write logs to stderr and never fails the pick
  ///     (named decision, CA1031; same reasoning as the provider preference).</summary>
  private async Task PersistEffortChoiceAsync(string providerName, string workspaceRoot, ReasoningEffort? effort)
  {
    if (AppPreferences is null)
    {
      return;
    }

    // Named decision (CA1031): preference persistence must not take the shell down.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      string key = EffortChoiceKey(providerName, workspaceRoot);
      bool landed = effort is null
          ? await AppPreferences.DeleteAsync(key)
          : await AppPreferences.SetAsync(key, effort.Value.ToString());
      if (!landed)
      {
        await Console.Error.WriteLineAsync($"effort choice preference write failed for '{key}'");
      }
    }
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync($"effort choice preference write failed: {ex.Message}");
    }
#pragma warning restore CA1031
  }

  /// <summary>Composite preference key of the per-workspace sampling knobs: the
  ///     same directory may be open under both providers, so the key is scoped to
  ///     the (provider, workspace) pair — the ModelChoiceKey derivation style. The
  ///     value is the JSON map of knob-name to entered text (empty text = unset);
  ///     keys are only ever read back verbatim — never parsed for structure.</summary>
  private static string SamplingPrefsKey(string providerName, string workspaceRoot)
      => $"sampling_prefs:{providerName}:{workspaceRoot}";

  /// <summary>Composite preference key of the per-workspace serialized OpenRouter
  ///     request settings (same scoping rule). Null value deletes the key.</summary>
  private static string ProviderSettingsKey(string providerName, string workspaceRoot)
      => $"provider_settings:{providerName}:{workspaceRoot}";

  /// <summary>Applies restored knob texts onto the live preferences: only the
  ///     ten typed knobs parse here; temperature and maxTokens live in the map
  ///     for the settings window's prefill and are validated/typed on the next
  ///     save (a corrupt stored value degrades to unset — never coerced).</summary>
  private static void ApplyRestoredKnobs(SessionModelPreferences preferences, IReadOnlyDictionary<string, string> knobs)
  {
    ApplySamplingKnobs(preferences, knobs);
    ApplyPenaltyKnobs(preferences, knobs);
    ApplyOutputKnobs(preferences, knobs);
  }

  /// <summary>Samples-per-token knobs: temperature, the two token caps, and the two
  ///     nucleus/pool cutoffs. A corrupt stored value degrades to unset.</summary>
  private static void ApplySamplingKnobs(SessionModelPreferences preferences, IReadOnlyDictionary<string, string> knobs)
  {
    preferences.Temperature = ParseFloat(knobs, "temperature") ?? preferences.Temperature;
    preferences.MaxTokens = ParseInt(knobs, "maxTokens") ?? preferences.MaxTokens;
    preferences.TopP = ParseFloat(knobs, "topP") ?? preferences.TopP;
    preferences.TopK = ParseInt(knobs, "topK") ?? preferences.TopK;
    preferences.MinP = ParseFloat(knobs, "minP") ?? preferences.MinP;
    preferences.TopA = ParseFloat(knobs, "topA") ?? preferences.TopA;
  }

  /// <summary>Penalty knobs: the frequency, presence, and repetition scales.</summary>
  private static void ApplyPenaltyKnobs(SessionModelPreferences preferences, IReadOnlyDictionary<string, string> knobs)
  {
    preferences.FrequencyPenalty = ParseFloat(knobs, "frequencyPenalty") ?? preferences.FrequencyPenalty;
    preferences.PresencePenalty = ParseFloat(knobs, "presencePenalty") ?? preferences.PresencePenalty;
    preferences.RepetitionPenalty = ParseFloat(knobs, "repetitionPenalty") ?? preferences.RepetitionPenalty;
  }

  /// <summary>Determinism and output-shape knobs: the seed, the verbosity level, and the
  ///     parallel-tool-calls switch.</summary>
  private static void ApplyOutputKnobs(SessionModelPreferences preferences, IReadOnlyDictionary<string, string> knobs)
  {
    preferences.Seed = ParseInt(knobs, "seed") ?? preferences.Seed;
    preferences.Verbosity = ParseVerbosity(knobs) ?? preferences.Verbosity;
    preferences.ParallelToolCalls = ParseBool(knobs, "parallelToolCalls") ?? preferences.ParallelToolCalls;
  }

  private static float? ParseFloat(IReadOnlyDictionary<string, string> knobs, string name)
      => knobs.TryGetValue(name, out string? text) && float.TryParse(text, CultureInfo.InvariantCulture, out float value)
          ? value
          : null;

  private static int? ParseInt(IReadOnlyDictionary<string, string> knobs, string name)
      => knobs.TryGetValue(name, out string? text) && int.TryParse(text, CultureInfo.InvariantCulture, out int value)
          ? value
          : null;

  private static bool? ParseBool(IReadOnlyDictionary<string, string> knobs, string name)
      => knobs.TryGetValue(name, out string? text) && bool.TryParse(text, out bool value) ? value : null;

  private static VerbosityLevel? ParseVerbosity(IReadOnlyDictionary<string, string> knobs)
  {
    // The stored text is the settings window's lowercase wire spelling (low/medium/
    // high/xhigh/max); parse case-insensitively so any casing round-trips. Unknown
    // or corrupt values degrade to unset — never coerced (named decision).
    return knobs.TryGetValue("verbosity", out string? text)
        && Enum.TryParse(text, ignoreCase: true, out VerbosityLevel value)
        ? value
        : null;
  }

  /// <summary>Loads the selected tab's persisted sampling knob texts for the
  ///     Model Settings window's prefill (null when no tab or nothing stored).
  ///     </summary>
  public async Task<IReadOnlyDictionary<string, string>?> ReadSamplingPrefsForSelectedTabAsync()
  {
    AgentTabViewModel? tab = SelectedTab;
    return tab is null
        ? null
        : await ReadSamplingPrefsAsync(tab.ProviderName, tab.WorkspaceRoot);
  }

  /// <summary>Persists (or, for the all-unset map, clears) the per-workspace
  ///     sampling knob texts. Best effort — a failed write logs to stderr and
  ///     never fails the save (named decision, CA1031).</summary>
  private async Task PersistSamplingPrefsAsync(string providerName, string workspaceRoot, string? knobPayload)
  {
    if (AppPreferences is null)
    {
      return;
    }

    // Named decision (CA1031): preference persistence must not take the shell down.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      string key = SamplingPrefsKey(providerName, workspaceRoot);
      bool landed = knobPayload is null
          ? await AppPreferences.DeleteAsync(key)
          : await AppPreferences.SetAsync(key, knobPayload);
      if (!landed)
      {
        await Console.Error.WriteLineAsync($"sampling prefs write failed for '{key}'");
      }
    }
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync($"sampling prefs write failed: {ex.Message}");
    }
#pragma warning restore CA1031
  }

  /// <summary>Persists (or clears) the per-workspace serialized OpenRouter request
  ///     settings. Best effort, same named decision.</summary>
  private async Task PersistProviderSettingsAsync(string providerName, string workspaceRoot, string? settingsJson)
  {
    if (AppPreferences is null)
    {
      return;
    }

    // Named decision (CA1031): preference persistence must not take the shell down.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      string key = ProviderSettingsKey(providerName, workspaceRoot);
      bool landed = settingsJson is null
          ? await AppPreferences.DeleteAsync(key)
          : await AppPreferences.SetAsync(key, settingsJson);
      if (!landed)
      {
        await Console.Error.WriteLineAsync($"provider settings write failed for '{key}'");
      }
    }
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync($"provider settings write failed: {ex.Message}");
    }
#pragma warning restore CA1031
  }

  /// <summary>Reads the persisted sampling knob texts, or null when unset (or the
  ///     store is unavailable, or the payload is corrupt — a failed read degrades
  ///     to unset, never fails the open; named decision, CA1031).</summary>
  private async Task<IReadOnlyDictionary<string, string>?> ReadSamplingPrefsAsync(string providerName, string workspaceRoot)
  {
    if (AppPreferences is null)
    {
      return null;
    }

    // Named decision (CA1031): preference reads must not take the shell down.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      string? stored = await AppPreferences.GetAsync(SamplingPrefsKey(providerName, workspaceRoot));
      return stored is null
          ? null
          : JsonSerializer.Deserialize<Dictionary<string, string>>(stored);
    }
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync($"sampling prefs read failed: {ex.Message}");
      return null;
    }
#pragma warning restore CA1031
  }

  /// <summary>Reads the persisted serialized OpenRouter request settings and parses
  ///     it through the ACL's typed parser, or null when unset. Malformed stored JSON
  ///     degrades to unset — the same corrupt-to-unset named decision the knob map
  ///     and the effort choice apply — so a corrupt payload never reaches a turn
  ///     (the provider would fail the whole request over it); a failed read likewise
  ///     degrades to unset and never fails the open (named decision, CA1031).
  ///     </summary>
  private async Task<string?> ReadProviderSettingsAsync(string providerName, string workspaceRoot)
  {
    if (AppPreferences is null)
    {
      return null;
    }

    // Named decision (CA1031): preference reads must not take the shell down.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      string? stored = await AppPreferences.GetAsync(ProviderSettingsKey(providerName, workspaceRoot));
      if (stored is null)
      {
        return null;
      }

      // Parse throws JsonException on malformed storage; the model-facing wire path
      // fails the whole request over such a payload, so restore refuses it up front.
      return OpenRouterRequestSettings.Parse(stored) is { } parsed
          ? OpenRouterRequestSettings.Serialize(parsed)
          : null;
    }
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync($"provider settings read failed: {ex.Message}");
      return null;
    }
#pragma warning restore CA1031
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
    tab.DetachChainAdvance();
    tab.DetachAgentCells();
    // Issue #307 D6: the rail belongs to the tab, so the tab's close is what stops its
    // pollers. A cell's shutdown deliberately leaves a SHARED rail running.
    tab.Workbench.Dispose();
    _ = Tabs.Remove(tab);
    SelectedTab = Tabs.LastOrDefault();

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
    DetachRootSupervision(rootId);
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
  }

  /// <summary>Closes the workspace this shell is bound to: the same teardown as
  ///     <see cref="ShutdownAllAsync"/>, then <see cref="WorkspaceClosed"/>. The process keeps
  ///     running, so a host that shows a launcher again can do so.
  ///     <para>A second request while the first runs is the same request: both await the one
  ///     teardown, and the event is raised once.</para></summary>
  private Task CloseWorkspaceAsync() =>
      _closeWorkspaceTask ??= CloseWorkspaceCoreAsync();

  /// <summary>The close-workspace walk: the teardown, then the one notification that it is
  ///     over. Reached once per shell, because every later request awaits this same task.</summary>
  private async Task CloseWorkspaceCoreAsync()
  {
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
        });
    Result<AgentTabViewModel> opened = await vm.OpenAgentAsync(session.WorkspaceRoot, session.ProviderName);
    return !opened.IsSuccess
        ? throw new InvalidOperationException($"prebuilt session failed to open: [{opened.Error.Code}] {opened.Error.Message}")
        : vm;
  }
}
