using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eThangAgent.Composition;
using eThangAgent.Local.ACL;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>The page the settings window's sidebar shows.</summary>
internal enum SettingsSection
{
  ApiKeys,
  Skills,
  LanguageServers,
  Tools,
  Agents,
  Advanced,
  Git,
}

/// <summary>One selectable commit message style in the settings modal.</summary>
internal sealed record CommitStyleOption(CommitStyle Style, string Display)
{
  internal static readonly CommitStyleOption Conventional = new(CommitStyle.Conventional,
      "Conventional commits");
  internal static readonly CommitStyleOption Gitmoji = new(CommitStyle.Gitmoji,
      "Gitmoji");
  internal static readonly CommitStyleOption None = new(CommitStyle.None,
      "Plain (no prefix)");
}

/// <summary>One local model server that answered the Detect probe: the app's name, the address
///     it answered on, and how many models it listed.</summary>
/// <param name="Name">The app's name as the candidate list renders it.</param>
/// <param name="Address">The address that answered, as the address field spells it.</param>
/// <param name="ModelCountText">How many models answered, in words.</param>
internal sealed record LocalServerCandidateRow(string Name, string Address, string ModelCountText);

/// <summary>The settings confirmed in the settings modal: the API key and the commit
///     style. Null keys mean "cleared" — the provider stops being configured.
///     (A cancelled dialog closes with no result at all, so unchanged-vs-cleared never
///     collides.)</summary>
/// <summary>The values the settings modal opens with: the API keys and every
///     persisted knob the view-model seeds itself from. Grouped so the view-model
///     constructor keeps a readable parameter list; every member is optional and its
///     absence preserves the previous default.</summary>
internal sealed record SettingsValues
{
  public string? OpenRouterKey { get; init; }

  /// <summary>The Cloudflare account id the dialog opens with, or null when none is stored.
  ///     App-wide like the OpenRouter key: it is not scoped to a workspace.</summary>
  public string? CloudflareAccountId { get; init; }

  /// <summary>The Cloudflare API token the dialog opens with, or null when none is stored.
  ///     Masked exactly as the OpenRouter key is.</summary>
  public string? CloudflareApiToken { get; init; }

  /// <summary>The Cloudflare AI Gateway id the dialog opens with, or null when calls go to
  ///     Workers AI directly. Not a secret, so it is shown in the clear.</summary>
  public string? CloudflareGatewayId { get; init; }

  /// <summary>The local server address the dialog opens with, or null when the default applies.
  ///     Not a secret, so it is shown in the clear.</summary>
  public string? LocalServerBaseUrl { get; init; }

  /// <summary>Finds the local model servers answering on this machine's well-known loopback
  ///     addresses, or null when this host wired no discovery - the dialog then offers no
  ///     Detect button rather than one that could not answer.</summary>
  public Func<CancellationToken, Task<IReadOnlyList<DiscoveredLocalServer>>>? LocalServerDiscovery
  { get; init; }

  public CommitStyle CommitStyle { get; init; } = CommitStyle.Conventional;
  public string? WorkspaceRoot { get; init; }
  public string? MaxConcurrentAgentsText { get; init; }
  public string? DefaultModelText { get; init; }

  /// <summary>The model the change narration is asked through, or null when the session's own
  ///     model serves.</summary>
  public string? NarrationModelText { get; init; }
  public string? WatchdogTickText { get; init; }
  public string? RootTurnIdleText { get; init; }
  public string? WatchdogIdleText { get; init; }
  public string? WatchdogWrapUpText { get; init; }

  /// <summary>How long persisted history is kept, as raw text. Blank means the thirty-day
  ///     default; '0' disables retention entirely.</summary>
  public string? RetentionWindowText { get; init; }
  public string? OpenRouterBaseUrlText { get; init; }
  public bool ComputerUse { get; init; }

  public string? SkillRegistryDefaultTarget { get; init; }
  public string? OpenRouterManagementKey { get; init; }

  /// <summary>The stored ticked-tool value exactly as the preference holds it, so the Tools tab
  ///     opens on the selection the last save wrote and an untouched tab writes back the same
  ///     bytes.</summary>
  public string? PathToolsText { get; init; }

  /// <summary>The Tools tab's page over the host's app-scoped preference store and this
  ///     machine's PATH, or null when the host wired no store - the tab then says so rather
  ///     than offering a selection whose Save would go nowhere.</summary>
  public Func<ToolsSettingsViewModel>? ToolsPage { get; init; }

  /// <summary>The Language servers tab's page over the selected tab's composition seams, or
  ///     null when this host wired none - the tab then says so rather than showing an empty
  ///     page.</summary>
  public Func<LanguageServersViewModel>? LanguageServersPage { get; init; }

  /// <summary>Builds the provider sign-in for a base URL, or null when the dialog offers
  ///     no sign-in.</summary>
  public Func<Uri, IProviderSignIn>? ProviderSignInFactory { get; init; }

  /// <summary>Pulls one vendor's model catalog with the values currently in the form, or null
  ///     when this host wired no probe - the dialog then offers no Test button rather than one
  ///     that could not answer.
  ///     <para>THE ARGUMENTS ARE THE FORM'S, NOT A SNAPSHOT: a key is tested before it is saved,
  ///     so the probe must read what the user typed.</para></summary>
  public Func<ProviderProbeRequest, CancellationToken, Task<Result<ProviderProbeResult>>>?
      ProviderProbe
  { get; init; }

  /// <summary>The session files loaded for EVERY workspace, as the Skills tab opens with
  ///     them. Null means an empty list.</summary>
  public IReadOnlyList<SessionFileEntry>? GlobalSessionFiles { get; init; }

  /// <summary>The skill directories scanned for EVERY workspace. Null means an empty
  ///     list.</summary>
  public IReadOnlyList<SessionFileEntry>? GlobalSkillDirectories { get; init; }

  /// <summary>The workflow directories scanned for EVERY workspace. Null means an empty
  ///     list.</summary>
  public IReadOnlyList<SessionFileEntry>? GlobalWorkflowDirectories { get; init; }
}

internal sealed record SettingsUpdate(string? OpenRouterApiKey, CommitStyle CommitStyle,
    string? MaxConcurrentAgentsText = null, string? DefaultModelText = null,
    string? WatchdogTickText = null, string? WatchdogIdleText = null, string? WatchdogWrapUpText = null,
    string? OpenRouterBaseUrlText = null,
    bool ComputerUse = false,
    string? SkillRegistryDefaultTarget = null,
    string? OpenRouterManagementKey = null,
    string? RootTurnIdleText = null,
    string? RetentionWindowText = null,
    string? PathToolsText = null,
    IReadOnlyList<SessionFileEntry>? GlobalSessionFiles = null,
    IReadOnlyList<SessionFileEntry>? GlobalSkillDirectories = null,
    IReadOnlyList<SessionFileEntry>? GlobalWorkflowDirectories = null,
    string? CloudflareAccountId = null,
    string? CloudflareApiToken = null,
    string? CloudflareGatewayId = null,
    string? LocalServerBaseUrl = null,
    string? NarrationModelText = null);

/// <summary>View-model behind the settings modal: the API-key field, a reveal toggle,
///     and their shared validation.
///     Blank means cleared; whitespace inside a key is rejected — provider keys never
///     contain any. Pure state and commands; persistence and window closing belong to
///     the caller.</summary>
internal sealed partial class SettingsViewModel : ObservableObject
{
  /// <summary>Raised when the user confirms valid settings; carries the update. The
  ///     view closes the dialog with it.</summary>
  public event EventHandler<SettingsUpdate>? SaveRequested;

  public IRelayCommand SaveCommand { get; }

  /// <summary>The page the sidebar has selected.</summary>
  [ObservableProperty]
  public partial SettingsSection SelectedSection { get; set; }

  public bool IsApiKeysPage => SelectedSection == SettingsSection.ApiKeys;

  public bool IsSkillsPage => SelectedSection == SettingsSection.Skills;

  public bool IsLanguageServersPage => SelectedSection == SettingsSection.LanguageServers;

  public bool IsToolsPage => SelectedSection == SettingsSection.Tools;

  public bool IsAgentsPage => SelectedSection == SettingsSection.Agents;

  public bool IsAdvancedPage => SelectedSection == SettingsSection.Advanced;

  public bool IsGitPage => SelectedSection == SettingsSection.Git;

  public IRelayCommand ShowApiKeysPageCommand { get; }

  public IRelayCommand ShowSkillsPageCommand { get; }

  public IRelayCommand ShowLanguageServersPageCommand { get; }

  public IRelayCommand ShowToolsPageCommand { get; }

  public IRelayCommand ShowAgentsPageCommand { get; }

  public IRelayCommand ShowAdvancedPageCommand { get; }

  public IRelayCommand ShowGitPageCommand { get; }

  /// <summary>Runs the provider sign-in and writes the minted key into the field. The
  ///     field stays the single source of truth for what Save persists, so a sign-in that
  ///     succeeds and a key that is typed by hand take the same path out of this dialog.</summary>
  public IAsyncRelayCommand SignInCommand { get; }

  /// <summary>Clears the configured model key so the dialog is signed out. Save is what
  ///     removes the stored key; the field comes back as the paste path.</summary>
  public IRelayCommand SignOutCommand { get; }

  /// <summary>Pulls OpenRouter's model catalog with the key in the field, so the key is proven
  ///     and its models are in the search before the dialog is confirmed.</summary>
  public IAsyncRelayCommand TestOpenRouterCommand { get; }

  /// <summary>Pulls Cloudflare's model catalog with the account id and token in the fields.
  ///     </summary>
  public IAsyncRelayCommand TestCloudflareCommand { get; }

  /// <summary>Pulls the local server's model list with the address in the field, so a wrong
  ///     address or a server that is not running is caught here rather than on the first
  ///     turn.</summary>
  public IAsyncRelayCommand TestLocalServerCommand { get; }

  /// <summary>Probes the well-known loopback addresses for a local model server that answers
  ///     its model list. Detection reports what is running and configures nothing.</summary>
  public IAsyncRelayCommand DetectLocalServerCommand { get; }

  /// <summary>Fills the address field with the address one detected server answered on.</summary>
  public IRelayCommand<LocalServerCandidateRow> UseLocalServerCommand { get; }

  /// <summary>The three commit styles, in display order.</summary>
  public IReadOnlyList<CommitStyleOption> CommitStyles { get; } =
      [CommitStyleOption.Conventional, CommitStyleOption.Gitmoji, CommitStyleOption.None];

  /// <summary>The Tools tab's page, built per open so its scan reflects this machine now. Null
  ///     when the host wired no app preference store: the tab then says the selection cannot be
  ///     saved instead of offering ticks that would go nowhere.</summary>
  public ToolsSettingsViewModel? ToolsPage { get; }

  /// <summary>The Language servers tab's page, built per open so its statuses reflect this
  ///     machine now. Null when the host wired no language-server seams.</summary>
  public LanguageServersViewModel? LanguageServersPage { get; }

  /// <summary>Whether the Tools tab has a page to show.</summary>
  public bool HasToolsPage => ToolsPage is not null;

  /// <summary>Whether the Language servers tab has a page to show.</summary>
  public bool HasLanguageServersPage => LanguageServersPage is not null;

  /// <summary>The session-file rows loaded for EVERY workspace. App-wide, so they live in
  ///     this dialog rather than in the workspace settings surface.</summary>
  public ObservableCollection<SessionFileRow> GlobalSessionFiles { get; } = [];

  /// <summary>The skill-directory rows scanned for EVERY workspace.</summary>
  public ObservableCollection<SessionFileRow> GlobalSkillDirectories { get; } = [];

  /// <summary>The workflow-directory rows scanned for EVERY workspace.</summary>
  public ObservableCollection<SessionFileRow> GlobalWorkflowDirectories { get; } = [];

  /// <summary>The named problem with the last pick, or null. Rendered in the Skills tab so a
  ///     refused pick says why instead of adding a second row.</summary>
  [ObservableProperty]
  public partial string? FileError { get; set; }

  /// <summary>Raised when the user asks for a file picker (global session file).</summary>
  public event EventHandler? GlobalFilePickRequested;

  /// <summary>Raised when the user asks for a folder picker (global skill directory).</summary>
  public event EventHandler? GlobalSkillDirectoryPickRequested;

  /// <summary>Raised when the user asks for a folder picker (global workflow directory).</summary>
  public event EventHandler? GlobalWorkflowDirectoryPickRequested;

  public IRelayCommand PickGlobalFileCommand { get; }

  public IRelayCommand PickGlobalSkillDirectoryCommand { get; }

  public IRelayCommand PickGlobalWorkflowDirectoryCommand { get; }

  /// <summary>The stored ticked-tool value this dialog opened with. It is written back on Save
  ///     only when the Tools tab was actually loaded: an unread page has no rows, and its empty
  ///     answer must never delete a selection the user did not look at.</summary>
  private readonly string? _openingPathTools;

  /// <summary>Whether the dialog already probed the well-known addresses, so a page the user
  ///     comes back to is not probed a second time.</summary>
  private bool _localServerDetectionRan;

  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ValidationError))]
  [NotifyPropertyChangedFor(nameof(CanSave))]
  [NotifyPropertyChangedFor(nameof(IsSignedIn))]
  [NotifyPropertyChangedFor(nameof(ShowsKeyField))]
  [NotifyPropertyChangedFor(nameof(SignInStatus))]
  [NotifyPropertyChangedFor(nameof(ShowsSignInButton))]
  public partial string OpenRouterKey { get; set; }

  /// <summary>The Cloudflare account id as raw text - blank means cleared. The credential is
  ///     app-wide and is stored protected, exactly as the OpenRouter key is.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ValidationError))]
  [NotifyPropertyChangedFor(nameof(CanSave))]
  [NotifyPropertyChangedFor(nameof(HasCloudflareCredential))]
  [NotifyPropertyChangedFor(nameof(CloudflareStatus))]
  public partial string CloudflareAccountId { get; set; }

  /// <summary>The Cloudflare API token as raw text - blank means cleared. Masked by the same
  ///     password character as the OpenRouter key.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ValidationError))]
  [NotifyPropertyChangedFor(nameof(CanSave))]
  [NotifyPropertyChangedFor(nameof(HasCloudflareCredential))]
  [NotifyPropertyChangedFor(nameof(CloudflareStatus))]
  public partial string CloudflareApiToken { get; set; }

  /// <summary>The Cloudflare AI Gateway id as raw text - blank means calls go to Workers AI
  ///     directly. Optional: the credential is complete without it, so it gates neither Save nor
  ///     the vendor's availability.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ValidationError))]
  [NotifyPropertyChangedFor(nameof(CanSave))]
  public partial string CloudflareGatewayId { get; set; }

  /// <summary>The local model server's address as raw text - blank means the default, which is
  ///     LM Studio's. It is not a secret and needs no credential, so it is shown in the clear and
  ///     gates neither Save nor the vendor's availability.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ValidationError))]
  [NotifyPropertyChangedFor(nameof(CanSave))]
  [NotifyPropertyChangedFor(nameof(CanTestLocalServer))]
  public partial string LocalServerBaseUrl { get; set; }

  /// <summary>Whether both halves of the Cloudflare credential are present in the form. The
  ///     provider is offered only when both are, so the dialog states which half is missing
  ///     rather than leaving a user to guess why no Cloudflare model appears.</summary>
  public bool HasCloudflareCredential =>
      !string.IsNullOrWhiteSpace(CloudflareAccountId) && !string.IsNullOrWhiteSpace(CloudflareApiToken);

  /// <summary>The Cloudflare state in words: configured, or which half is missing.</summary>
  public string CloudflareStatus => (HasCloudflareCredential, IsCloudflareHalfFilled) switch
  {
    (true, _) => "Cloudflare is configured",
    (false, true) => "Cloudflare needs both an account id and an API token",
    _ => "No Cloudflare credential configured",
  };

  /// <summary>Whether exactly one half of the Cloudflare credential is filled in. A half-filled
  ///     credential configures nothing, and the dialog says so instead of saving silently.</summary>
  private bool IsCloudflareHalfFilled =>
      string.IsNullOrWhiteSpace(CloudflareAccountId) != string.IsNullOrWhiteSpace(CloudflareApiToken);

  /// <summary>The OpenRouter MANAGEMENT key (provisioning-key API) as raw text -
  ///     blank means cleared; the same no-internal-whitespace rule applies.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ValidationError))]
  [NotifyPropertyChangedFor(nameof(CanSave))]
  public partial string OpenRouterManagementKey { get; set; }

  /// <summary>Maximum concurrently running child agents as raw text — blank means the
  ///     shipped default (4); a non-blank value must be a positive integer.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ValidationError))]
  [NotifyPropertyChangedFor(nameof(CanSave))]
  public partial string MaxConcurrentAgentsText { get; set; }

  /// <summary>The default child-agent model as raw text — blank means no default
  ///     (spawns must then pass a model explicitly).</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ValidationError))]
  [NotifyPropertyChangedFor(nameof(CanSave))]
  public partial string DefaultModelText { get; set; }

  /// <summary>The model the change narration is asked through as raw text - blank means the
  ///     session's own model serves.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ValidationError))]
  [NotifyPropertyChangedFor(nameof(CanSave))]
  public partial string NarrationModelText { get; set; }

  /// <summary>True enables the 'computer' tool (desktop automation) for newly opened agents.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ValidationError))]
  [NotifyPropertyChangedFor(nameof(CanSave))]
  public partial bool ComputerUse { get; set; }

  /// <summary>The skill-registry default install target: unset / global / workspace.
  ///     Raw tri-state; strict parsing happens in AgentSettingsLoader at load.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ValidationError))]
  [NotifyPropertyChangedFor(nameof(CanSave))]
  public partial string SkillRegistryTarget { get; set; } = string.Empty;

  /// <summary>ComboBox index mirror of <see cref="SkillRegistryTarget"/>:
  ///     0 = unset, 1 = global, 2 = workspace; anything else renders as unset.</summary>
  public int SkillRegistryTargetIndex
  {
    get => SkillRegistryTarget switch
    {
      "global" => 1,
      "workspace" => 2,
      _ => 0,
    };
    set => SkillRegistryTarget = value switch
    {
      1 => "global",
      2 => "workspace",
      _ => string.Empty,
    };
  }

  /// <summary>The watchdog tick interval as raw text — blank means the watchdog
  ///     default; a non-blank value must be a positive constant-format duration
  ///     (a bare integer is rejected: TimeSpan would read it as days).</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ValidationError))]
  [NotifyPropertyChangedFor(nameof(CanSave))]
  public partial string WatchdogTickText { get; set; }

  /// <summary>The watchdog idle threshold as raw text — same rule as the tick
  ///     interval.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ValidationError))]
  [NotifyPropertyChangedFor(nameof(CanSave))]
  public partial string WatchdogIdleText { get; set; }

  /// <summary>The root-turn IDLE bound as raw text — blank means the default; a non-blank
  ///     value must be a positive constant-format duration (a bare integer is rejected:
  ///     TimeSpan would read it as days).</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ValidationError))]
  [NotifyPropertyChangedFor(nameof(CanSave))]
  public partial string RootTurnIdleText { get; set; }

  /// <summary>The maximum watchdog wrap-up attempts as raw text — blank means the  ///     watchdog default; a non-blank value must be a non-negative integer.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ValidationError))]
  [NotifyPropertyChangedFor(nameof(CanSave))]
  public partial string WatchdogWrapUpText { get; set; }

  /// <summary>How long persisted history is retained, as raw text — blank means the
  ///     default window; a non-blank value must be a positive duration, and '0' disables
  ///     retention.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ValidationError))]
  [NotifyPropertyChangedFor(nameof(CanSave))]
  public partial string RetentionWindowText { get; set; }

  /// <summary>The OpenRouter base URL as raw text — hosts remember exactly what the
  ///     user typed; a non-blank value must parse as an absolute URI.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ValidationError))]
  [NotifyPropertyChangedFor(nameof(CanSave))]
  public partial string OpenRouterBaseUrlText { get; set; }

  [ObservableProperty]
  public partial CommitStyleOption SelectedCommitStyle { get; set; }

  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(KeyPasswordChar))]
  public partial bool KeysVisible { get; set; }

  /// <summary>The workspace root the modal was opened for, or null when no tab was
  ///     selected. The modal edits no workspace-scoped list: this workspace's session files,
  ///     skill directories and trusted directories belong to the workspace settings window.</summary>
  public string? WorkspaceRoot { get; }

  private Func<Uri, IProviderSignIn>? ProviderSignInFactory { get; }

  /// <summary>The host's catalog probe, or null when it wired none.</summary>
  private Func<ProviderProbeRequest, CancellationToken, Task<Result<ProviderProbeResult>>>?
      ProviderProbe
  { get; }

  /// <summary>The host's local-server discovery, or null when it wired none.</summary>
  private Func<CancellationToken, Task<IReadOnlyList<DiscoveredLocalServer>>>?
      LocalServerDiscovery
  { get; }

  /// <summary>The sign-in for the base URL currently in the form, or null when this host
  ///     offers none (tests, and any host that has not wired the flow) - the dialog then
  ///     shows no sign-in button and the key field is the only way in.
  ///     <para>BUILT FROM THE FIELD, NOT FROM A SNAPSHOT: a host pointed at a proxy must
  ///     authorize against the host it will actually call, and the base URL is editable in
  ///     this same dialog.</para></summary>
  public IProviderSignIn? ProviderSignIn => ProviderSignInFactory?.Invoke(EffectiveBaseUrl);

  /// <summary>The provider host the sign-in authorizes against: the form's base URL when it
  ///     parses, the provider default otherwise (a malformed URL is the field's own
  ///     validation error, not a reason to refuse a sign-in).</summary>
  private Uri EffectiveBaseUrl =>
      Uri.TryCreate(OpenRouterBaseUrlText.Trim(), UriKind.Absolute, out Uri? parsed)
          ? parsed
          : new Uri(OpenRouterSettings.DefaultBaseUrl);

  /// <summary>Whether a model key is configured in the form. The dialog states this
  ///     instead of showing a masked field the user can neither read nor act on.</summary>
  public bool IsSignedIn => !string.IsNullOrWhiteSpace(OpenRouterKey);

  /// <summary>Whether the key field is shown: only while nothing is configured, where it
  ///     is the paste path beside sign-in.</summary>
  public bool ShowsKeyField => !IsSignedIn;

  /// <summary>The sign-in state in words, shown beside the button.</summary>
  public string SignInStatus => IsSignedIn ? "Signed in to OpenRouter" : "Not signed in";

  /// <summary>Whether the sign-in button is offered: the host wired the seam and no key is
  ///     configured yet. A signed-in dialog offers sign-out instead.</summary>
  public bool ShowsSignInButton => ProviderSignIn is not null && !IsSignedIn;

  /// <summary>True while a sign-in is in flight: the button is disabled and its label says
  ///     what is happening, so a second click cannot start a second attempt.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(SignInLabel))]
  public partial bool IsSigningIn { get; set; }

  /// <summary>The sign-in button's label, which states the wait rather than leaving the
  ///     user watching a disabled button.</summary>
  public string SignInLabel => IsSigningIn ? "Waiting for browser..." : "Sign in with OpenRouter";

  /// <summary>The sign-in failure to show under the button, or null when the last attempt
  ///     succeeded (or none ran).</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(HasSignInError))]
  public partial string? SignInError { get; set; }

  /// <summary>Whether <see cref="SignInError"/> has something to show.</summary>
  public bool HasSignInError => SignInError is not null;

  /// <summary>What the last OpenRouter test found, or null when none ran. It states the model
  ///     count on success and the provider's own refusal on failure, so a key that is wrong
  ///     says why rather than leaving the user to guess.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(HasOpenRouterTestResult))]
  public partial string? OpenRouterTestResult { get; set; }

  /// <summary>Whether <see cref="OpenRouterTestResult"/> has something to show.</summary>
  public bool HasOpenRouterTestResult => OpenRouterTestResult is not null;

  /// <summary>What the last Cloudflare test found, or null when none ran.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(HasCloudflareTestResult))]
  public partial string? CloudflareTestResult { get; set; }

  /// <summary>Whether <see cref="CloudflareTestResult"/> has something to show.</summary>
  public bool HasCloudflareTestResult => CloudflareTestResult is not null;

  /// <summary>True while an OpenRouter test is in flight: the button is disabled and says what
  ///     it is doing, so a second click cannot start a second pull.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(OpenRouterTestLabel))]
  public partial bool IsTestingOpenRouter { get; set; }

  /// <summary>The OpenRouter test button's label, which states the wait rather than leaving the
  ///     user watching a disabled button.</summary>
  public string OpenRouterTestLabel => IsTestingOpenRouter ? "Testing..." : "Test";

  /// <summary>True while a Cloudflare test is in flight.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(CloudflareTestLabel))]
  public partial bool IsTestingCloudflare { get; set; }

  /// <summary>The Cloudflare test button's label.</summary>
  public string CloudflareTestLabel => IsTestingCloudflare ? "Testing..." : "Test";

  /// <summary>Whether the OpenRouter test is offered: the host wired a probe and a key is in the
  ///     field. A blank field has nothing to test, and the button's absence says so.</summary>
  public bool CanTestOpenRouter =>
      ProviderProbe is not null && IsSignedIn && !IsTestingOpenRouter;

  /// <summary>Whether the Cloudflare test is offered: the host wired a probe and both halves of
  ///     the credential are in the form.</summary>
  public bool CanTestCloudflare =>
      ProviderProbe is not null && HasCloudflareCredential && !IsTestingCloudflare;

  /// <summary>What the last local-server test found, or null when none ran.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(HasLocalServerTestResult))]
  public partial string? LocalServerTestResult { get; set; }

  /// <summary>Whether <see cref="LocalServerTestResult"/> has something to show.</summary>
  public bool HasLocalServerTestResult => LocalServerTestResult is not null;

  /// <summary>True while a local-server test is in flight.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(LocalServerTestLabel))]
  public partial bool IsTestingLocalServer { get; set; }

  /// <summary>The local-server test button's label.</summary>
  public string LocalServerTestLabel => IsTestingLocalServer ? "Testing..." : "Test";

  /// <summary>Whether the local-server test is offered: the host wired a probe. There is no
  ///     credential to check, so the address alone is enough to try.</summary>
  public bool CanTestLocalServer => ProviderProbe is not null && !IsTestingLocalServer;

  /// <summary>The local model servers the last detection found, in the order they were probed.
  ///     Empty until a detection ran.</summary>
  public ObservableCollection<LocalServerCandidateRow> LocalServerCandidates { get; } = [];

  /// <summary>What the last detection found, or null when none ran.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(HasLocalServerDetectResult))]
  public partial string? LocalServerDetectResult { get; set; }

  /// <summary>Whether <see cref="LocalServerDetectResult"/> has something to show.</summary>
  public bool HasLocalServerDetectResult => LocalServerDetectResult is not null;

  /// <summary>True while a detection is in flight.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(LocalServerDetectLabel))]
  public partial bool IsDetectingLocalServer { get; set; }

  /// <summary>The Detect button's label.</summary>
  public string LocalServerDetectLabel => IsDetectingLocalServer ? "Detecting..." : "Detect";

  /// <summary>Whether Detect is offered: the host wired a discovery and none is running.</summary>
  public bool CanDetectLocalServer => LocalServerDiscovery is not null && !IsDetectingLocalServer;

  /// <summary>Whether a workspace is open.</summary>
  public bool HasWorkspace => WorkspaceRoot is not null;

  /// <summary>The mask the settings window applies to both key fields; null-mask char
  ///     when revealed.</summary>
  public char KeyPasswordChar => KeysVisible ? default : '•';

  /// <summary>Save is only actionable when both fields validate.</summary>
  public bool CanSave => ValidationError is null;

  /// <summary>The first validation problem across all fields, or null when clean.</summary>
  public string? ValidationError =>
      Validate(OpenRouterKey)
      ?? Validate(OpenRouterManagementKey)
      ?? ValidateCloudflare()
      ?? ValidateLocalServerAddress()
      ?? ValidateMaxConcurrent(MaxConcurrentAgentsText)
      ?? ValidateDuration(WatchdogTickText, "Tick interval")
      ?? ValidateDuration(WatchdogIdleText, "Idle threshold")
      ?? ValidateWrapUp(WatchdogWrapUpText)
      ?? ValidateDuration(RootTurnIdleText, "Root turn idle bound")
      ?? ValidateRetentionWindow(RetentionWindowText)
      ?? ValidateLabeledBaseUrl(OpenRouterBaseUrlText, "OpenRouter base URL");

  public SettingsViewModel(SettingsValues values)
  {
    ArgumentNullException.ThrowIfNull(values);
    // The command exists before the observable properties: setting those raises
    // the changed hooks, which requery save availability. The guard in the action
    // is load-bearing: ICommand.Execute does not consult CanExecute, and a disabled
    // button is only one of several ways this command can be invoked.
    SignInCommand = new AsyncRelayCommand(SignInAsync, () => CanSignIn);
    TestOpenRouterCommand = new AsyncRelayCommand(TestOpenRouterAsync, () => CanTestOpenRouter);
    TestCloudflareCommand = new AsyncRelayCommand(TestCloudflareAsync, () => CanTestCloudflare);
    TestLocalServerCommand = new AsyncRelayCommand(TestLocalServerAsync, () => CanTestLocalServer);
    DetectLocalServerCommand = new AsyncRelayCommand(DetectLocalServerAsync, () => CanDetectLocalServer);
    UseLocalServerCommand = new RelayCommand<LocalServerCandidateRow>(UseLocalServer);
    ShowApiKeysPageCommand = new RelayCommand(() => SelectedSection = SettingsSection.ApiKeys);
    ShowSkillsPageCommand = new RelayCommand(() => SelectedSection = SettingsSection.Skills);
    ShowLanguageServersPageCommand = new RelayCommand(() => SelectedSection = SettingsSection.LanguageServers);
    ShowToolsPageCommand = new RelayCommand(() => SelectedSection = SettingsSection.Tools);
    ShowAgentsPageCommand = new RelayCommand(() => SelectedSection = SettingsSection.Agents);
    ShowAdvancedPageCommand = new RelayCommand(() => SelectedSection = SettingsSection.Advanced);
    ShowGitPageCommand = new RelayCommand(() => SelectedSection = SettingsSection.Git);
    PickGlobalFileCommand = new RelayCommand(() => GlobalFilePickRequested?.Invoke(this, EventArgs.Empty));
    PickGlobalSkillDirectoryCommand = new RelayCommand(
        () => GlobalSkillDirectoryPickRequested?.Invoke(this, EventArgs.Empty));
    PickGlobalWorkflowDirectoryCommand = new RelayCommand(
        () => GlobalWorkflowDirectoryPickRequested?.Invoke(this, EventArgs.Empty));
    SignOutCommand = new RelayCommand(
        () =>
        {
          OpenRouterKey = string.Empty;
          SignInError = null;
        },
        () => IsSignedIn);
    SaveCommand = new RelayCommand(
        () =>
        {
          if (CanSave)
          {
            SaveRequested?.Invoke(this, BuildUpdate());
          }
        },
        () => CanSave);
    // Read-only properties: they must be assigned in the constructor body.
    WorkspaceRoot = values.WorkspaceRoot;
    ProviderSignInFactory = values.ProviderSignInFactory;
    ProviderProbe = values.ProviderProbe;
    LocalServerDiscovery = values.LocalServerDiscovery;
    ToolsPage = values.ToolsPage?.Invoke();
    LanguageServersPage = values.LanguageServersPage?.Invoke();
    _openingPathTools = values.PathToolsText;
    SeedGlobalRows(GlobalSessionFiles, values.GlobalSessionFiles);
    SeedGlobalRows(GlobalSkillDirectories, values.GlobalSkillDirectories);
    SeedGlobalRows(GlobalWorkflowDirectories, values.GlobalWorkflowDirectories);
    SeedFrom(values);
  }

  /// <summary>The update a confirmed Save carries: every field of the form, normalized.
  ///     Extracted from the constructor because S1541 counts the null-conditionals and the row
  ///     projections as branches.</summary>
  private SettingsUpdate BuildUpdate() => new(
      Normalize(OpenRouterKey), SelectedCommitStyle.Style,
      Normalize(MaxConcurrentAgentsText), Normalize(DefaultModelText),
      Normalize(WatchdogTickText), Normalize(WatchdogIdleText), Normalize(WatchdogWrapUpText),
      Normalize(OpenRouterBaseUrlText), ComputerUse,
      CloudflareAccountId: Normalize(CloudflareAccountId),
      CloudflareApiToken: Normalize(CloudflareApiToken),
      CloudflareGatewayId: Normalize(CloudflareGatewayId),
      LocalServerBaseUrl: Normalize(LocalServerBaseUrl),
      NarrationModelText: Normalize(NarrationModelText),
      SkillRegistryDefaultTarget: SkillRegistryTarget,
      OpenRouterManagementKey: Normalize(OpenRouterManagementKey),
      RootTurnIdleText: Normalize(RootTurnIdleText),
      RetentionWindowText: Normalize(RetentionWindowText),
      PathToolsText: PathToolsTextForSave(),
      GlobalSessionFiles: [.. GlobalSessionFiles.Select(
          row => new SessionFileEntry(row.Path, row.Enabled))],
      GlobalSkillDirectories: [.. GlobalSkillDirectories.Select(
          row => new SessionFileEntry(row.Path, row.Enabled))],
      GlobalWorkflowDirectories: [.. GlobalWorkflowDirectories.Select(
          row => new SessionFileEntry(row.Path, row.Enabled))]);

  /// <summary>Reads the machine state both embedded pages need, once, when the dialog opens.
  ///     The PATH scan costs seconds and the language-server read probes this machine, so
  ///     neither belongs to app launch - and both belong to the dialog rather than to a
  ///     window opened over it.
  ///     <para>BEST EFFORT: a page that fails to read states its own failure, and the rest of
  ///     the dialog stays usable.</para></summary>
  public async Task LoadPagesAsync()
  {
    if (ToolsPage is { } tools)
    {
      await tools.LoadAsync().ConfigureAwait(true);
    }

    if (LanguageServersPage is { } languages)
    {
      await languages.LoadAsync().ConfigureAwait(true);
    }

    await DetectIfAddressBlankAsync().ConfigureAwait(true);
  }

  /// <summary>The ticked-tool value this save writes: the page's selection when the page was
  ///     loaded, and the value the dialog opened with otherwise. Null means nothing is ticked,
  ///     which the shell persists as a delete.</summary>
  private string? PathToolsTextForSave()
  {
    if (ToolsPage is not { IsLoaded: true } page)
    {
      return _openingPathTools;
    }

    IReadOnlyList<string> selected = page.SelectedNames();
    return selected.Count == 0 ? null : PathToolPreferences.Serialize(selected);
  }

  /// <summary>Runs the provider sign-in and puts the minted key in the field. The key
  ///     is NOT persisted here: Save persists whatever the field holds, so a sign-in and a
  ///     typed key leave the dialog the same way, and a user who signs in and then cancels
  ///     keeps the key they had. A host that wires no sign-in seam shows no button.</summary>
  private async Task SignInAsync()
  {
    if (ProviderSignIn is not { } signIn)
    {
      return;
    }

    IsSigningIn = true;
    SignInError = null;
    try
    {
      Result<string> outcome = await signIn.SignInAsync(CancellationToken.None);
      if (outcome.IsSuccess)
      {
        OpenRouterKey = outcome.Value;
      }
      else
      {
        SignInError = outcome.Error.Message;
      }
    }
    finally
    {
      IsSigningIn = false;
    }
  }

  /// <summary>Sign-in is offered only when the host wired the seam, no attempt is already
  ///     running, and no key is configured (a signed-in dialog offers sign-out).</summary>
  private bool CanSignIn => ProviderSignIn is not null && !IsSigningIn && !IsSignedIn;

  /// <summary>Pulls OpenRouter's catalog with the key in the field and states what it found.
  ///     <para>THE PULL IS THE TEST: a key that answers with models is proven, and the same pull
  ///     is what puts those models in the model search - a separate 'is this key valid' call
  ///     would prove the key and still leave the search empty until the app was restarted.
  ///     </para></summary>
  private async Task TestOpenRouterAsync()
  {
    if (ProviderProbe is not { } probe)
    {
      return;
    }

    IsTestingOpenRouter = true;
    OpenRouterTestResult = null;
    try
    {
      Result<ProviderProbeResult> outcome = await probe(
          new ProviderProbeRequest(ModelVendors.OpenRouter, OpenRouterBaseUrl: EffectiveBaseUrl),
          CancellationToken.None);
      OpenRouterTestResult = outcome.IsSuccess
          ? outcome.Value.Summary
          : $"OpenRouter could not be read: {outcome.Error.Message}";
    }
    finally
    {
      IsTestingOpenRouter = false;
    }
  }

  /// <summary>Pulls Cloudflare's catalog with the account id and token in the fields and states
  ///     what it found.</summary>
  private async Task TestCloudflareAsync()
  {
    if (ProviderProbe is not { } probe)
    {
      return;
    }

    IsTestingCloudflare = true;
    CloudflareTestResult = null;
    try
    {
      Result<ProviderProbeResult> outcome = await probe(
          new ProviderProbeRequest(ModelVendors.Cloudflare, CloudflareAccountId.Trim(),
              CloudflareApiToken.Trim()),
          CancellationToken.None);
      CloudflareTestResult = outcome.IsSuccess
          ? outcome.Value.Summary
          : $"Cloudflare could not be read: {outcome.Error.Message}";
    }
    finally
    {
      IsTestingCloudflare = false;
    }
  }

  /// <summary>Pulls the local server's model list with the address in the field and states
  ///     what it found.</summary>
  private async Task TestLocalServerAsync()
  {
    if (ProviderProbe is not { } probe)
    {
      return;
    }

    IsTestingLocalServer = true;
    LocalServerTestResult = null;
    try
    {
      // THE ADDRESS IS THE FORM'S, AND A BLANK ONE IS NOT A DEFAULT: the probe is asked to read
      // the server the user named, so an empty field reports that no server is configured rather
      // than testing LM Studio on the user's behalf.
      Result<ProviderProbeResult> outcome = await probe(
          new ProviderProbeRequest(ModelVendors.Local,
              LocalServerAddress: LocalServerAddressOrNull()),
          CancellationToken.None);
      LocalServerTestResult = outcome.IsSuccess
          ? outcome.Value.Summary
          : $"The local model server could not be read: {outcome.Error.Message}";
    }
    finally
    {
      IsTestingLocalServer = false;
    }
  }

  /// <summary>Probes the well-known loopback addresses and lists the servers that answered.
  ///     <para>A DETECTION CONFIGURES NOTHING: it reports what is running, and the vendor stays
  ///     unconfigured until the address field holds an address and the dialog is saved.</para>
  ///     </summary>
  private async Task DetectLocalServerAsync()
  {
    if (LocalServerDiscovery is not { } discover)
    {
      return;
    }

    IsDetectingLocalServer = true;
    LocalServerDetectResult = null;
    try
    {
      IReadOnlyList<DiscoveredLocalServer> found =
          await discover(CancellationToken.None).ConfigureAwait(true);
      LocalServerCandidates.Clear();
      foreach (DiscoveredLocalServer server in found)
      {
        LocalServerCandidates.Add(new LocalServerCandidateRow(server.Name,
            server.AddressText, server.ModelCountText));
      }

      LocalServerDetectResult = found.Count == 0
          ? "No local model server answered on the well-known addresses."
          : "Use one of these servers, or enter its address yourself.";
    }
    // Named decision (CA1031): the discovery is a host-supplied seam, and a surface that
    // crashed the dialog over a probe is worse than one that states the probe failed.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
    {
      LocalServerDetectResult = $"Detection failed: {ex.Message}";
    }
    finally
    {
      IsDetectingLocalServer = false;
    }
  }

  /// <summary>Runs one detection when the card is shown with a blank address, so a user who
  ///     already has a local server running sees it without pressing anything. An address
  ///     already in the field is the user's own statement and is never probed over.
  ///     </summary>
  private async Task DetectIfAddressBlankAsync()
  {
    if (LocalServerDiscovery is null
        || _localServerDetectionRan
        || !string.IsNullOrWhiteSpace(LocalServerBaseUrl))
    {
      return;
    }

    _localServerDetectionRan = true;
    await DetectLocalServerAsync().ConfigureAwait(true);
  }

  /// <summary>Fills the address field with the address a detected server answered on.</summary>
  /// <param name="row">The detected server the user chose, or null when none was named.</param>
  private void UseLocalServer(LocalServerCandidateRow? row)
  {
    if (row is not null)
    {
      LocalServerBaseUrl = row.Address;
    }
  }

  /// <summary>Seeds every observable property from the opening values. Runs AFTER
  ///     SaveCommand exists: each assignment raises the changed hooks, which requery
  ///     save availability.</summary>
  private void SeedFrom(SettingsValues values)
  {
    SeedKeys(values);
    SeedAgentKnobs(values);
    SelectedCommitStyle = StyleFor(values.CommitStyle);
  }

  private void SeedKeys(SettingsValues values)
  {
    OpenRouterKey = values.OpenRouterKey ?? string.Empty;
    OpenRouterManagementKey = values.OpenRouterManagementKey ?? string.Empty;
    CloudflareAccountId = values.CloudflareAccountId ?? string.Empty;
    CloudflareApiToken = values.CloudflareApiToken ?? string.Empty;
    CloudflareGatewayId = values.CloudflareGatewayId ?? string.Empty;
    LocalServerBaseUrl = values.LocalServerBaseUrl ?? string.Empty;
    OpenRouterBaseUrlText = values.OpenRouterBaseUrlText ?? string.Empty;
    SkillRegistryTarget = values.SkillRegistryDefaultTarget ?? string.Empty;
  }

  private void SeedAgentKnobs(SettingsValues values)
  {
    MaxConcurrentAgentsText = values.MaxConcurrentAgentsText ?? string.Empty;
    DefaultModelText = values.DefaultModelText ?? string.Empty;
    NarrationModelText = values.NarrationModelText ?? string.Empty;
    ComputerUse = values.ComputerUse;
    WatchdogTickText = values.WatchdogTickText ?? string.Empty;
    RootTurnIdleText = values.RootTurnIdleText ?? string.Empty;
    WatchdogIdleText = values.WatchdogIdleText ?? string.Empty;
    WatchdogWrapUpText = values.WatchdogWrapUpText ?? string.Empty;
    RetentionWindowText = values.RetentionWindowText ?? string.Empty;
  }

  /// <summary>Appends one persisted entry list as checked rows.</summary>
  private static void SeedGlobalRows(ObservableCollection<SessionFileRow> rows,
      IReadOnlyList<SessionFileEntry>? entries)
  {
    foreach (SessionFileEntry entry in entries ?? [])
    {
      rows.Add(new SessionFileRow(entry.Path, entry.Enabled));
    }
  }

  private static CommitStyleOption StyleFor(CommitStyle style) => style switch
  {
    CommitStyle.Conventional => CommitStyleOption.Conventional,
    CommitStyle.Gitmoji => CommitStyleOption.Gitmoji,
    CommitStyle.None => CommitStyleOption.None,
    _ => CommitStyleOption.Conventional, // unnamed enum values cannot occur across the typed boundary
  };

  partial void OnSelectedSectionChanged(SettingsSection value)
  {
    if (value == SettingsSection.ApiKeys)
    {
      _ = DetectIfAddressBlankAsync();
    }

    OnPropertyChanged(nameof(IsApiKeysPage));
    OnPropertyChanged(nameof(IsSkillsPage));
    OnPropertyChanged(nameof(IsLanguageServersPage));
    OnPropertyChanged(nameof(IsToolsPage));
    OnPropertyChanged(nameof(IsAgentsPage));
    OnPropertyChanged(nameof(IsAdvancedPage));
    OnPropertyChanged(nameof(IsGitPage));
  }

  // Validation edits must requery the Save button's CanExecute.
  partial void OnOpenRouterKeyChanged(string value)
  {
    SaveCommand.NotifyCanExecuteChanged();
    SignOutCommand.NotifyCanExecuteChanged();
    SignInCommand.NotifyCanExecuteChanged();
    TestOpenRouterCommand.NotifyCanExecuteChanged();
    // A result describes the key that produced it, so editing the key retires it rather than
    // leaving a stale verdict beside a value it never tested.
    OpenRouterTestResult = null;
  }

  partial void OnIsTestingOpenRouterChanged(bool value) =>
      TestOpenRouterCommand.NotifyCanExecuteChanged();

  partial void OnIsTestingCloudflareChanged(bool value) =>
      TestCloudflareCommand.NotifyCanExecuteChanged();

  partial void OnIsTestingLocalServerChanged(bool value) =>
      TestLocalServerCommand.NotifyCanExecuteChanged();

  partial void OnIsDetectingLocalServerChanged(bool value) =>
      DetectLocalServerCommand.NotifyCanExecuteChanged();

  partial void OnLocalServerBaseUrlChanged(string value)
  {
    SaveCommand.NotifyCanExecuteChanged();
    TestLocalServerCommand.NotifyCanExecuteChanged();
    LocalServerTestResult = null;
  }

  partial void OnIsSigningInChanged(bool value) => SignInCommand.NotifyCanExecuteChanged();

  partial void OnOpenRouterManagementKeyChanged(string value) => SaveCommand.NotifyCanExecuteChanged();

  partial void OnCloudflareAccountIdChanged(string value) => OnCloudflareCredentialChanged();

  partial void OnCloudflareApiTokenChanged(string value) => OnCloudflareCredentialChanged();

  partial void OnCloudflareGatewayIdChanged(string value) => SaveCommand.NotifyCanExecuteChanged();

  /// <summary>Both halves of the Cloudflare credential are one fact, so editing either requeries
  ///     the same commands and retires the same result.</summary>
  private void OnCloudflareCredentialChanged()
  {
    SaveCommand.NotifyCanExecuteChanged();
    TestCloudflareCommand.NotifyCanExecuteChanged();
    CloudflareTestResult = null;
  }

  partial void OnMaxConcurrentAgentsTextChanged(string value) => SaveCommand.NotifyCanExecuteChanged();

  partial void OnDefaultModelTextChanged(string value) => SaveCommand.NotifyCanExecuteChanged();

  partial void OnNarrationModelTextChanged(string value) => SaveCommand.NotifyCanExecuteChanged();

  partial void OnWatchdogTickTextChanged(string value) => SaveCommand.NotifyCanExecuteChanged();

  partial void OnRootTurnIdleTextChanged(string value) => SaveCommand.NotifyCanExecuteChanged();

  partial void OnWatchdogIdleTextChanged(string value) => SaveCommand.NotifyCanExecuteChanged();

  partial void OnWatchdogWrapUpTextChanged(string value) => SaveCommand.NotifyCanExecuteChanged();

  partial void OnOpenRouterBaseUrlTextChanged(string value) => SaveCommand.NotifyCanExecuteChanged();

  /// <summary>Feeds a picked global session-file path back in. A cancelled pick (null/blank)
  ///     changes nothing; a duplicate is a named error.</summary>
  public void SetPickedGlobalFile(string? path) => SetPicked(path, GlobalSessionFiles, "session file");

  /// <summary>Feeds a picked global skill-directory path back in.</summary>
  public void SetPickedGlobalSkillDirectory(string? path) =>
      SetPicked(path, GlobalSkillDirectories, "skill directory");

  /// <summary>Feeds a picked global workflow-directory path back in.</summary>
  public void SetPickedGlobalWorkflowDirectory(string? path) =>
      SetPicked(path, GlobalWorkflowDirectories, "workflow directory");

  [RelayCommand]
  private void RemoveGlobalFile(SessionFileRow row) => _ = GlobalSessionFiles.Remove(row);

  [RelayCommand]
  private void RemoveGlobalSkillDirectory(SessionFileRow row) => _ = GlobalSkillDirectories.Remove(row);

  [RelayCommand]
  private void RemoveGlobalWorkflowDirectory(SessionFileRow row) =>
      _ = GlobalWorkflowDirectories.Remove(row);

  /// <summary>Validates one picked path and appends a checked row. Pickers return absolute
  ///     paths by construction, so the only named failure is a duplicate (case-insensitive,
  ///     full-path normalized) - never a silent second row.</summary>
  private void SetPicked(string? path, ObservableCollection<SessionFileRow> rows, string kind)
  {
    string trimmed = path?.Trim() ?? string.Empty;
    if (trimmed.Length == 0)
    {
      return; // cancelled pick - no-op
    }

    string normalized = Path.GetFullPath(trimmed);
    if (rows.Any(r => string.Equals(Path.GetFullPath(r.Path), normalized, StringComparison.OrdinalIgnoreCase)))
    {
      FileError = $"The {kind} is already configured: '{trimmed}'.";
      return;
    }

    FileError = null;
    rows.Add(new SessionFileRow(trimmed, Enabled: true));
  }

  /// <summary>Returns the validation problem with <paramref name="key"/>, or null when
  ///     it is a legal entry: blank (cleared), or a trimmed non-empty value with no
  ///     internal whitespace.</summary>
  private static string? Validate(string key)
  {
    string trimmed = key.Trim();
    if (trimmed.Length == 0)
    {
      return null; // blank clears the key — legal
    }

    return trimmed.Any(char.IsWhiteSpace)
        ? "API keys cannot contain whitespace."
        : null;
  }

  /// <summary>The local-server address's problem, or null when it is usable. A blank address is
  ///     an unconfigured vendor rather than an error - the field is optional, and leaving it
  ///     empty simply keeps that provider out of the model search. Anything else must be an
  ///     absolute http or https URL, and the refusal names the value so it can be corrected.
  ///     </summary>
  private string? ValidateLocalServerAddress()
      // A BLANK FIELD IS NO VENDOR, not a default: the provider is simply absent from the model
      // search until an address is entered, so an empty field is a legal state rather than a
      // problem to report.
      => Normalize(LocalServerBaseUrl) is { } address ? RefuseBadAddress(address) : null;

  /// <summary>The refusal for an address that is not an absolute http or https URL, or null when
  ///     it is usable.</summary>
  /// <param name="address">The trimmed address text.</param>
  private static string? RefuseBadAddress(string address)
      => LocalServerConfiguration.TryParse(address, out _, out string? error) ? null : error;

  /// <summary>The address the local-server test reads, or null when the field holds none. A
  ///     blank field is not LM Studio's default: the test reads the server the user named, and
  ///     an unconfigured vendor is what an empty field means.</summary>
  private Uri? LocalServerAddressOrNull()
      => Uri.TryCreate(Normalize(LocalServerBaseUrl), UriKind.Absolute, out Uri? parsed)
          ? parsed
          : null;

  /// <summary>The first validation problem among the three Cloudflare fields, or null when
  ///     clean. The gateway id is optional but is not whitespace-bearing either: it travels as a
  ///     header value, where a space would be a malformed request rather than a typo.
  ///     </summary>
  private string? ValidateCloudflare() =>
      Validate(CloudflareAccountId)
      ?? Validate(CloudflareApiToken)
      ?? Validate(CloudflareGatewayId);

  /// <summary>Returns the validation problem with a labeled base-URL text, or null
  ///     when it is a legal entry: blank (cleared), or an absolute URI — the same rule
  ///     the loader's <see cref="AgentSettingsLoader.BindBaseUrl"/> enforces at load
  ///     time, surfaced here so the error shows before the dialog closes. Every
  ///     provider base-URL field shares it.</summary>
  private static string? ValidateLabeledBaseUrl(string text, string label)
  {
    string trimmed = text.Trim();
    if (trimmed.Length == 0)
    {
      return null; // blank clears the base URL — legal (provider default applies)
    }

    return Uri.TryCreate(trimmed, UriKind.Absolute, out _)
        ? null
        : $"{label} is not a valid absolute URI: '{trimmed}'.";
  }

  /// <summary>Returns the validation problem with the max-concurrent-agents text, or
  ///     null when it is a legal entry: blank (the shipped default of 4 applies), or a
  ///     positive integer — the same rule
  ///     <see cref="AgentRunConfiguration.Bind"/> enforces at load time.</summary>
  private static string? ValidateMaxConcurrent(string text)
  {
    string trimmed = text.Trim();
    if (trimmed.Length == 0)
    {
      return null; // blank = shipped default (4)
    }

    bool legal = int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 1;
    return legal
        ? null
        : "Max concurrent agents must be a positive integer.";
  }

  /// <summary>Returns the validation problem with a watchdog duration text, or null
  ///     when it is a legal entry: blank (the watchdog default applies), or a positive
  ///     constant-format duration. A bare integer is rejected by name — TimeSpan would
  ///     silently read it as DAYS — the same named decision
  ///     <see cref="AgentRunConfiguration.BindWatchdog"/> makes at load time.</summary>
  private static string? ValidateDuration(string text, string label)
  {
    string trimmed = text.Trim();
    if (trimmed.Length == 0)
    {
      return null; // blank = watchdog default
    }

    bool bareInteger = trimmed.All(char.IsDigit);
    if (bareInteger)
    {
      return $"{label} must carry units (e.g. '00:00:02'); the bare integer '{trimmed}' would bind as days.";
    }

    bool legal = TimeSpan.TryParseExact(trimmed, ["c", "g"], CultureInfo.InvariantCulture,
        TimeSpanStyles.None, out TimeSpan d) && d > TimeSpan.Zero;
    return legal
        ? null
        : $"{label} must be a positive duration in constant format (e.g. '00:00:02').";
  }

  /// <summary>Returns the validation problem with the retention window text, or null when it
  ///     is a legal entry: blank (the thirty-day default applies), '0' (retention disabled), or a
  ///     positive constant-format duration.
  ///     <para>ZERO IS A LEGAL ENTRY HERE, unlike every other duration on this page: disabling
  ///     retention is a setting, and refusing it would leave a user with no way to stop the
  ///     sweep except by deleting a preference row.</para></summary>
  private static string? ValidateRetentionWindow(string text)
  {
    string trimmed = text.Trim();
    if (trimmed.Length == 0 || trimmed == "0")
    {
      return null;
    }

    if (trimmed.All(char.IsDigit))
    {
      return $"Retention window must carry units (e.g. '30.00:00:00'); the bare integer '{trimmed}' would bind as days.";
    }

    bool legal = TimeSpan.TryParseExact(trimmed, ["c", "g"], CultureInfo.InvariantCulture,
        TimeSpanStyles.None, out TimeSpan window) && window > TimeSpan.Zero;
    return legal
        ? null
        : "Retention window must be a positive duration in constant format, or '0' to disable it.";
  }

  /// <summary>Returns the validation problem with the wrap-up-attempts text, or null
  ///     when it is a legal entry: blank (the watchdog default applies), or a
  ///     non-negative integer — the same rule
  ///     <see cref="AgentRunConfiguration.BindWatchdog"/> enforces at load time.</summary>
  private static string? ValidateWrapUp(string text)
  {
    string trimmed = text.Trim();
    if (trimmed.Length == 0)
    {
      return null;
    }

    bool legal = int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 0;
    return legal
        ? null
        : "Max wrap-up attempts must be a non-negative integer.";
  }

  private static string? Normalize(string? key)
  {
    string trimmed = key?.Trim() ?? string.Empty;
    return trimmed.Length == 0 ? null : trimmed;
  }
}
