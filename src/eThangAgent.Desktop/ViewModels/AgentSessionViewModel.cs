using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using eThangAgent.Agent.Application;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.Streaming;
using eThangAgent.Lsp.ACL;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain;
using eThangAgent.Transport.ACL;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>Construction options for <see cref="AgentSessionViewModel"/>. The workspace
///     root is required identity; every other member is an optional seam whose null
///     keeps the built-in default exactly as the former absent parameter did::
///     a calling-thread stream sink, no inbox (steering rejected
///     with a notice), no child runtime (stop never interrupts children), no status
///     model updater, and no model preferences (pickers report unavailable).</summary>
internal sealed record AgentSessionViewModelOptions
{
  /// <summary>The workspace directory this agent works from (tab subtitle and title).</summary>
  public required string WorkspaceRoot { get; init; }

  /// <summary>Applies stream events; default applies on the calling thread (adequate
  ///     for unit tests — production passes UI-thread marshaling).</summary>
  public Func<UiStreamEvent, Task>? UiStreamSink { get; init; }

  /// <summary>The session steering inbox.</summary>
  public IAgentInbox? Inbox { get; init; }

  /// <summary>The session's child-agent runtime.</summary>
  public IAgentRuntime? ChildRuntime { get; init; }

  /// <summary>Updates the status bar when root model resolution picks a model.</summary>
  public Action<string>? StatusModelUpdater { get; init; }

  /// <summary>The session's live model/effort preferences backing the Model and Effort
  ///     pickers.</summary>
  public SessionModelPreferences? ModelPreferences { get; init; }

  /// <summary>The session's plan-mode flag. Null = no plan-mode surface in this cell.
  ///     </summary>
  public PlanModeState? PlanMode { get; init; }

  /// <summary>Persists a plan-mode change on the session's root row. Null = in-memory only.
  ///     </summary>
  public Func<bool, Task>? PersistPlanMode { get; init; }

  /// <summary>The session's model vision fact, refreshed whenever the selection changes so a
  ///     capability answered outside a running turn follows the model the next turn will use.
  ///     Null = nothing to refresh (headless stubs, or a container with no catalog).</summary>
  public SessionVisionCache? VisionCache { get; init; }

  /// <summary>The language catalog the per-workspace prompt names a language from. Null =
  ///     no prompt (a headless stub, or a container with no language-server seam).</summary>
  public ILanguageServerCatalog? LanguageCatalog { get; init; }

  /// <summary>The installer the prompt's Install-all command runs, and the source of the
  ///     language ids this machine already serves. Null = no prompt.</summary>
  public ILanguageServerInstaller? LanguageInstaller { get; init; }

  /// <summary>The workspace detection the prompt is filled from. Null = no prompt.</summary>
  public IWorkspaceLanguageDetector? LanguageDetector { get; init; }

  /// <summary>The preference store holding the user's opt-out from prompting
  ///     (<c>languageservers/promptDisabled</c>). Null = prompting is enabled.</summary>
  public IAppPreferenceStore? Preferences { get; init; }

  /// <summary>Opens the language-servers page for the prompt's Choose command. Null = the
  ///     Choose command only dismisses.</summary>
  public Func<string, Task>? LanguageServersPage { get; init; }

  /// <summary>The workspace's file watcher: a change that adds a language the workspace did
  ///     not hold re-runs detection, so the prompt can name it. The watcher itself belongs to
  ///     the container, which hands this view-model a SUBSCRIPTION rather than the watcher: the
  ///     session gives its hold back at teardown (issue #388), so nothing here may reach the
  ///     watcher, or a closed session's view-model would outlive its container.
  ///     Null = detection runs once, at session start.</summary>
  public IFileWatcherSubscription? WorkspaceWatcher { get; init; }

  /// <summary>Runs ! commands (user-side shell utilities). Null = the surface reports
  ///     commands unavailable.</summary>
  public IUserCommandRunner? CommandRunner { get; init; }

  /// <summary>The session's shared skill invocation core (spec #28): the reference injector
  ///     resolves an <c>@skillname</c> through the same object the skill_invoke tool uses.
  ///     Null = no skill resolves by name.</summary>
  public SkillInvocationService? SkillInvocation { get; init; }

  /// <summary>The reference popup's catalog source: the options a trigger offers for a query.
  ///     The trigger reaches the source because the two lists are disjoint — <c>/</c> offers
  ///     commands only and <c>@</c> offers skills and files — and the query reaches it so any
  ///     cap bounds the MATCHES, never the unfiltered catalog. Null = no popup (headless stubs
  ///     without a catalog).</summary>
  public Func<ReferenceTrigger, string, IReadOnlyList<ReferenceOption>>? ReferenceCatalogSource { get; init; }

  /// <summary>Resolves a submitted message's <c>@</c> references before the turn starts: a skill
  ///     is invoked, a file is named by path, and nothing is read. Null = the message travels
  ///     exactly as typed (headless stubs).</summary>
  public ReferenceResolver? References { get; init; }

  /// <summary>The session's quoted-path grants: the same set the reference injector fills when a
  ///     message quotes a path, carried on every turn so the conversation host - a different
  ///     process, resolving tool paths in its own container - honours the grant too. Null = this
  ///     session has no grant set (headless stubs), and no grant travels.</summary>
  public SessionPathGrants? PathGrants { get; init; }

  /// <summary>Re-enumerates the workspace file cache the popup searches. The view kicks it when
  ///     the input takes focus, so the first <c>@</c> has a cache to read. Null = the popup
  ///     offers no workspace files (headless stubs).</summary>
  public Func<Task>? ReferenceIndexRefresh { get; init; }

  /// <summary>The shell's new-session command (issue #234): invoked by the /new slash
  ///     command with the rest of the input as the prompt. Null = the command is not
  ///     offered (headless stubs, or a host without the shell seam).</summary>
  public Func<string, Task>? NewSessionCommand { get; init; }

  /// <summary>Handles a session-request event from the host (issue #234): a chain launch
  ///     or a model's own launch asked the app to start a session in this tab's
  ///     workspace. The shell implements it; the view-model only forwards. The request id
  ///     travels WITH the request because the host is BLOCKED awaiting the answer, and the
  ///     answer goes back through <see cref="IRootTurnChannel.SendSessionResponse"/> — a
  ///     handler that could not name the request could not answer it.
  ///     Null = requests are refused with a notice.</summary>
  public Func<SessionRequestPayload, Task>? SessionRequestHandler { get; init; }

  /// <summary>Marshals an action onto the UI thread (test seam). Null = the Avalonia
  ///     UI-thread dispatcher (production). Desktop tests inject a synchronous executor
  ///     so the session-request path is drivable headless.</summary>
  public Action<Action>? UiMarshal { get; init; }

  /// <summary>The session's agent-event stream: the split view's subagent accordion
  ///     subscribes to it (started adds rows, progress updates phases, settled marks
  ///     done). Null = the panel attaches nothing (headless stubs).</summary>
  public IAgentEvents? AgentEvents { get; init; }

  /// <summary>Reads a STORED image's bytes back from disk for the restored transcript. The
  ///     transcript carries a path, not a payload, so rendering the picture means resolving it
  ///     through the same store that wrote it. Null = no store was wired (a headless stub), and a
  ///     restored stored image renders as a notice naming its path rather than as a picture.</summary>
  public Func<string, Result<StoredImageContent>>? StoredImageResolver { get; init; }

  /// <summary>This conversation's host channel (spec D6). When wired, EVERY turn travels
  ///     to the host process and the app runs no agent work; when null the session is a
  ///     headless/test host that deliberately opted into the in-process runtime. The
  ///     presence of the channel IS the thin-client decision — there is no separate flag
  ///     that could disagree with the wiring.</summary>
  public IRootTurnChannel? RootTurnChannel { get; init; }

  /// <summary>The session's rendered system prompt, shown verbatim (collapsed) in the
  ///     bootstrap entry so nothing the agent receives is hidden. Empty = nothing to
  ///     surface (headless stubs); production always passes the session's prompt.</summary>
  public string SystemPrompt { get; init; } = string.Empty;

  /// <summary>The usage ledger's read model (issue #24): the status bar's session cost is
  ///     SEEDED from it at tab open, so a resumed session starts from its real history.
  ///     Null = nothing is seeded and the cost starts at zero (headless stubs).</summary>
  public IUsageQueries? UsageQueries { get; init; }

  /// <summary>The workbench's Workflows view seams (D5): the workflow store and the document
  ///     validator, plus the cross-process change signal. Null = the workbench renders its
  ///     unavailable state (headless stubs), never a blank pane.
  ///     <para>THE VALIDATOR IS A SEAM HERE because the graph's shape comes from the document:
  ///     the view reads a definition's nodes through the same reader a start uses, so a render
  ///     and a run cannot disagree about what a document declares.</para></summary>
  public IWorkflowStore? Workflows { get; init; }

  /// <summary>The workspace's script catalog: what the configured directories hold, and where a
  ///     script path is trusted from. Null = the pane lists no scripts (headless stubs).
  ///     </summary>
  public WorkflowScriptLocator? WorkflowScripts { get; init; }

  /// <summary>Whether a run is actually advancing, answered by the process driving it. Null = this
  ///     host drives nothing, so every run it lists reads as not advancing - which is the honest
  ///     answer for a host that hands its runs over.
  ///     <para>A RUN'S STATUS IS A RECORD, NOT A LIVENESS SIGNAL. Nothing continues a run on its
  ///     own, so a run left Running by a closed app and one being driven hold the same status and
  ///     differ only in this answer.</para></summary>
  public IWorkflowRunLiveness? WorkflowLiveness { get; init; }

  public IChangeSignal? ChangeSignal { get; init; }

  /// <summary>The session's agent event stream: the workbench's Workflows view subscribes it
  ///     for <see cref="WorkflowChangedEvent"/> facts, which is the
  ///     INSTANT refresh path (the host forwards them over the wire, so a run the model
  ///     starts in the host process reaches this view with no polling). Null = the view
  ///     falls back to its poller alone (headless stubs).</summary>
  public IAgentEvents? Events { get; init; }

  /// <summary>The workbench's Git view seam (issue #9): the read-only git queries behind
  ///     branch, status, and diff. Null = the view renders its unavailable state
  ///     (headless stubs), never a blank pane.</summary>
  public IGitRepositoryAccess? Git { get; init; }

  /// <summary>The workbench's ledger view seam (issue #318): the read-only ledger access the
  ///     rail reads. Null = the view renders its unavailable state (headless stubs), never a blank
  ///     pane - the shape every other rail view follows.
  ///     <para>DELIBERATELY NOT <c>IStateService</c>: the view must never be able to WRITE a
  ///     ledger (D1), and a read-only port enforces that with the type system rather than with
  ///     discipline.</para></summary>
  public IExperimentLedgerAccess? Ledgers { get; init; }

  /// <summary>Opens a session from the rail: the same act the Sessions menu performs, which is
  ///     what keeps the view read-only except for this one operation. Null = the view reports
  ///     that it has no way to open a session.</summary>
  public Func<string, Task>? ResumeSession { get; init; }

  /// <summary>The workspace tab's workbench rail (issue #307 D6), when the shell built one for
  ///     the tab. The rail is WORKSPACE-scoped, so every cell in a tab shares one instance and a
  ///     cell swap must not rebuild it.
  ///     <para>Null = this view-model builds its own from the seams above, which is the pre-#307
  ///     behaviour and what a single-session test host still gets. The shell always passes one,
  ///     so production never takes that path.</para></summary>
  public WorkbenchViewModel? Workbench { get; init; }

  /// <summary>True when this view-model renders an agent the app does NOT own (issue #329):
  ///     an agent running in its own host process. Its transcript arrives from the shared
  ///     store, and every turn it runs belongs to that host.
  ///     <para>WHAT THE INPUT DOES WITH IT (issue #330): a host agent's submit does not run a
  ///     turn here - it steers the live run in the agent's own host, or resumes the agent when
  ///     the run has settled. That work travels through <see cref="Steering"/>; this flag is what
  ///     routes the submit there instead of to the local turn runner.</para></summary>
  public bool RunsInOwnHost { get; init; }

  /// <summary>How this cell's chat input reaches its agent (issue #330). Set only for a cell
  ///     that renders an agent in its own host: steering that agent and resuming it are the
  ///     host's business, and the app owns no turn loop for it.
  ///     <para>Null means the local turn runner serves the submit, which is every container cell
  ///     and the headless/test shape. A host cell with a null seam refuses the submit with a
  ///     typed notice rather than accepting input that would go nowhere.</para></summary>
  public IAgentSteering? Steering { get; init; }

  /// <summary>Whether this session's transcript outlives the session (issue #329): a session
  ///     whose cell stays in the grid as a finished card keeps its rendered entries, so the card
  ///     shows what ran. False for a session whose cell is swapped away, which has nothing left
  ///     to render.
  ///     <para>THE CELL CAN OVERRIDE IT (issue #332): whether a card outlives its session is a
  ///     fact about the GRID, and a launch cannot know it - every launch appends, and whether
  ///     the card it lands on is later superseded is decided long after the session was built.
  ///     </para></summary>
  public bool KeepsTranscript { get; init; }
}

/// <summary>View-model for one open agent tab: owns that agent's transcript,
///     status bar, and turn loop — the chat interaction
///     surface moved here from MainViewModel when the shell gained tabs. Several
///     instances coexist, one per open tab, so nothing here may be static or
///     process-global.</summary>
internal sealed partial class AgentSessionViewModel : ObservableObject
{
  private readonly TurnRunner _runner;
  private readonly RootSessionLifecycle _lifecycle;
  private readonly AgentId _rootId;
  private readonly Conversation _conversation;
  private readonly Func<UiStreamEvent, Task> _streamSink;
  private readonly Action<string>? _statusModelUpdater;
  private readonly SessionModelPreferences? _modelPreferences;
  private readonly PlanModeState? _planMode;
  private readonly Func<bool, Task>? _persistPlanMode;

  /// <summary>The model vision fact this session refreshes on every selection change. Null when
  ///     the container wired none.</summary>
  private readonly SessionVisionCache? _vision;

  /// <summary>The models this session has dropped: a refusing model is not tried again for the
  ///     rest of the session, and its drop never reaches the stored preference.</summary>
  private readonly SessionModelDrops _modelDrops = new();

  /// <summary>The usage ledger's read model (issue #24): the tab-open seed for the status
  ///     bar's session cost. Null = nothing to seed from (headless stubs).</summary>
  private readonly IUsageQueries? _usageQueries;

  /// <summary>The workspace watcher's subscription, released with the session. Null when
  ///     the container wired no watcher (headless stubs).</summary>
  private IDisposable? _languageWatch;

  /// <summary>The detection pass in flight, so each pass waits for the one before it. It
  ///     completes once the prompt has applied that pass's answer, which is what a caller
  ///     waits on to observe the prompt without polling a property written on a pool
  ///     thread.</summary>
  internal Task LanguagePass { get; private set; } = Task.CompletedTask;

  /// <summary>The workspace's language detection, or null when the container wired none.
  ///     Read on the pool: the walk touches every file in the workspace.</summary>
  private readonly IWorkspaceLanguageDetector? _languageDetector;

  /// <summary>The installer the prompt reads installed state from.</summary>
  private readonly ILanguageServerInstaller? _languageInstaller;

  /// <summary>The session's bootstrap model (the provider default). Named so a caller can tell
  ///     a LIVE LIST THE USER CHOSE from the one-entry list a session states when nothing was
  ///     chosen yet.</summary>
  public string SessionDefaultModelId { get; }

  private Task? _runningTurn;

  /// <summary>How the turn this session was LAUNCHED with ended. A session started for a purpose
  ///     - a workflow node, a chain step, a launch - runs exactly one such turn, and its caller's
  ///     whole question is how that turn went.
  ///     <para>IT IS A FACT ABOUT THE TURN, NOT ABOUT THE ROW. A root session's row stays Running
  ///     between turns by design, so nothing waiting for a terminal row can ever observe a
  ///     finished session; this source is what a caller waiting on the WORK reads.</para>
  ///     <para>IT IS ARMED AT CONSTRUCTION, before the prompt fires, so a caller that registers
  ///     its wait after the turn already ended still reads the outcome instead of waiting for a
  ///     turn that has passed.</para></summary>
  private readonly TaskCompletionSource<TurnOutcome> _launchedTurn =
      new(TaskCreationOptions.RunContinuationsAsynchronously);

  /// <summary>Completes when the session's launching turn is over, with how it ended.
  ///     <para>A SESSION THAT NEVER RAN A TURN NEVER COMPLETES IT, which is the honest answer:
  ///     its caller waits for work that has not started, and the run's own cancellation is what
  ///     ends that wait.</para></summary>
  public Task<TurnOutcome> LaunchedTurnOutcome => _launchedTurn.Task;

  /// <summary>The outcome this turn produced, written where the turn's result is known and read
  ///     by the wrapper when the turn ends. Null until a turn has produced one.</summary>
  private TurnOutcome? _lastTurnOutcome;

  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ChatInputPlaceholder))]
  public partial bool IsBusy { get; set; }

  [ObservableProperty]
  public partial int MessageCount { get; set; }

  [ObservableProperty]
  public partial string Input { get; set; } = "";

  /// <summary>Images staged for the NEXT message (issue #20): clipboard pastes and file
  ///     drops land here; submit attaches them to the user message and clears the
  ///     queue. Bounded by ImageLimits at attach time - violations are notices.</summary>
  public System.Collections.ObjectModel.ObservableCollection<PendingImage> PendingImages { get; } = [];

  /// <summary>True when at least one image is staged (chip-row visibility).</summary>
  public bool HasPendingImages => PendingImages.Count > 0;

  /// <summary>Stages one image for the next message: format sniffed (image/png or
  ///     image/jpeg only), 20 MB bound, 4-per-message batch. Violations append a
  ///     transcript notice and return false - never a throw, never a silent clamp.</summary>
  public bool AttachImageBytes(byte[] bytes, string label)
  {
    ArgumentNullException.ThrowIfNull(bytes);
    string? mediaType = ImageFormats.SniffMediaType(bytes);
    if (mediaType is null)
    {
      Transcript.AddNotice($"Error [UnsupportedImageFormat]: '{label}' is not an attachable image. Formats: image/png or image/jpeg.");
      return false;
    }

    if (bytes.Length > ImageLimits.MaxBytes)
    {
      Transcript.AddNotice($"Error [ImageTooLarge]: '{label}' is {bytes.Length} bytes; the maximum is {ImageLimits.MaxBytes} bytes (20 MB).");
      return false;
    }

    if (PendingImages.Count >= ImageLimits.MaxPerMessage)
    {
      Transcript.AddNotice($"Error [ImageBatchFull]: at most {ImageLimits.MaxPerMessage} images per message.");
      return false;
    }

    PendingImages.Add(new PendingImage(label, bytes, mediaType));
    OnPropertyChanged(nameof(HasPendingImages));
    return true;
  }

  /// <summary>Reads one image file from disk and stages it under its file name.</summary>
  public bool AttachImageFile(string path)
  {
    try
    {
      return AttachImageBytes(File.ReadAllBytes(path), Path.GetFileName(path));
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
        or System.Security.SecurityException or ArgumentException)
    {
      Transcript.AddNotice($"Error [ImageReadFailed]: could not read '{path}': {ex.Message}");
      return false;
    }
  }

  /// <summary>Removes the staged image at <paramref name="index"/> (chip close).</summary>
  public void RemovePendingImage(int index)
  {
    if (index >= 0 && index < PendingImages.Count)
    {
      PendingImages.RemoveAt(index);
      OnPropertyChanged(nameof(HasPendingImages));
    }
  }

  private void ClearPendingImages()
  {
    PendingImages.Clear();
    OnPropertyChanged(nameof(HasPendingImages));
  }

  /// <summary>The transcript, rendering stored image bytes off disk through the session's
  ///     image store. A container that registered none (a headless stub, a bare test) renders
  ///     each stored image as a notice naming its path instead of resolving it.</summary>
  public TranscriptViewModel Transcript { get; }
  public StatusViewModel Status { get; }

  /// <summary>The per-workspace language-server prompt, or null when this container wired no
  ///     language-server seam. Hidden until detection names a language this machine lacks.</summary>
  public LanguagePromptViewModel? LanguagePrompt { get; }

  /// <summary>The workspace directory this agent works from (tab subtitle).</summary>
  public string WorkspaceRoot { get; }

  /// <summary>The persisted root session id (status-bar display, copy support).</summary>
  public Guid SessionId => _rootId.Value;

  /// <summary>The session id's first 8 hex characters (the compact status-bar form).</summary>
  public string SessionIdShort => SessionId.ToString()[..8];

  /// <summary>The full session id as a string (tooltip / clipboard form).</summary>
  public string SessionIdFull => SessionId.ToString();

  /// <summary>Tab caption: the workspace directory's name.</summary>
  public string Title => Path.GetFileName(WorkspaceRoot.TrimEnd(Path.DirectorySeparatorChar));

  /// <summary>Runs ! commands (user-side shell utilities) against the workspace.
  ///     Null = the ! surface is unavailable (headless stubs).</summary>
  private readonly IUserCommandRunner? _commandRunner;

  /// <summary>The shell's new-session command (issue #234): the /new slash command
  ///     invokes it with the rest of the input as the prompt. Null = the command
  ///     is not offered (headless stubs, or a host without the shell seam).</summary>
  private readonly Func<string, Task>? _newSessionCommand;

  /// <summary>Handles a session-request event from the host (issue #234): the shell
  ///     starts the session in this tab's workspace. Null = requests are refused
  ///     with a typed notice.</summary>
  private readonly Func<SessionRequestPayload, Task>? _sessionRequestHandler;

  /// <summary>Marshals an action onto the UI thread. Production: the Avalonia UI-thread
  ///     dispatcher. Tests: a synchronous executor injected through the options record —
  ///     the session-request path must be drivable headless.</summary>
  private readonly Action<Action> _uiMarshal;

  /// <summary>The reference popup. Null when the session has no catalog source (headless
  ///     stubs); the view routes keys only while it is open.</summary>
  public ComposerReferenceViewModel? ReferenceCompletions { get; }

  /// <summary>Resolves a submitted message's references. Null = nothing to resolve.</summary>
  private readonly ReferenceResolver? _references;
  private readonly SessionPathGrants? _grants;

  /// <summary>Re-enumerates the popup's file cache. Null = the popup lists no workspace files.</summary>
  private readonly Func<Task>? _referenceIndexRefresh;

  /// <summary>The right-hand workbench (issue #8, design D1/D5): a permanent column with
  ///     an icon strip, showing one view at a time. Always constructed so the shell's
  ///     layout is stable; the user's collapse is what hides it.</summary>
  public WorkbenchViewModel Workbench { get; }

  /// <summary>What a submit does in this card's current state, as the input's placeholder.
  ///     The input renders on every card; what varies is the effect of sending into it - a live
  ///     turn is steered, a settled agent is resumed, and a retired card records the message
  ///     instead of sending it.</summary>
  public string ChatInputPlaceholder => (IsRetired, IsSettled, IsBusy) switch
  {
    (true, _, _) => "This agent is closed - a message here is recorded, not sent",
    (_, true, _) => "Resume this agent",
    (_, _, true) => "Steer the running turn",
    _ => "Type a message",
  };

  /// <summary>True once this cell's session container has been retired (issue #330): the shell
  ///     disposed it, so the card stays as a finished record and nothing here can run a turn.
  ///     Written by the cell that owns the container, which is the object the shell tears down.
  ///     </summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ChatInputPlaceholder))]
  public partial bool IsRetired { get; private set; }

  /// <summary>Marks this cell's container retired: the card keeps its transcript, and a
  ///     submit on it is answered with a notice rather than a turn. Idempotent.
  ///     <para>THE TRANSCRIPT IS KEPT FROM HERE ON (issue #332): a retired container always
  ///     leaves a card behind, so the teardown that follows must not clear the entries the card
  ///     is still rendering.</para></summary>
  internal void MarkRetired()
  {
    IsRetired = true;
    _keepsTranscript = true;
  }

  /// <summary>True once this cell's agent has settled (issue #330). The CELL owns the finished
  ///     state - it is the object that follows the agent - so it writes this, and the submit
  ///     path reads it to decide between steering a live run and resuming a settled agent.
  ///     </summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ChatInputPlaceholder))]
  public partial bool IsSettled { get; private set; }

  /// <summary>Records that this cell's agent started or stopped running (issue #330). A resumed
  ///     agent is running again, so this moves in both directions.</summary>
  /// <param name="settled">True when the agent has settled, false when a run is live.</param>
  internal void MarkSettled(bool settled) => IsSettled = settled;

  /// <summary>Whether this session view-model renders an agent the app does not own (issue
  ///     #329), from the construction option of the same name.</summary>
  public bool RunsInOwnHost { get; }

  /// <summary>How this cell's chat input reaches its agent (issue #330), from the construction
  ///     option of the same name. Null means the local turn runner serves the submit.</summary>
  public IAgentSteering? Steering { get; }

  /// <summary>The rail the workspace tab handed this session (issue #307 D6), or null when
  ///     this view-model built its own. Null is what makes the rail this view-model's to
  ///     dispose: a SHARED rail outlives every cell in the tab, so a cell that disposed it
  ///     would kill the pane its siblings are still reading.</summary>
  private readonly WorkbenchViewModel? _sharedWorkbench;

  /// <summary>Feeds the popup from the input box's current text and caret; the view calls
  ///     this on every input change and on every caret move.</summary>
  public void UpdateReferenceCompletions(string input, int caretIndex) =>
      ReferenceCompletions?.Update(input, caretIndex);

  /// <summary>The composer's readout for the input's references: how many the message names.
  ///     Empty when it names none. There is no token estimate because nothing is read - the
  ///     message carries pointers, and what a read would cost is the model's decision.</summary>
  [ObservableProperty]
  public partial string ReferenceCountLabel { get; private set; } = string.Empty;

  /// <summary>Re-enumerates the popup's workspace file cache so the first <c>@</c> has one.</summary>
  public Task RefreshReferenceIndexAsync() => _referenceIndexRefresh?.Invoke() ?? Task.CompletedTask;

  /// <summary>Recomputes the readout for <paramref name="input"/>: the number of <c>@</c>
  ///     tokens the message names, escaped literals excluded. Pure and synchronous - a reference
  ///     is counted, never resolved or read, so every keystroke may ask.</summary>
  public void UpdateReferenceCount(string input)
  {
    ArgumentNullException.ThrowIfNull(input);
    int count = _references is null ? 0 : ReferenceResolver.Names(input).Count;
    ReferenceCountLabel = count switch
    {
      0 => string.Empty,
      1 => "1 reference",
      _ => $"{count} references",
    };
  }

  /// <summary>At most this many popup rows for one query.</summary>
  private const int ReferenceOptionLimit = 50;

  /// <summary>The catalog source's options for one trigger and <paramref name="query"/>, capped
  ///     at <see cref="ReferenceOptionLimit"/> rows. The source filters; this bounds the row
  ///     count only, so the cap can never crowd out a match the query would have found.</summary>
  private static IReadOnlyList<ReferenceOption> ReferenceOptions(ReferenceTrigger trigger, string query,
      Func<ReferenceTrigger, string, IReadOnlyList<ReferenceOption>> source)
  {
    ArgumentNullException.ThrowIfNull(query);
    ArgumentNullException.ThrowIfNull(source);
    IReadOnlyList<ReferenceOption> matched = source(trigger, query)
        ?? throw new InvalidOperationException("The reference catalog source returned null.");
    return matched.Count <= ReferenceOptionLimit ? matched : [.. matched.Take(ReferenceOptionLimit)];
  }

  private readonly IAgentInbox? _inbox;
  private readonly IAgentRuntime? _childRuntime;

  /// <summary>The subscription that releases pinned steering echoes when the loop's drain
  ///     fact names them (issue #253 B3). Disposed with the session.</summary>
  private IDisposable? _drainLease;

  /// <summary>This conversation's host channel (spec D6). Null means the session runs its
  ///     turns in this process — the headless/test-host shape, never production.
  ///     <para>Public because the shell must ANSWER a session-request (issue #234): the host
  ///     is blocked awaiting the reply, and the reply travels back over the same channel the
  ///     turn arrived on. Null when the session runs in process (no host to answer).</para></summary>
  public IRootTurnChannel? RootTurnChannel { get; }

  /// <summary>App-side conversation mutations waiting for the NEXT turn to carry to the host
  ///     (spec D6): a slash invocation's System line and a ! command's model-facing line.
  ///     They queue because they are produced OUT of turn — a ! command may run mid-turn or
  ///     between turns — and they must travel with a turn, since the host owns the
  ///     conversation the model actually reads. Cleared as each turn takes them.</summary>
  private readonly List<RootTurnPreTurnMessage> _pendingPreTurn = [];

  /// <summary>The live host turn's id, or null between turns. Stop needs it to interrupt the
  ///     turn IN THE HOST: cancelling the local token alone abandons only this process's wait.</summary>
  private string? _liveTurnId;

  /// <summary>The active turn's cancellation source, or null between turns. Assigned on the UI
  /// thread at turn start; cleared at turn end. Never disposed inline — cancelling a disposed
  /// source from the UI thread would race the worker's teardown.</summary>
  private CancellationTokenSource? _turnCts;

  public AgentSessionViewModel(TurnRunner runner,
      RootSessionLifecycle lifecycle,
      AgentId rootId,
      Conversation conversation,
      string modelId,
      AgentSessionViewModelOptions options)
  {
    ArgumentNullException.ThrowIfNull(options);
    WorkspaceRoot = options.WorkspaceRoot;
    _statusModelUpdater = options.StatusModelUpdater;
    // Turns must never run on the UI thread: their awaits would post back to
    // Avalonia's SynchronizationContext and one blocking tool call would freeze
    // the whole shell (see DesktopHost.OffUiThread). The schedule wraps EVERY
    // runner, stub or real, so the guarantee cannot be bypassed by callers.
    _runner = DesktopHost.OffUiThread(
        runner ?? throw new ArgumentNullException(nameof(runner)));
    _lifecycle = lifecycle ?? throw new ArgumentNullException(nameof(lifecycle));
    _rootId = rootId;
    _conversation = conversation ?? throw new ArgumentNullException(nameof(conversation));
    // Default sink applies on the calling thread — adequate for unit tests.
    // Production passes ApplyUiStreamEventOnUIThreadAsync so transcript mutations
    // always land on the UI thread.
    _streamSink = options.UiStreamSink ?? (evt =>
    {
      ApplyStreamEvent(evt);
      return Task.CompletedTask;
    });
    _modelPreferences = options.ModelPreferences;
    _planMode = options.PlanMode;
    if (_planMode is { } planModeState)
    {
      planModeState.Changed += (_, _) => RefreshPlanMode();
    }

    _persistPlanMode = options.PersistPlanMode;
    _vision = options.VisionCache;
    _usageQueries = options.UsageQueries;
    SessionDefaultModelId = modelId;
    // The session's model is ALWAYS NAMED (2026-10-22) - see ResolveServingModel.
    string servingModel = ResolveServingModel(_modelPreferences, modelId);
    // The selection is now STATED, so the vision fact behind every image-bearing surface can be
    // answered before the first turn builds an agent.
    RefreshVision();
    Status = new StatusViewModel(servingModel, EffortLevels.DisplayName(_modelPreferences?.ReasoningEffort))
    {
      // The bar names the retention tier in force from the first render, so a session that never
      // opens the dialog still states what the provider may keep of its prompts.
      ServingRetention = RetentionBadge(EffectiveRetention(_modelPreferences)),
      // A session that opens on an already-chosen list states its failover at once: the count
      // is part of the selection, so it renders from the first frame rather than waiting for a
      // save that may never happen.
      BackupCountText = BackupCountText(ModelCountOf(_modelPreferences)),
      // At construction nothing has been dropped, so this is the stored list.
      SurvivingModelIds = [.. SurvivingModels()],
    };
    RefreshPlanMode();
    // The per-workspace prompt: the languages this repository holds and this machine
    // cannot serve, named once and installable from here. A workspace that needs nothing
    // renders nothing, and the session starts either way.
    _languageDetector = options.LanguageDetector;
    _languageInstaller = options.LanguageInstaller;
    LanguagePrompt = BuildLanguagePrompt(options);
    _commandRunner = options.CommandRunner;
    _newSessionCommand = options.NewSessionCommand;
    _sessionRequestHandler = options.SessionRequestHandler;
    // Null = the Avalonia UI-thread dispatcher (production); tests inject a
    // synchronous executor so the session-request path runs headless.
    _uiMarshal = options.UiMarshal ?? (action => Avalonia.Threading.Dispatcher.UIThread.Post(action));
    _references = options.References;
    _grants = options.PathGrants;
    _referenceIndexRefresh = options.ReferenceIndexRefresh;
    ReferenceCompletions = options.ReferenceCatalogSource is null
        ? null
        : new ComposerReferenceViewModel((trigger, query) =>
            ReferenceOptions(trigger, query, options.ReferenceCatalogSource));
    _inbox = options.Inbox;
    _childRuntime = options.ChildRuntime;
    Transcript = new TranscriptViewModel(storedImageResolver: options.StoredImageResolver);
    RunsInOwnHost = options.RunsInOwnHost;
    Steering = options.Steering;
    _keepsTranscript = options.KeepsTranscript;
    RootTurnChannel = options.RootTurnChannel;
    AttachDrainLease(options.AgentEvents, rootId);

    // The workbench renders on the UI thread (its refresh completes on pool threads).
    // Issue #307 D6: a tab hands its OWN rail to every cell, because the rail is
    // workspace-scoped - a cell swap must not rebuild a pane the user is reading.
    _sharedWorkbench = options.Workbench;
    Workbench = _sharedWorkbench ?? BuildWorkbench(options);
    // Grand-plan "show initial bootstrap/context at start of session": the first
    // transcript line states what the session runs under (transient, never a
    // conversation message). Resume replays persisted history after it.
    Transcript.AddBootstrap(new BootstrapEntry(
        WorkspaceRoot, SessionIdShort, options.SystemPrompt));
    // After the UI marshal is in place: the first detection pass applies its answer through it.
    StartLanguagePrompt(options.WorkspaceWatcher);
  }



  /// <summary>Subscribes the root loop's drain fact, which releases a pinned steering echo
  ///     (issue #253 B3). The drain happens in the HOST process, so the fact arrives over the
  ///     agent-event stream the session already subscribes to; the marshal keeps the transcript
  ///     mutation on the UI thread, exactly like the cell view's.
  ///     <para>Null stream (headless hosts) subscribes nothing.</para></summary>
  private void AttachDrainLease(IAgentEvents? events, AgentId rootId)
  {
    if (events is null)
    {
      return;
    }

    _drainLease = events.Subscribe(new SteerDrainSubscriber(rootId, ids =>
        _uiMarshal(() =>
        {
          foreach (Guid id in ids)
          {
            Transcript.MarkDrained(id);
          }
        })));
  }

  /// <summary>The prompt over the container's language-server seams, or null when the
  ///     container wired none. The Choose command runs the shell's own opener.</summary>
  private static LanguagePromptViewModel? BuildLanguagePrompt(AgentSessionViewModelOptions options) =>
      options.LanguageCatalog is { } catalog && options.LanguageInstaller is { } installer
          ? new LanguagePromptViewModel(catalog, installer, options.Preferences,
              options.LanguageServersPage)
          : null;

  /// <summary>Runs the first detection pass and, when the container wired a watcher, one
  ///     more per announcement so a repository that gains a language still prompts.
  ///     <para>Passes are SERIALIZED: each waits for the one before it, so a slow first walk
  ///     can never overwrite a later pass's answer with its own.</para>
  ///     <para>BEST EFFORT: detection walks the workspace off the UI thread, and a failure
  ///     leaves the prompt hidden rather than failing the session.</para></summary>
  private void StartLanguagePrompt(IFileWatcherSubscription? watcher)
  {
    if (LanguagePrompt is null || _languageDetector is null || _languageInstaller is null)
    {
      return;
    }

    RefreshLanguagePrompt();
    _languageWatch = watcher?.Subscribe(_ =>
    {
      RefreshLanguagePrompt();
      return Task.CompletedTask;
    });
  }

  /// <summary>Queues one detection pass behind the one already running.</summary>
  private void RefreshLanguagePrompt() => LanguagePass = LanguagePassAsync(LanguagePass);

  /// <summary>One detection pass: the languages the workspace holds and the ones this
  ///     machine serves, applied to the prompt on the UI thread.</summary>
  private async Task LanguagePassAsync(Task previous)
  {
    await previous.ConfigureAwait(false);
    if (LanguagePrompt is not { } prompt || _languageDetector is not { } detector
        || _languageInstaller is not { } installer)
    {
      return;
    }

    string root = WorkspaceRoot;
    IReadOnlyList<DetectedLanguage> detected;
    IReadOnlyList<string> installed;
    try
    {
      detected = detector.Detect(root);
      installed = (await installer.ReadAsync(CancellationToken.None).ConfigureAwait(false)).LanguageIds;
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      return;
    }

    TaskCompletionSource applied = new(TaskCreationOptions.RunContinuationsAsynchronously);
    try
    {
      _uiMarshal(() => _ = ApplyLanguagePromptAsync(prompt, detected, installed, applied));
    }
    catch (InvalidOperationException)
    {
      // A session torn down between the walk and the marshal has nothing left to prompt.
      return;
    }

    await applied.Task.ConfigureAwait(false);
  }

  /// <summary>Applies one pass to the prompt and releases the waiting detection pass.
  ///     Runs on the UI thread, because the prompt's properties are bound.</summary>
  private static async Task ApplyLanguagePromptAsync(LanguagePromptViewModel prompt,
      IReadOnlyList<DetectedLanguage> detected, IReadOnlyList<string> installed,
      TaskCompletionSource applied)
  {
    try
    {
      await prompt.Present(detected, installed).ConfigureAwait(true);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      _ = ex.Message; // A prompt that cannot be applied leaves the session running.
    }
    finally
    {
      _ = applied.TrySetResult();
    }
  }

  /// <summary>Builds this session's own workbench rail from the supplied seams (issue #8).
  ///     Only a session whose tab handed it no rail takes this path (issue #307 D6): the shell
  ///     builds ONE rail per workspace tab and shares it, because the rail is workspace-scoped.
  ///     <para>Every view renders its own unavailable state when its seam is null, so a headless
  ///     stub gets a working rail rather than a blank pane.</para></summary>
  private static WorkbenchViewModel BuildWorkbench(AgentSessionViewModelOptions options) => new(
      new WorkflowsViewViewModel(
          options.Workflows,
          options.ChangeSignal,
          render => Avalonia.Threading.Dispatcher.UIThread.Post(render),
          events: options.Events,
          scripts: options.WorkflowScripts,
          liveness: options.WorkflowLiveness),
      // The git view watches the WORKSPACE ROOT (never .git): working-tree edits are the
      // thing it exists to show, and they never touch .git.
      new GitViewViewModel(
          options.WorkspaceRoot,
          options.Git,
          render => Avalonia.Threading.Dispatcher.UIThread.Post(render)),
      // The files view: this path carries no file seams, so the tree reads the directory
      // directly and each viewer renders its own unavailable state.
      new FilesViewViewModel(
          options.WorkspaceRoot,
          new FileViewerViewModel(
              options.WorkspaceRoot,
              files: null,
              marshal: render => Avalonia.Threading.Dispatcher.UIThread.Post(render)),
          marshal: render => Avalonia.Threading.Dispatcher.UIThread.Post(render)),
      // The ledger view (issue #318): the durable record, its own rail entry (Q18).
      BuildLedgerView(options));

  /// <summary>The ledger view this session's own rail carries (issue #318). Production never takes
  ///     this path - the shell builds one rail per tab and shares it - but a headless host gets a
  ///     working pane rather than a blank one.</summary>
  private static LedgerViewViewModel BuildLedgerView(AgentSessionViewModelOptions options)
  {
    LedgerViewViewModel view = new(
        options.Ledgers,
        options.ChangeSignal,
        render => Avalonia.Threading.Dispatcher.UIThread.Post(render),
        events: options.Events);
    view.Start();
    return view;
  }

  /// <summary>Seeds the status bar's session cost from the persisted rollup (issue #24):
  ///     the ledger rows a resumed or reopened session already has. Called at tab open,
  ///     BEFORE the first turn, so no in-turn increment can be lost to it.
  ///     <para>Best effort by design: a read-model fault leaves the cost at zero rather
  ///     than failing the session open — a status readout is never load-bearing. The
  ///     failure is still visible: the cost line simply stays empty, which is the same
  ///     state a session with no spend renders.</para></summary>
  /// <summary>The approval message the exit-plan control submits to start the work.</summary>
  public const string PlanModeApprovalMessage = "Approved - implement the plan.";

  /// <summary>The user's exit-plan action: clears plan mode, persists the flag, refreshes the
  ///     status bar, and submits the approval message that starts the implementation.</summary>
  public async Task ExitPlanModeAsync()
  {
    if (_planMode is not { Enabled: true })
    {
      return;
    }

    _planMode.Exit();
    if (RootTurnChannel is { } channel)
    {
      // Awaited so the host applies the exit before the approval turn reaches it.
      _ = await channel.SetPlanModeAsync(false, CancellationToken.None).ConfigureAwait(true);
    }

    if (_persistPlanMode is { } persist)
    {
      await persist(false).ConfigureAwait(true);
    }

    RefreshPlanMode();
    await SubmitAsync(PlanModeApprovalMessage).ConfigureAwait(true);
  }

  /// <summary>Copies the live plan-mode flag onto the status bar.</summary>
  private void RefreshPlanMode() =>
      Status.PlanMode = _planMode?.Enabled == true ? "plan · read-only" : string.Empty;

  public async Task SeedUsageAsync(CancellationToken ct = default)
  {
    if (_usageQueries is null)
    {
      return;
    }

    // Named decision (CA1031): a status seed must never fail the session open.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      Result<UsageSummary> summary = await _usageQueries
          .SessionSummaryAsync(_rootId.ToString(), ct).ConfigureAwait(true);
      if (summary.IsSuccess)
      {
        Status.SeedUsage(summary.Value.Totals);
      }
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // Deliberately swallowed: see above.
    }
#pragma warning restore CA1031
  }
  /// <summary>Submits to an agent that runs in its OWN host (issue #330): a LIVE run is steered,
  ///     a SETTLED agent is resumed. Both are the same human gesture, which is why they share
  ///     this one entry point.
  ///     <para>STEER: the text goes to the agent's mailbox in its own host, addressed by agent
  ///     id. The echo is appended ON ACCEPTANCE, carrying the identity the app minted, so the
  ///     agent loop's drain fact releases exactly this echo - the #92 handshake, unchanged.
  ///     A refusal is a typed notice naming the host's reason and renders no echo at all: the
  ///     message was not queued, and claiming otherwise is the silent swallow this path exists
  ///     to remove.</para>
  ///     <para>RESUME: the settled agent's host is gone, so there is nothing to steer. The
  ///     submit relaunches a host for the record and starts a turn with this text as the
  ///     continuation prompt - the act <c>agent.resume</c> performs. The cell leaves its
  ///     finished state so the poller follows the new run, and the text is rendered as the
  ///     user's message at once: it IS the prompt the resumed run works from, so waiting for
  ///     the store to echo it back would leave the input looking ignored.</para>
  ///     <para>NO DOUBLE ECHO: the store read that fills this cell counts the messages it has
  ///     rendered, so a locally appended entry would be rendered a second time when the
  ///     persisted copy arrives. BOTH halves therefore register their echo through
  ///     <see cref="NoteLocalEcho"/>, and the store read releases that echo instead of
  ///     appending the copy.</para></summary>
  /// <param name="input">The submitted text, already trimmed and non-empty.</param>
  private async Task SubmitToHostAgentAsync(string input)
  {
    if (Steering is not { } steering)
    {
      Transcript.AddNotice("Error [NoSteering]: this cell has no way to reach its agent; the message was not sent.");
      return;
    }

    if (!IsSettled)
    {
      await SteerHostAgentAsync(steering, input).ConfigureAwait(true);
      return;
    }

    await ResumeHostAgentAsync(steering, input).ConfigureAwait(true);
  }

  /// <summary>The steer half: one message into the live run's own mailbox. The echo renders and
  ///     its registration is made BEFORE the host is asked, and a refusal RETRACTS both.
  ///     <para>WHY NOT ECHO ON ACCEPTANCE (issue #330 review F2): the poll reads the store every
  ///     interval, and the host persists a drained steer at its own safe point. Registering the
  ///     echo only after the host answered left a window in which the store copy arrived first,
  ///     found nothing to release, and was appended BESIDE the echo that landed afterwards - the
  ///     same message rendered twice, which is the defect this path exists to prevent. The
  ///     registration must therefore exist before the message can possibly come back.</para>
  ///     <para>A REFUSAL IS STILL VISIBLE AND STILL RENDERS NOTHING: the echo is removed and the
  ///     registration forgotten, then the typed notice names the host's own reason. Claiming a
  ///     delivery that did not happen is the silent swallow this issue refuses; showing it for a
  ///     moment and taking it back is not a claim, and the user is left with the notice.</para>
  ///     </summary>
  private async Task SteerHostAgentAsync(IAgentSteering steering, string input)
  {
    Guid pendingId = Guid.NewGuid();
    EchoLocalMessage(input, pendingId);
    Result<bool> accepted;
    try
    {
      accepted = await steering.SteerAsync(_rootId, input, pendingId).ConfigureAwait(true);
    }
    // Named decision (CA1031): a steering fault is the host's absence, not a crash on the UI
    // thread - it becomes the same typed notice a refused deliver produces.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
    {
      accepted = Result.Failure<bool>(new DomainError("SteerFailed", ex.Message));
    }

    if (!accepted.IsSuccess)
    {
      // The message was NOT queued, so nothing is left rendered for it: an echo that stayed
      // would claim a delivery that did not happen.
      RetractLocalEcho(pendingId);
      Transcript.AddNotice($"Error [{accepted.Error.Code}]: your message was not delivered - {accepted.Error.Message}");
    }
  }

  /// <summary>The resume half: relaunch a host for the settled record and start a turn.
  ///     <para>THE ECHO IS REGISTERED FIRST, for the reason the steer half states (issue #330
  ///     review F2): the resumed run persists this text as its prompt, and a host that persists
  ///     it before answering would otherwise have its copy appended beside the echo. A refused
  ///     resume retracts the echo and names the reason, so a resume that did not happen claims
  ///     nothing.</para></summary>
  private async Task ResumeHostAgentAsync(IAgentSteering steering, string input)
  {
    // The identity the echo is rendered under. Nothing names a message id on a resume, so this
    // is the registration's own name: the store copy releases it by arriving.
    Guid resumedId = Guid.NewGuid();
    EchoLocalMessage(input, resumedId);
    Result<AgentId> resumed;
    try
    {
      resumed = await steering.ResumeAsync(_rootId, input).ConfigureAwait(true);
    }
#pragma warning disable CA1031 // Named decision: same rule as the steer half above.
    catch (Exception ex)
#pragma warning restore CA1031 // Do not catch general exception types
    {
      resumed = Result.Failure<AgentId>(new DomainError("ResumeFailed", ex.Message));
    }

    if (!resumed.IsSuccess)
    {
      RetractLocalEcho(resumedId);
      Transcript.AddNotice($"Error [{resumed.Error.Code}]: the agent could not be resumed - {resumed.Error.Message}");
      return;
    }

    // The agent is running again, so the cell leaves its finished state and follows it.
    IsSettled = false;
  }

  /// <summary>Processes one submission. Blank input is ignored. While a turn runs, input
  /// steers it. For normal turns, sets the in-flight task and returns that same
  /// task so callers can await it directly. A RAW leading '/' (no trim — the
  /// spec's slash-detection amendment) resolves through the closed command
  /// registry BEFORE the ! check: a registered name runs its command, and any
  /// other name falls through as an ordinary message. Every other message has its
  /// references resolved first, so a reference that does not resolve refuses the
  /// send and keeps the input.
  /// </summary>
  public async Task SubmitAsync(string rawInput)
  {
    string input = rawInput?.Trim() ?? "";
    if (string.IsNullOrWhiteSpace(input))
    {
      return;
    }

    // A RETIRED CARD HAS NO SESSION BEHIND IT: the shell disposed the container, so a submit
    // can neither run a turn nor reach an agent. It says so instead of doing nothing.
    if (IsRetired)
    {
      Transcript.AddNotice("This agent is closed - the session behind this card is gone, so the message was not sent.");
      return;
    }

    // A HOST AGENT'S INPUT IS NOT A LOCAL TURN (issue #330): the app runs no turn for it, so
    // the submit steers the live run in the agent's own host or resumes the settled agent.
    // The slash and ! surfaces stay with the container cell, which owns this process's
    // commands: a `!` typed into a host agent's cell would run HERE while the agent it was
    // addressed to runs elsewhere.
    if (RunsInOwnHost)
    {
      await SubmitToHostAgentAsync(input).ConfigureAwait(true);
      return;
    }

    // Slash detection reads the RAW input's first character (spec #28: no trim —
    // leading-whitespace input is not slash input) and runs before the ! check.
    if (rawInput!.StartsWith('/', StringComparison.Ordinal))
    {
      await SubmitSlashAsync(rawInput).ConfigureAwait(true);
      return;
    }

    // The ! prefix is a USER-side shell command, not an LLM turn: it runs against the
    // workspace directly — even while a turn is in flight (it never steers the model).
    // Shell input carries no references: what the user types after ! is the command.
    if (input.StartsWith('!', StringComparison.Ordinal))
    {
      await RunCommandAsync(input[1..].Trim()).ConfigureAwait(true);
      return;
    }

    await SendMessageAsync(input).ConfigureAwait(true);
  }

  /// <summary>Resolves a message's references and sends it. A reference that resolves to
  ///     nothing posts a notice and the message still sends: the user asked for the message,
  ///     and a name that resolved to nothing is information rather than a reason to withhold
  ///     it.
  ///     <para>The bubble shows exactly what the user typed, and nothing is appended beneath
  ///     it: a reference is a POINTER, so neither a file is read nor a skill's body fetched.
  ///     The annotation naming each reference rides the USER message to the model, which
  ///     decides whether it needs what the reference points at - it may already hold it from
  ///     an earlier turn.</para></summary>
  private async Task SendMessageAsync(string input)
  {
    string messageText = input;
    string annotation = string.Empty;
    if (_references is not null)
    {
      ReferenceResolution resolved = await _references.ResolveAsync(input, LoadedSkillNames(), CancellationToken.None).ConfigureAwait(true);
      foreach (string notice in resolved.Notices)
      {
        Transcript.AddNotice(notice);
      }

      messageText = resolved.MessageText;
      annotation = resolved.Annotation;
    }

    // The annotation travels with the message, on the same user turn: a reference is part of
    // what the user said, so it never becomes a message of its own.
    string carried = WithAnnotation(messageText, annotation);

    // While a turn runs, input steers it: posted to the session inbox for delivery at the
    // loop's next safe point, and echoed into the transcript immediately. Never dropped.
    if (IsBusy)
    {
      Steer(carried);
      return;
    }

    // Real turn — start and track it.
    _runningTurn = ExecuteTurnAsync(messageText, annotation);
    await _runningTurn.ConfigureAwait(true);
  }

  /// <summary>The skill names whose bodies this conversation already carries, so a
  ///     reference to one is named as loaded instead of as an instruction to load it.</summary>
  private IReadOnlyCollection<string> LoadedSkillNames() =>
      ReferenceResolver.LoadedSkillNames(_conversation.Messages
          .Where(message => message.Role == Role.Tool)
          .Select(message => message.Content));

  /// <summary>The message text with its reference annotation appended, or the text alone when
  ///     the message names nothing.</summary>
  private static string WithAnnotation(string text, string annotation) =>
      annotation.Length == 0 ? text : text + Environment.NewLine + Environment.NewLine + annotation;


  /// <summary>Resolves a slash input through the closed command registry. A registered name
  ///     runs its command with the rest of the input as its arguments; any other name is not
  ///     slash input at all and forwards as an ordinary message.</summary>
  private async Task SubmitSlashAsync(string rawInput)
  {
    string token = rawInput[1..];
    int space = token.IndexOf(' ', StringComparison.Ordinal);
    string name = space < 0 ? token : token[..space];
    string? args = space < 0 ? null : token[(space + 1)..].Trim();

    if (SessionCommandRegistry.Find(name) is { } command)
    {
      await RunSessionCommandAsync(command, args).ConfigureAwait(true);
      return;
    }

    await SendMessageAsync(rawInput).ConfigureAwait(true);
  }

  /// <summary>Runs one registered session command. A name the registry carries but no handler
  ///     serves is a registry/handler mismatch, so it surfaces as a notice rather than a
  ///     silently dropped message.</summary>
  private Task RunSessionCommandAsync(SessionCommand command, string? args)
  {
    ArgumentNullException.ThrowIfNull(command);
    return command.Name switch
    {
      _ when string.Equals(command.Name, "new", StringComparison.OrdinalIgnoreCase) => RunNewSessionCommandAsync(args),
      _ when string.Equals(command.Name, "approve", StringComparison.OrdinalIgnoreCase) => RunApproveCommandAsync(args),
      _ => RefuseUnhandledCommand(command.Name),
    };
  }

  private Task RefuseUnhandledCommand(string name)
  {
    Transcript.AddNotice($"Error [CommandNotHandled]: '/{name}' is registered but has no handler.");
    return Task.CompletedTask;
  }

  /// <summary>Runs the /new session command: every refusal is a typed notice — nothing is
  ///     coerced. Unwired seam: unavailable. Missing prompt: refused with the usage line.
  ///     Otherwise the shell's command delegate runs with the rest of the input as the
  ///     prompt, announced by a notice first. A turn in flight in this session does not
  ///     refuse it: the new agent starts beside this one and this one keeps running.</summary>
  private async Task RunNewSessionCommandAsync(string? args)
  {
    if (_newSessionCommand is null)
    {
      Transcript.AddNotice("The new-session command is unavailable in this session (no shell seam wired).");
      return;
    }

    string prompt = args ?? "";
    if (string.IsNullOrWhiteSpace(prompt))
    {
      Transcript.AddNotice("Give the new session its first prompt: /new <prompt>.");
      return;
    }

    // The prompt is a message like any other, so its references resolve first; a reference
    // that resolves to nothing posts a notice and the command still runs. The prompt goes on
    // UNANNOTATED: the new session resolves it and annotates it once, and an annotation
    // carried in here would be resolved a second time and doubled.
    if (_references is not null)
    {
      ReferenceResolution resolved = await _references.ResolveAsync(prompt, CancellationToken.None).ConfigureAwait(true);
      foreach (string notice in resolved.Notices)
      {
        Transcript.AddNotice(notice);
      }

      prompt = resolved.MessageText;
    }

    Transcript.AddNotice("[new session: starting a fresh session with the prompt you gave.]");
    try
    {
      await _newSessionCommand(prompt).ConfigureAwait(true);
    }
#pragma warning disable CA1031 // Named decision: a command fault must surface as a notice, never an unobserved task exception.
    catch (Exception ex)
    {
      Transcript.AddNotice($"Error [NewSessionCommandFault]: {ex.Message}");
    }
#pragma warning restore CA1031
  }

  /// <summary>Runs the /approve command: exits plan mode and submits the approval message
  ///     that starts the implementation, the same action the status bar's exit control
  ///     performs. Arguments are refused, and so is an approval when the session is not in
  ///     plan mode.</summary>
  private async Task RunApproveCommandAsync(string? args)
  {
    if (!string.IsNullOrWhiteSpace(args))
    {
      Transcript.AddNotice("The /approve command takes no arguments: /approve.");
      return;
    }

    if (_planMode is not { Enabled: true })
    {
      Transcript.AddNotice("This session is not in plan mode; there is no plan to approve.");
      return;
    }

    await ExitPlanModeAsync().ConfigureAwait(true);
  }

  /// <summary>Runs one ! command: echoes a command entry, opens the output card, executes
  ///     through the session's runner (persisting the run and appending the system message for
  ///     the model), and streams the command's real output into the card as the process writes
  ///     it. The command's output never enters the conversation; the system message does.</summary>
  private async Task RunCommandAsync(string command)
  {
    if (string.IsNullOrWhiteSpace(command))
    {
      Transcript.AddNotice("Type a command after the ! (for example: ! git status).");
      return;
    }

    if (_commandRunner is null)
    {
      Transcript.AddNotice("Commands are unavailable in this session (no shell runner wired).");
      return;
    }

    Transcript.AddCommandRun(command);
    CommandRunHandle card = Transcript.BeginCommandResult(command);
    Result<CommandRun> result = await _commandRunner
        .RunAsync(command, line => _uiMarshal(() => Transcript.AppendCommandOutput(card, line)),
            CancellationToken.None)
        .ConfigureAwait(true);
    if (!result.IsSuccess)
    {
      Transcript.FailCommandResult(card, result.Error.Message);
      Transcript.AddNotice($"Error [{result.Error.Code}]: {result.Error.Message}");
      return;
    }

    Transcript.CompleteCommandResult(card, result.Value);
    // Full transparency: the conversation just gained the model-facing system line
    // for this run; the live transcript shows the SAME verbatim text (a resumed
    // session replays it as a system entry - live parity is the contract).
    // Spec D6: the host owns the conversation the model reads, so the line must ALSO
    // travel with the next turn — otherwise command_output is never discoverable.
    _pendingPreTurn.Add(new RootTurnPreTurnMessage("system", result.Value.ModelFacingLine));
    Transcript.AddSystemMessage(result.Value.ModelFacingLine);
  }

  /// <summary>
  /// Applies the user's effort-picker choice: sets the session's reasoning effort
  /// (null returns it to the provider default) and updates the status bar. Applies
  /// from the next turn, root and children alike; persisted per workspace by the shell.
  /// </summary>
  public void ApplyEffortChoice(ReasoningEffort? effort)
  {
    if (_modelPreferences is null)
    {
      Transcript.AddNotice("Effort choice is unavailable in this session (no model preferences wired).");
      return;
    }

    _modelPreferences.ReasoningEffort = effort;
    Status.Effort = EffortLevels.DisplayName(effort);
    Transcript.AddNotice(effort is null
        ? "Reasoning effort set to the model default; applies from the next turn."
        : $"Reasoning effort set to {EffortLevels.DisplayName(effort.Value)}; applies from the next turn.");
  }

  /// <summary>
  /// Applies a Model Settings save: the effort choice and every non-null knob
  /// land on the session's live model preferences (null = unset — the resolved
  /// config's value applies; a null effort returns it to the model default), and
  /// the serialized OpenRouter provider settings ride along verbatim. Applies
  /// from the next turn, root and children alike; persisted per workspace by the
  /// shell. Mirrors ApplyEffortChoice.
  /// </summary>
  public void ApplySamplingSettings(SessionModelPreferences settings)
  {
    if (_modelPreferences is null)
    {
      Transcript.AddNotice("Sampling settings are unavailable in this session (no model preferences wired).");
      return;
    }

    _modelPreferences.ReasoningEffort = settings.ReasoningEffort;
    Status.Effort = EffortLevels.DisplayName(settings.ReasoningEffort);
    _modelPreferences.Temperature = settings.Temperature;
    _modelPreferences.MaxTokens = settings.MaxTokens;
    _modelPreferences.TopP = settings.TopP;
    _modelPreferences.TopK = settings.TopK;
    _modelPreferences.FrequencyPenalty = settings.FrequencyPenalty;
    _modelPreferences.PresencePenalty = settings.PresencePenalty;
    _modelPreferences.RepetitionPenalty = settings.RepetitionPenalty;
    _modelPreferences.MinP = settings.MinP;
    _modelPreferences.TopA = settings.TopA;
    _modelPreferences.Seed = settings.Seed;
    _modelPreferences.Verbosity = settings.Verbosity;
    _modelPreferences.ParallelToolCalls = settings.ParallelToolCalls;
    _modelPreferences.ProviderSettings = settings.ProviderSettings;
    Transcript.AddNotice("Sampling settings applied; they take effect from the next turn.");
  }

  /// <summary>The model that will serve this session: the user's pick when there is
  ///     one, the session's default model otherwise. The default is STATED (written into
  ///     the live preferences) rather than left unnamed: the resolver never substitutes a
  ///     model the session did not name - an unnamed session fails every turn with "no
  ///     model is selected" - and the status bar must name exactly what serves.
  ///     <para>2026-10-22: the resolver used to serve the provider's routing model for
  ///     any session that had not named one, while the app displayed a different pick.</para></summary>
  private static string ResolveServingModel(SessionModelPreferences? preferences, string defaultModelId)
  {
    if (preferences is null)
    {
      return defaultModelId;
    }

    if (preferences.ModelIds is { Count: > 0 } named)
    {
      return named[0];
    }

    preferences.ModelIds = [defaultModelId];
    return defaultModelId;
  }

  /// <summary>The badge the status bar shows for the retention tier in force: the promise,
  ///     not the acronym.
  ///     <para>THE BADGE IS THE ONLY WAY TO SEE THE TIER WITHOUT REOPENING THE DIALOG, and every
  ///     tier is named. A session that has loosened its policy says so instead of showing
  ///     silence, because the loosened tier is the one that changes what the provider may keep
  ///     of the user's prompts.</para></summary>
  public static string RetentionBadge(RetentionPolicy retention) => RetentionPolicies.StatusBadge(retention);

  /// <summary>The tier a session routes under: the one its preferences state, or the strict tier
  ///     when they state none.</summary>
  private static RetentionPolicy EffectiveRetention(SessionModelPreferences? preferences)
      => preferences?.Retention ?? RetentionPolicy.ZeroDataRetention;

  /// <summary>
  /// Applies the user's picker choice: pins the session's MODEL, ROUTING VARIANT, and retention
  /// policy, updates the status bar, and announces the change. Applies from the next turn, root
  /// and children alike; persisted per workspace by the shell.
  /// <para>THE VARIANT IS THE SECOND HALF OF THE DECISION. It is a suffix on the model id, so it
  /// is what the provider routes on - committing only the model would leave the turn on Standard
  /// routing while the dialog reported the tradeoff the user chose. A null
  /// <paramref name="variant"/> CLEARS it rather than inheriting the previous one, which would
  /// silently keep routing under a tradeoff the user just moved away from.</para>
  /// <para>THE RETENTION POLICY IS THE THIRD, and unlike the variant its null is not a clear: a
  /// caller that names only a model states nothing about retention, so the session keeps the
  /// policy it had rather than having one invented for it.</para>
  /// </summary>
  /// <param name="entries">The ordered model+vendor list to serve: entry 1 runs and the rest
  ///     are the ordered backups. An empty list is refused, because a session with no model has
  ///     nothing to serve and no empty state to fall back to.</param>
  /// <param name="variant">The routing variant, or null for the provider's own routing.</param>
  /// <param name="retention">The retention tier to enforce, or null to keep the session's
  ///     current tier.</param>
  /// <param name="mode">How each turn walks the list, or null to keep the session's current
  ///     mode.</param>
  public void ApplyModelChoice(IReadOnlyList<ModelSelectionEntry> entries, ModelVariant? variant = null,
      RetentionPolicy? retention = null, ModelListMode? mode = null)
  {
    ArgumentNullException.ThrowIfNull(entries);
    if (_modelPreferences is null)
    {
      Transcript.AddNotice("Model choice is unavailable in this session (no model preferences wired).");
      return;
    }

    if (entries.Count == 0)
    {
      Transcript.AddNotice("A session needs at least one model; the model list was left unchanged.");
      return;
    }

    IReadOnlyList<string> modelIds = [.. entries.Select(entry => entry.ModelId)];
    // The list lands whole: a reopened or relaunched session serves the same models in the
    // same order, each under the vendor it names. The status bar names the HEAD, because entry 1
    // is the model that runs - a backup that answered one turn never becomes the head.
    string chosen = modelIds[0];
    // A picked list is the whole list again: every model a turn dropped returns.
    _modelDrops.Clear();
    _modelPreferences.Entries =
        [.. entries.Select(entry => new ModelSelectionEntry(entry.ModelId, entry.Vendor))];
    _modelPreferences.ModelVariant = variant;
    // Null means the caller stated no tier (a picker that only names a model), and the
    // session keeps whatever it had - which, for a session that never stated one, is the
    // strict default the overlay applies.
    _modelPreferences.Retention = retention ?? _modelPreferences.Retention;
    _modelPreferences.ModelListMode = mode ?? _modelPreferences.ModelListMode;
    Status.ModelId = chosen;
    Status.BackupCountText = BackupCountText(modelIds.Count);
    Status.SurvivingModelIds = [.. modelIds];
    // The status line names the routing the request will actually carry, by its bare name
    // ('Nitro', 'Floor') - the caption beneath the Routing dropdown explains what each one
    // trades. Standard renders as nothing: the default is not a decision the user made, and a
    // bar labeling every session 'Standard' would be noise.
    Status.ServingVariant = variant is { } committed && committed != ModelVariant.Standard
        ? ModelVariants.Describe(committed)
        : string.Empty;
    // The bar names the tier in force for all three, so a session that has loosened its policy
    // says so instead of showing silence.
    Status.ServingRetention = RetentionBadge(EffectiveRetention(_modelPreferences));
    // The capability follows the pick: a turn's model and the image surfaces' answer must not
    // disagree about whether the model can see.
    RefreshVision();
    Transcript.AddNotice(ChoiceNotice(chosen, modelIds.Count, variant));
  }

  /// <summary>Applies a choice stated as bare model ids, with every entry naming no vendor so
  ///     the session's own binding serves them.</summary>
  /// <param name="modelIds">The ordered model ids to serve.</param>
  /// <param name="variant">The routing variant, or null for the provider's own routing.</param>
  /// <param name="retention">The retention tier to enforce, or null to keep the session's
  ///     current tier.</param>
  /// <param name="mode">How each turn walks the list, or null to keep the session's current
  ///     mode.</param>
  public void ApplyModelChoice(IReadOnlyList<string> modelIds, ModelVariant? variant = null,
      RetentionPolicy? retention = null, ModelListMode? mode = null)
      => ApplyModelChoice([.. modelIds.Select(id => new ModelSelectionEntry(id))], variant,
          retention, mode);

  /// <summary>Applies a model choice stated as one value: every member the choice states
  ///     lands on the session's live preferences and every member it leaves unstated keeps
  ///     what the session already had, so a launch that names only a model keeps the
  ///     workspace's routing variant, retention tier, effort, and sampling knobs. The status
  ///     bar and the vision fact follow the choice, and the change is announced.</summary>
  /// <param name="choice">The choice to apply.</param>
  public void ApplyModelChoice(ModelChoice choice)
  {
    ArgumentNullException.ThrowIfNull(choice);
    if (_modelPreferences is null)
    {
      Transcript.AddNotice("Model choice is unavailable in this session (no model preferences wired).");
      return;
    }

    if (choice.Entries is { Count: 0 })
    {
      Transcript.AddNotice("A session needs at least one model; the model list was left unchanged.");
      return;
    }

    choice.ApplyTo(_modelPreferences);
    if (choice.Entries is not null)
    {
      _modelDrops.Clear();
    }

    IReadOnlyList<string> surviving = SurvivingModels();
    Status.ModelId = surviving[0];
    Status.BackupCountText = BackupCountText(surviving.Count);
    Status.SurvivingModelIds = [.. surviving];
    Status.ServingVariant = _modelPreferences.ModelVariant is { } variant
        && variant != ModelVariant.Standard
            ? ModelVariants.Describe(variant)
            : string.Empty;
    Status.ServingRetention = RetentionBadge(EffectiveRetention(_modelPreferences));
    Status.Effort = EffortLevels.DisplayName(_modelPreferences.ReasoningEffort);
    RefreshVision();
    Transcript.AddNotice(ChoiceNotice(Status.ModelId, surviving.Count, _modelPreferences.ModelVariant));
  }

  /// <summary>Re-resolves the session's model vision fact from the current selection. Fire and
  ///     forget: the fact is read synchronously by image tools, so a slow catalog read must never
  ///     hold the UI thread that committed the choice.</summary>
  private void RefreshVision()
  {
    if (_vision is null)
    {
      return;
    }

    _ = Task.Run(async () =>
    {
      try
      {
        // The refresh outlives the turn that triggered it and is not part of it, so it takes
        // no turn token: a committed choice must be reflected even between turns.
        await _vision.RefreshAsync(CancellationToken.None).ConfigureAwait(false);
      }
#pragma warning disable CA1031 // Named decision: a capability refresh must never fail the session.
      catch (Exception)
#pragma warning restore CA1031
      {
        // The fact keeps its previous answer; the next selection change retries.
      }
    }, CancellationToken.None);
  }

  /// <summary>The vendor that serves <paramref name="modelId"/>, as the status bar names it, or
  ///     empty when no entry in the session's list attributes that model to a vendor.
  ///     <para>THE ATTRIBUTION COMES FROM THE LIST, not from the session's recorded binding: two
  ///     vendors can serve the same model id at different prices and quotas, so the row the user
  ///     picked is the only thing that says which one is in play.</para></summary>
  /// <param name="modelId">The model id the bar names.</param>
  private string VendorTextOf(string modelId)
  {
    if (_modelPreferences?.Entries is not { Count: > 0 } entries)
    {
      return string.Empty;
    }

    ModelSelectionEntry? match = entries.FirstOrDefault(
        entry => string.Equals(entry.ModelId, modelId, StringComparison.Ordinal));
    return match?.Vendor is { } vendor ? ModelVendors.DisplayName(vendor) : string.Empty;
  }

  /// <summary>The number of entries a preference names, or zero when it names no list. Extracted
  ///     so the constructor states the count without a null-conditional chain of its own.</summary>
  private static int ModelCountOf(SessionModelPreferences? preferences)
      => preferences?.ModelIds?.Count ?? 0;

  /// <summary>The status bar's backup count: '· 2 backups' for a three-entry list, '· 1 backup'
  ///     for two, and EMPTY for one - a single-model session says nothing extra, because it has
  ///     no failover to report.</summary>
  public static string BackupCountText(int modelCount) => modelCount switch
  {
    <= 1 => string.Empty,
    2 => "· 1 backup",
    _ => $"· {modelCount - 1} backups",
  };

  /// <summary>The model-preferences carrier this turn sends: the session's preferences with the
  ///     surviving model list, or null when the session has no preferences to send.
  ///     <para>The carrier is a copy, so the session's live preferences - the user's own list -
  ///     are never rewritten by a drop.</para></summary>
  private string? TurnModelPreferences()
  {
    if (_modelPreferences is null)
    {
      return null;
    }

    SessionModelPreferences sent = new();
    sent.CopyFrom(_modelPreferences);
    // THE ENTRIES TRAVEL, NOT THE IDS: the host walks this list, and an entry's vendor is what
    // decides which provider serves it. Assigning ModelIds would clear every vendor.
    sent.Entries = [.. SurvivingEntries()];
    return SessionModelPreferencesJson.Serialize(sent);
  }

  /// <summary>The stored model list minus every model this session has dropped, with each
  ///     entry's vendor intact. A session with no stored list resolves to the one model it named
  ///     at construction.</summary>
  private IReadOnlyList<ModelSelectionEntry> SurvivingEntries()
  {
    IReadOnlyList<ModelSelectionEntry> stored = _modelPreferences?.Entries is { Count: > 0 } named
        ? named
        : [new ModelSelectionEntry(SessionDefaultModelId)];
    return [.. stored.Where(entry => !_modelDrops.IsDropped(entry.ModelId))];
  }

  /// <summary>The stored model list minus every model this session has dropped. A session with
  ///     no stored list resolves to the one model it named at construction.</summary>
  private IReadOnlyList<string> SurvivingModels() =>
      [.. SurvivingEntries().Select(entry => entry.ModelId)];

  /// <summary>Drops the first surviving model when a turn failed a model-verdict code, and
  ///     returns true when the same turn should go out again on what survives. The drop is
  ///     stated in the transcript and reflected in the status bar. A session with one model left
  ///     falls back to nothing, and every other failure code is left to the loop that owns it.
  ///     <para>THE VERDICT IS READ FROM EITHER SHAPE AN ATTEMPT CAN RETURN. A turn run in this
  ///     process fails with a typed Result; a turn run in the conversation host settles as a
  ///     SUCCESS whose payload is the typed failure line, so reading only the Result would leave
  ///     every host turn undroppable — the model that refused would keep serving.</para>
  ///     </summary>
  private bool TryDropRefusingModel(Result<string> result)
  {
    if (VerdictCodeOf(result) is not { } code)
    {
      return false;
    }

    IReadOnlyList<ModelSelectionEntry> surviving = SurvivingEntries();
    if (surviving.Count <= 1)
    {
      return false;
    }

    ModelSelectionEntry refusing = surviving[0];
    if (!_modelDrops.Drop(refusing.ModelId))
    {
      return false;
    }

    Status.SurvivingModelIds = [.. SurvivingModels()];
    Status.BackupCountText = BackupCountText(Status.SurvivingModelIds.Count);
    Transcript.AddNotice(DropNotice(refusing, code, Status.SurvivingModelIds.Count));
    return true;
  }

  /// <summary>Records one drop the TURN LOOP reported, and reflects it in the status bar.
  ///     <para>THE LOOP IS THE AUTHORITY WHEN IT WALKS: it has already advanced to the next
  ///     entry, so this method must not decide a second time whether the model may be dropped.
  ///     It only records what the loop stated, which is what keeps the surviving list and the
  ///     transcript agreeing with the turn that actually ran.</para>
  ///     <para>A REFUSED CREDENTIAL IS NEVER RECORDED AS A DROP: the loop does not advance past
  ///     one, so recording it would remove a model the turn refused to remove.</para>
  ///     </summary>
  /// <param name="modelId">The model the loop dropped.</param>
  /// <param name="vendor">The vendor that served it, or null when none was named.</param>
  /// <param name="code">The code it failed with.</param>
  private void RecordWalkDrop(string modelId, string? vendor, string code)
  {
    if (!TurnRetryPolicy.IsDropVerdict(code) || !_modelDrops.Drop(modelId))
    {
      return;
    }

    Status.SurvivingModelIds = [.. SurvivingModels()];
    Status.BackupCountText = BackupCountText(Status.SurvivingModelIds.Count);
    Transcript.AddNotice(DropNotice(new ModelSelectionEntry(modelId, vendor), code,
        Status.SurvivingModelIds.Count));
  }

  /// <summary>The model-verdict code an attempt failed with, or null when the attempt did not
  ///     fail that way. A success carries a verdict only when its payload IS the typed failure
  ///     line; an answer that merely begins with the word 'Error' is an answer
  ///     (<see cref="IsErrorSettle"/>).</summary>
  private static string? VerdictCodeOf(Result<string> attempt)
  {
    string? code = attempt.IsSuccess ? ErrorCodeOf(attempt.Value) : attempt.Error.Code;
    return code is not null && TurnRetryPolicy.IsModelVerdict(code) ? code : null;
  }

  /// <summary>The transcript line a drop writes, naming the model, its vendor, what it did, and
  ///     how many models are left. One is singular: '1 model left'.
  ///     <para>THE VENDOR IS STATED WHENEVER AN ENTRY NAMES ONE, because the same model id served
  ///     by two vendors is two rows and they differ in price and quota: a line naming only the id
  ///     would leave the user unable to tell which of their two rows was removed. An entry that
  ///     names none states the vendor the session's own list attributes to that model, and no
  ///     parenthetical at all when the list attributes none.</para></summary>
  private string DropNotice(ModelSelectionEntry entry, string code, int surviving) =>
      $"{Label(entry)} was {VerdictPhrase(code)}; removed for this session - "
      + $"{surviving} {(surviving == 1 ? "model" : "models")} left";

  /// <summary>One entry as a transcript line names it: the model id, and the vendor in
  ///     parentheses when the entry names one. An entry that names none takes the vendor the
  ///     session's own list attributes to that model, and states nothing when the list does not
  ///     attribute it to any - a line never invents a vendor for a model nobody named one for.
  ///     </summary>
  private string Label(ModelSelectionEntry entry)
  {
    string vendor = entry.Vendor is { } named
        ? ModelVendors.DisplayName(named)
        : VendorTextOf(entry.ModelId);
    return vendor.Length > 0 ? $"{entry.ModelId} ({vendor})" : entry.ModelId;
  }

  /// <summary>The transcript line a spent list writes: the last model's verdict, and the one act
  ///     that resolves it. The provider's own failure line follows it, so the fault's detail is
  ///     never lost.</summary>
  private string ExhaustedNotice(string code, IReadOnlyList<ModelSelectionEntry> surviving) =>
      $"{Label(surviving[0])} was {VerdictPhrase(code)} and no other model is left to serve "
      + "this turn - pick another model in Model Settings.";

  /// <summary>What a model-verdict code did, in the user's words.</summary>
  private static string VerdictPhrase(string code)
      => code == "RateLimited" ? "rate limited" : "rejected";

  /// <summary>The transcript notice a model change writes, naming the head, the backup count
  ///     when there is one, and the routing variant when one was committed.</summary>
  private static string ChoiceNotice(string head, int modelCount, ModelVariant? variant)
  {
    string backups = modelCount > 1 ? $" and {modelCount - 1} backup(s)" : string.Empty;
    return variant is { } served && served != ModelVariant.Standard
        ? $"Model set to {head}{backups} with {ModelVariants.Describe(served)}; applies from the next turn."
        : $"Model set to {head}{backups}; applies from the next turn.";
  }

  /// <summary>Awaits the in-flight turn task. Returns a completed task if no turn is running.</summary>
  public Task WaitForTurnAsync() => _runningTurn ?? Task.CompletedTask;

  /// <summary>Releases pinned steering echoes on the ROOT loop's own drain fact (issue #253
  ///     B3). Only the root's drain counts: a CHILD's drain names messages the user never
  ///     typed into this transcript, and releasing on one would unpin an echo the model has
  ///     not seen. The root agent carries the session's persisted root id, which is what the
  ///     loop stamps on the fact.</summary>
  private sealed class SteerDrainSubscriber(AgentId rootId, Action<IReadOnlyList<Guid>> onDrained)
      : IAgentEventSubscriber
  {
    public void OnEvent(AgentEvent evt)
    {
      if (evt is MailboxDrainedEvent { Count: > 0 } drained && drained.Id == rootId)
      {
        onDrained(drained.MessageIds);
      }
    }
  }

  /// <summary>
  /// Completes the root session on graceful exit (tab close or window close).
  /// Persistence failures surface as transcript notices — teardown itself never throws.
  /// </summary>
  public async Task ShutdownAsync()
  {
    // M17: release decoded screenshot bitmaps when the tab shuts down.
    _drainLease?.Dispose();
    _drainLease = null;
    _languageWatch?.Dispose();
    _languageWatch = null;
    // Issue #8: stop the workbench's poller and detach its event subscriptions; a
    // closed tab must not keep reading the database once a second.
    // Issue #307 D6: a SHARED rail belongs to the tab, not to this cell - disposing it here
    // would kill the pane every other cell in the tab is reading. Only the rail this
    // view-model built itself is its to dispose.
    if (_sharedWorkbench is null)
    {
      Workbench.Dispose();
    }
    // A TRANSCRIPT THAT STAYS ON SCREEN KEEPS ITS CONTENT (issue #329). A retired chain step's
    // cell remains as a finished card (D7), so clearing its entries would leave a card that
    // promises a transcript and renders nothing. The decoded images are released either way,
    // which is what the disposal exists for; a transcript nothing renders clears entirely.
    if (_keepsTranscript)
    {
      Transcript.ReleaseEntries();
    }
    else
    {
      Transcript.DisposeEntries();
    }

    await _lifecycle.CompleteAsync(_rootId, ReportPersistenceError).ConfigureAwait(true);
  }


  /// <summary>Whether this view-model's transcript outlives its session (issue #329): true for a
  ///     session whose cell stays in the grid as a finished card after the session is retired.
  ///     <para>WRITTEN BY <see cref="MarkRetired"/> AS WELL AS AT CONSTRUCTION (issue #332): a
  ///     card that is retired becomes a finished record by definition, so its teardown keeps the
  ///     entries it is still rendering.</para></summary>
  private bool _keepsTranscript;


  private async Task ExecuteTurnAsync(string input, string annotation)
  {
    try
    {
      await ExecuteTurnCoreAsync(input, annotation);
    }
    // A faulting turn must surface, never vanish: the view fire-and-forgets the turn
    // task (an unobserved exception is invisible), so the fault is delivered to the
    // transcript instead — the user sees it, and so does any diagnostic session.
#pragma warning disable CA1031 // Named decision: the turn loop is a fault boundary.
    catch (Exception ex)
    {
      Transcript.AddNotice($"Error [TurnFault]: {ex}");
    }
#pragma warning restore CA1031
    finally
    {
      _turnCts = null;
      Status.Phase = TurnPhase.Ready;
      RefreshPlanMode();
      IsBusy = false;
      _ = _launchedTurn.TrySetResult(_lastTurnOutcome
          ?? TurnOutcome.Failed("the turn ended without producing an outcome."));
      // The turn is over: this is the moment idleness BEGINS for the root supervisor
      // (issue #301 D5). Emitted from the finally so a faulted or cancelled turn settles
      // the clock too - a session whose turn threw is idle, not busy.
    }
  }

  private async Task ExecuteTurnCoreAsync(string input, string annotation)
  {
    MessageCount++;

    // Staged images (issue #20) attach to THIS user message and clear: the parts ride
    // the conversation message (and the provider wire); the transcript entry shows the
    // decoded strip. A payload that no longer decodes degrades to a notice (I13).
    List<TranscriptImage>? transcriptImages = null;
    List<string>? transcriptImageLabels = null;
    IReadOnlyList<MessagePart>? imageParts = null;
    if (PendingImages.Count > 0)
    {
      imageParts = [.. PendingImages.Select(p => new MessagePart.ImagePart(p.MediaType, Convert.ToBase64String(p.Bytes)))];
      transcriptImages = [];
      transcriptImageLabels = [.. PendingImages.Select(p => p.Label)];
      foreach (PendingImage p in PendingImages)
      {
        try
        {
          transcriptImages.Add(new TranscriptImage(p.Bytes));
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException)
        {
          Transcript.AddNotice($"[chat] staged image '{p.Label}' could not be decoded and was skipped.");
        }
      }

      ClearPendingImages();
    }

    // ONE identity per SUBMIT, minted here and carried by every attempt: minting it inside
    // the send loop would give a resend a fresh id and defeat the host's deduplication.
    string userMessageId = Guid.NewGuid().ToString("N");
    // The bubble shows what the user typed; the reference annotation rides the message the
    // model reads, because a pointer the user put in their message is part of the message.
    Transcript.AddUser(input, transcriptImages, transcriptImageLabels, userMessageId);
    Status.Phase = TurnPhase.Thinking;
    IsBusy = true;
    // THE ROW FOLLOWS THE TURN. A turn that ended wrote a terminal row, so a second turn must
    // put it back to Running or the record would describe a session at rest while it works.
    await _lifecycle.RecordStatusAsync(_rootId, AgentStatus.Running, null, null,
        ReportRowFault).ConfigureAwait(true);

    CancellationTokenSource cts = new();
    _turnCts = cts;

    // The pre-turn mutations are read once, before the first attempt, so every request this
    // turn sends carries the same ones.
    IReadOnlyList<RootTurnPreTurnMessage> preTurn = [.. _pendingPreTurn];
    _pendingPreTurn.Clear();

    int messageCountBefore = _conversation.Messages.Count;
    TurnFacts facts = new(WithAnnotation(input, annotation), imageParts, preTurn, userMessageId, cts.Token);
    Result<string>? result = await RunTurnAsync(facts).ConfigureAwait(true);
    // THE OUTCOME IS RECORDED BEFORE ANY EARLY RETURN: a turn whose stream sink faulted produced
    // no answer, and its caller must still learn that rather than wait for a turn that is over.
    _lastTurnOutcome = TurnOutcome.From(result);
    if (result is null)
    {
      return;
    }

    await PersistTurnAsync(messageCountBefore, result, facts.Pruned || facts.Shrunk);
    RenderTurnOutcome(result, facts.SawStream);
    // THE TURN'S OUTCOME IS ITS ROW'S TERMINAL STATE. A session launched for a purpose is read
    // back through its record, so a turn that ended without writing one would leave the row
    // Running for ever and its caller waiting on work that is over.
    await _lifecycle.RecordStatusAsync(_rootId, StatusOf(result), ReasonOf(result),
        result.IsSuccess ? result.Value : null, ReportRowFault).ConfigureAwait(true);
  }

  /// <summary>Runs the turn's attempts: one send, then a resend after each model-verdict failure
  ///     while more than one model survives, and after each host loss while reconnects remain.
  ///     <para>Null means an attempt's sink faulted. That is already a notice, and the turn has
  ///     no outcome to persist or render.</para></summary>
  private async Task<Result<string>?> RunTurnAsync(TurnFacts facts)
  {
    int reconnects = 0;
    while (true)
    {
      // The turn is over when the user stops it between attempts, and nothing is rendered.
      if (facts.Ct.IsCancellationRequested)
      {
        return Result.Failure<string>(new DomainError("TurnCancelled", "the turn was stopped."));
      }

      // One bridge per attempt: a resend draws its own drain instead of appending into the
      // failed attempt's coalescing window.
      StreamBridge bridge = new(_streamSink, coalesce: true);
      bridge.Start();
      Result<string> attempt = await SendAttemptAsync(facts, bridge).ConfigureAwait(true);

      // Close the channel so the pump can drain all buffered events.
      bridge.MarkTurnComplete();
      if (!await DrainAttemptAsync(bridge).ConfigureAwait(true))
      {
        return null;
      }

      // A model that refused or throttled this turn leaves the list and the same turn goes out
      // again on what survives. This is a MODEL-LIST decision, not a transport one: it holds
      // whether the turn ran in the host or in this process.
      if (TryDropRefusingModel(attempt))
      {
        continue;
      }

      // A model verdict with nothing left to fall back to ends the turn, and the line says so
      // before the provider's own text: the attempt stops here, so the user needs to know the
      // list is spent rather than read a bare throttle as a passing fault.
      if (VerdictCodeOf(attempt) is { } spent)
      {
        Transcript.AddNotice(ExhaustedNotice(spent, SurvivingEntries()));
      }

      // A host that is gone is not this turn's fault, so the same turn goes out again over a
      // fresh connection. The reconnects are bounded; once they are spent the transport's own
      // failure is the turn's outcome, and it names how many reconnects were attempted.
      if (!await ReconnectAsync(facts, attempt, reconnects).ConfigureAwait(true))
      {
        return NameReconnects(attempt, reconnects);
      }

      reconnects++;
    }
  }

  /// <summary>The reconnects one turn may spend on a host that died under it.</summary>
  private const int MaxHostReconnects = 2;

  /// <summary>True when the receipt means the HOST is gone rather than the turn failing. Only
  ///     <c>HostUnavailable</c> is a reconnect's business: a payload the seam refused, a stopped
  ///     turn, and a silent host are all decisions the turn itself answers.</summary>
  private static bool IsHostLoss(Result<string> attempt)
      => !attempt.IsSuccess && string.Equals(attempt.Error.Code, "HostUnavailable", StringComparison.Ordinal);

  /// <summary>Reconnects for one host loss, rendering one notice. False means the turn ends here:
  ///     either the reconnects are spent or the host could not be reached again.</summary>
  private async Task<bool> ReconnectAsync(TurnFacts facts, Result<string> attempt, int spent)
  {
    if (RootTurnChannel is not { } channel || !IsHostLoss(attempt) || spent >= MaxHostReconnects)
    {
      return false;
    }

    Result<bool> reconnected = await channel.ReconnectAsync(facts.Ct).ConfigureAwait(true);
    Transcript.AddNotice(reconnected.IsSuccess
        ? $"[host] reconnect {spent + 1} of {MaxHostReconnects}: the turn is being sent again."
        : $"[host] reconnect {spent + 1} of {MaxHostReconnects} failed: {reconnected.Error.Message}");
    return reconnected.IsSuccess;
  }

  /// <summary>The turn's failure line, naming the reconnects it spent. A failure the host
  ///     connection never bore is returned untouched.</summary>
  private static Result<string> NameReconnects(Result<string> attempt, int reconnects)
      => attempt.Error is not { } failure || !IsHostLoss(attempt) || reconnects == 0
          ? attempt
          : Result.Failure<string>(new DomainError(failure.Code,
              $"{failure.Message} ({reconnects} reconnect(s) attempted)"));

  /// <summary>Sends ONE attempt: the host channel when the session has one, the in-process
  ///     runtime otherwise. Everything an attempt needs is the turn's, so a resend sends exactly
  ///     what the failed attempt sent, and its fragments travel through the bridge it was handed.
  ///     </summary>
  private Task<Result<string>> SendAttemptAsync(TurnFacts facts, StreamBridge bridge)
      => RootTurnChannel is { } channel
          ? SendTurnToHostAsync(channel, facts, bridge,
              StreamObserver(facts), facts.Ct)
          : RunTurnInProcessAsync(facts.Input, facts.ImageParts, bridge, StreamObserver(facts),
              () => facts.Pruned = true, () => facts.Shrunk = true, facts.Ct);

  /// <summary>The attempt's stream observer: it records that this turn streamed text.</summary>
  private static Action StreamObserver(TurnFacts facts) => () =>
  {
    facts.SawStream = true;
  };

  /// <summary>Awaits the attempt's bridge, so every fragment it produced has been applied. False
  ///     means the sink faulted: the fault is already a notice, and the turn must not read as
  ///     having produced an answer.</summary>
  private async Task<bool> DrainAttemptAsync(StreamBridge bridge)
  {
    try
    {
      await bridge.DrainUntilIdleAsync().ConfigureAwait(true);
      return true;
    }
    // Named decision (CA1031): a sink fault must surface as an error notice —
    // the turn loop keeps running and the VM never crashes.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
    {
      // Sink fault — surface as an error notice rather than crashing the VM.
      Transcript.AddNotice($"Error [StreamFault]: {ex.Message}");
      return false;
    }
#pragma warning restore CA1031
  }

  /// <summary>One turn's own facts, carried across its attempts: the input, the images and
  ///     pre-turn mutations every request repeats, the turn's cancellation, and the flags
  ///     persistence and rendering read once the turn is over.</summary>
  private sealed class TurnFacts(string input, IReadOnlyList<MessagePart>? imageParts,
      IReadOnlyList<RootTurnPreTurnMessage> preTurn, string userMessageId, CancellationToken ct)
  {
    public string Input { get; } = input;

    /// <summary>This submit's identity for the user message, the same on every attempt.</summary>
    public string UserMessageId { get; } = userMessageId;

    public IReadOnlyList<MessagePart>? ImageParts { get; } = imageParts;

    public IReadOnlyList<RootTurnPreTurnMessage> PreTurn { get; } = preTurn;

    public CancellationToken Ct { get; } = ct;

    /// <summary>True once any attempt streamed a fragment.</summary>
    public bool SawStream { get; set; }

    /// <summary>True once an attempt compacted the conversation.</summary>
    public bool Pruned { get; set; }

    /// <summary>True once an attempt shrank the conversation.</summary>
    public bool Shrunk { get; set; }
  }

  /// <summary>Writes the turn's outcome to the transcript: the typed failure line, the answer
  ///     when nothing streamed it, or an error payload the host settled with.
  ///     <para>A HOST turn that streams partial text and then settles with an error payload is
  ///     still a failure the user must see: the transport Result is a SUCCESS (the settle
  ///     arrived), so the error is read from the payload — otherwise a truncated answer would
  ///     render with no error at all, which the in-process path never did.</para></summary>
  private void RenderTurnOutcome(Result<string> result, bool sawStream)
  {
    if (!result.IsSuccess)
    {
      Transcript.AddNotice($"Error [{result.Error.Code}]: {result.Error.Message}");
      return;
    }

    // A VALUE THE TRANSCRIPT ALREADY STATES IS NOT STATED AGAIN. A turn that ended by handing
    // the work to a successor has already appended that line mid-turn, so rendering the value
    // would make the transcript say the same thing twice - and the reader would have to work out
    // whether the second line was a second event.
    if (Transcript.Entries.Count > 0
        && string.Equals(LastEntryText(Transcript.Entries[^1]), result.Value, StringComparison.Ordinal))
    {
      return;
    }

    if (!sawStream)
    {
      Transcript.AddNotice(result.Value);
      return;
    }

    if (IsErrorSettle(result.Value))
    {
      Transcript.AddNotice(result.Value);
    }
  }

  /// <summary>The text one transcript entry states, whichever kind carries it: the loop's own
  ///     lines arrive as a System message in-process and as a notice over the wire, and both are
  ///     the same fact to a reader.</summary>
  private static string LastEntryText(TranscriptEntry entry) => entry switch
  {
    SystemMessageEntry system => system.Text,
    NoticeEntry notice => notice.Text,
    _ => string.Empty,
  };

  /// <summary>Runs one turn in THIS process. Only a session with no host channel reaches
  ///     this path — the app's own production wiring always has one (spec D6), so this is
  ///     the headless/test-host shape: a container that deliberately opted into the
  ///     in-process runtime. It stays byte-identical to the pre-thin-client behavior.
  ///     <para>The turn's own cancellation is a TYPED TurnCancelled result, never an
  ///     escaped OperationCanceledException: the stop button cancels <paramref name="ct"/>
  ///     and the user must read 'stopped' rather than a fault.</para></summary>
  private async Task<Result<string>> RunTurnInProcessAsync(string input,
      IReadOnlyList<MessagePart>? imageParts, StreamBridge bridge,
      Action onStreamed, Action onPruned, Action onShrunk, CancellationToken ct)
  {
    try
    {
      return await _runner(
          new SendMessageCommand(input, imageParts),
          ct,
          new TurnCallbacks(
              OnContentDelta: d =>
              {
                onStreamed();
                bridge.OnContentDelta(d);
              },
              OnReasoningDelta: bridge.OnReasoningDelta,
              OnIterationEnd: bridge.OnIterationEnd,
              OnContextUpdate: snapshot => Status.SetContext(snapshot),
              OnUsageRecorded: row => Status.AddUsage(row),
              OnPruned: _ => onPruned(),
              OnContextShrunk: onShrunk,
              OnToolCall: (name, args, index, count) => bridge.OnToolCall(name, args),
              OnToolResult: (name, summary, full, isError, rich) =>
                bridge.OnToolResult(name, summary, full, isError, rich),
              OnSystemMessage: bridge.OnSystemMessage,
              OnStreamRewind: bridge.OnStreamRewind,
              OnStreamRetrying: (attempt, delay, reason) =>
                bridge.OnNotice(TurnRetryPolicy.Describe(attempt, delay, reason)),
               OnModelDropped: (modelId, vendor, code, _) => bridge.OnModelDropped(modelId, vendor, code)),
          onNotice: bridge.OnNotice).ConfigureAwait(true);
    }
    catch (OperationCanceledException)
    {
      return Result.Failure<string>(new DomainError("TurnCancelled", "the turn was stopped."));
    }
  }

  /// <summary>Sends one turn to this conversation's host process (spec D6) and maps its
  ///     events onto the SAME bridge the in-process path feeds, so the rendered surface is
  ///     identical while no agent work runs here.
  ///     <para>Every event is routed through the bridge rather than applied inline: the
  ///     bridge is what keeps transcript mutation on the sink's thread (the UI thread in
  ///     production) and what makes <c>DrainUntilIdleAsync</c> mean 'every event was
  ///     applied'. Applying on the wire's pump thread would violate the transcript's
  ///     UI-thread-only contract.</para>
  ///     <para>A host that settles with an <c>Error [&lt;code&gt;]: ...</c> payload is a
  ///     SUCCESSFUL transport turn carrying a failed turn outcome — the payload is the
  ///     answer the user must see. A failed Result is a transport-level fault and keeps its
  ///     own typed code.</para></summary>
  private async Task<Result<string>> SendTurnToHostAsync(IRootTurnChannel channel, TurnFacts facts,
      StreamBridge bridge, Action onStreamed, CancellationToken ct)
  {
    // A FRESH turn id and generation per turn: the wire runtime keys its settle matching on
    // both, so a reused id would let a timed-out predecessor's settle complete this turn
    // with the wrong payload.
    string turnId = Guid.NewGuid().ToString("N");
    _liveTurnId = turnId;
    RootTurnRequest request = new(turnId, facts.Input, [])
    {
      Images = ToWireImages(facts.ImageParts),
      // The app's own pre-turn conversation mutations ride the request: the host is a
      // different process with its own conversation, so anything injected only here would
      // never reach the model.
      PreTurn = [.. facts.PreTurn],
      // The session's quoted-path grants ride every turn: the grant is made where the message
      // is parsed (here) and honoured where the tools resolve paths (the host), so a grant
      // that stayed in this process would leave the host refusing the quoted file.
      GrantedPaths = _grants is null ? [] : [.. _grants.Snapshot().Select(directory => directory.Root)],
      // The model picker lives HERE and the agent lives in the host: a choice that did not
      // travel never reached the serving model (2026-10-22 - every host turn served the
      // fallback while the status bar showed the user's pick). The carrier is opaque JSON;
      // the host decodes it onto its own preferences before resolving.
      //
      // THE SURVIVING LIST TRAVELS, NEVER THE STORED ONE: a model a turn dropped is left out
      // of the request while the preference the user picked keeps it. The carrier is built on
      // a COPY, so the session's own preferences are never rewritten by a drop.
      ModelPreferences = TurnModelPreferences(),
      // The app's live plan-mode flag travels with the turn so a resumed session stays
      // read-only in the host and an approval turn leaves plan mode before it runs.
      PlanMode = _planMode?.Enabled,
      // The identity of the user message this turn delivers, so a resend after a host loss
      // leaves exactly one copy in the host's conversation and in its store.
      UserMessageId = facts.UserMessageId,
    };
    try
    {
      return await channel
          .SendRootTurnAsync(request, evt => ApplyRootTurnEvent(evt, bridge, onStreamed), ct)
          .ConfigureAwait(true);
    }
    finally
    {
      _liveTurnId = null;
    }
  }

  /// <summary>Maps one host event onto the stream bridge. The wire kinds are the
  ///     session surface's own vocabulary (delta/reasoning/notice/tool/settled, plus
  ///     context for the status bar's accounting), so this is a translation, never a
  ///     second rendering path.
  ///     <para>An unreadable <c>tool</c> payload becomes a notice instead of vanishing: a
  ///     dropped tool event would hide a whole step of the turn.</para>
  ///     <para><c>progress</c> is the host's LIVENESS HEARTBEAT (2026-10-22) and renders
  ///     nothing: it exists so the app can tell "the host is busy" from "the host stopped
  ///     answering" instead of failing a healthy long turn. The turn's own tool card is
  ///     already on screen, so a heartbeat line in the transcript would be noise.</para></summary>
  private void ApplyRootTurnEvent(RootTurnEvent evt, StreamBridge bridge, Action onStreamed)
  {
    ArgumentNullException.ThrowIfNull(evt);
    if (ApplyStreamingEvent(evt, bridge, onStreamed))
    {
      return;
    }

    if (!ApplyHostFactEvent(evt.Kind, evt.Payload, bridge))
    {
      // The settle's payload is the turn's answer (or its typed failure line); the outcome is
      // read from the channel's Result, so nothing is applied here beyond the phase change.
      // TurnPhase has no Idle member - Ready IS the idle phase, and the turn's finally block
      // sets it too, so this is idempotent. Any other kind is one this build does not know,
      // which is the forward-compatibility rule the transports already follow.
      Status.Phase = TurnPhase.Ready;
      RefreshPlanMode();
    }
  }

  /// <summary>Applies one event that renders in the transcript, returning true when the event
  ///     was one of the streaming kinds.</summary>
  private bool ApplyStreamingEvent(RootTurnEvent evt, StreamBridge bridge, Action onStreamed)
  {
    switch (evt.Kind)
    {
      case "delta":
        onStreamed();
        bridge.OnContentDelta(evt.Payload);
        return true;
      case "reasoning":
        // The model's streaming thoughts (issue #245): the same ReasoningEntry the
        // in-process path renders. The host forwards them as their own wire kind.
        bridge.OnReasoningDelta(evt.Payload);
        return true;
      case "rewind":
        // The failed attempt's text is withdrawn before the retry notice renders, so the
        // retry line lands above nothing stale. An older host never sends this kind, so its
        // absence keeps today's behaviour.
        bridge.OnStreamRewind();
        return true;
      case "notice":
        bridge.OnNotice(evt.Payload);
        return true;
      case "tool":
        ApplyRootTurnToolEvent(evt.Payload, bridge);
        return true;
      case "session-request":
        ApplySessionRequest(evt.Payload);
        return true;
      default:
        return false;
    }
  }

  /// <summary>Applies one fact a host turn reports beside its text: the context snapshot, the
  ///     recorded spend, one model the walk dropped, the liveness heartbeat, or the host
  ///     session's plan-mode flag. Returns true when the kind is one of those facts.
  ///     <para>THEY SHARE ONE ENTRY POINT because they are all facts the status bar and the
  ///     surviving list consume, and none of them renders a transcript line of its own. The
  ///     heartbeat renders nothing at all: it exists so the app can tell a busy host from a
  ///     silent one.</para></summary>
  private bool ApplyHostFactEvent(string kind, string payload, StreamBridge bridge)
  {
    switch (kind)
    {
      case "context":
        ApplyContextEvent(payload);
        return true;
      case "usage":
        ApplyUsageEvent(payload);
        return true;
      case "model-dropped":
        ApplyModelDropEvent(payload, bridge);
        return true;
      case "plan-mode":
        ApplyPlanModeEvent(payload);
        return true;
      case "progress":
        return true;
      default:
        return false;
    }
  }

  /// <summary>Applies one `plan-mode` event: the host's session flag is authoritative for a
  ///     host-run turn, so the app copies it and refreshes the status bar and exit control.</summary>
  private void ApplyPlanModeEvent(string payload)
  {
    if (RootTurnPlanModePayload.Parse(payload) is not { } state)
    {
      return;
    }

    if (_planMode is { } planMode)
    {
      planMode.Load(state.Enabled);
    }

    RefreshPlanMode();
  }

  /// <summary>Applies one `context` event (issue #255): the accountant lives in the HOST,
  ///     so this event is the only way the status bar's CTX line advances for a host-run
  ///     turn. SetContext is already thread-safe (it raises through the dispatcher), so no
  ///     marshal is needed here. An unreadable payload is dropped rather than rendered: the
  ///     CTX line is a status readout, and a notice per provider response would flood the
  ///     transcript.</summary>
  private void ApplyContextEvent(string payload)
  {
    if (RootTurnContextPayload.Parse(payload) is { } context)
    {
      Status.SetContext(context.ToSnapshot());
    }
  }
  /// <summary>Applies one `usage` event (issue #24): the ledger row is written in the HOST
  ///     process, so this event is the only way the status bar's session cost advances
  ///     during a host-run turn. An unreadable payload is dropped rather than rendered —
  ///     the cost line is a readout, and a notice per provider call would flood the
  ///     transcript.</summary>
  /// <summary>Applies one `model-dropped` event: the walk in the host removed a model, so this
  ///     session records the same drop and states it in the transcript.
  ///     <para>AN UNREADABLE PAYLOAD IS DROPPED RATHER THAN GUESSED AT: the drop is already
  ///     recorded in the host's transcript line, and inventing a model id here would remove the
  ///     wrong one.</para></summary>
  private static void ApplyModelDropEvent(string payload, StreamBridge bridge)
  {
    if (RootTurnModelDropPayload.Parse(payload) is { } drop)
    {
      bridge.OnModelDropped(drop.ModelId!, drop.Vendor, drop.Code ?? string.Empty);
    }
  }

  private void ApplyUsageEvent(string payload)
  {
    if (RootTurnUsagePayload.Parse(payload) is { } usage)
    {
      Status.AddUsage(usage.ToRow());
    }
  }
  /// <summary>True when a settled payload is the host's typed failure line
  ///     (<c>Error [&lt;code&gt;]: &lt;message&gt;</c>) rather than an answer. The wire carries the
  ///     outcome in the payload, so this is the only way to tell a failed turn from a
  ///     successful one that happened to start with the word 'Error'.</summary>
  private static bool IsErrorSettle(string payload)
      => payload.StartsWith("Error [", StringComparison.Ordinal)
          && payload.Contains("]: ", StringComparison.Ordinal);

  /// <summary>The code a settled failure line carries, or null when the payload is not one. The
  ///     line's shape is <c>Error [&lt;code&gt;]: &lt;message&gt;</c>, so the code is what sits
  ///     between the opening bracket and the delimiter.</summary>
  private static string? ErrorCodeOf(string payload)
  {
    const string Prefix = "Error [";
    const string Delimiter = "]: ";
    if (!payload.StartsWith(Prefix, StringComparison.Ordinal))
    {
      return null;
    }

    int end = payload.IndexOf(Delimiter, Prefix.Length, StringComparison.Ordinal);
    return end <= Prefix.Length ? null : payload[Prefix.Length..end];
  }

  /// <summary>Converts the turn's attached image parts to their wire form, or an empty list
  ///     when the turn carries none.</summary>
  private static List<RootTurnImage> ToWireImages(IReadOnlyList<MessagePart>? imageParts)
  {
    if (imageParts is null || imageParts.Count == 0)
    {
      return [];
    }

    List<RootTurnImage> images = [];
    foreach (MessagePart part in imageParts)
    {
      // Only image parts are stageable through PendingImages; anything else would be a
      // caller fault, and dropping it silently is exactly the bug this carrier fixes.
      if (part is MessagePart.ImagePart image)
      {
        images.Add(new RootTurnImage(image.MediaType, image.Base64Data));
      }
    }

    return images;
  }

  /// <summary>Renders one host tool event as the same call/result cards the in-process
  ///     path renders.</summary>
  private static void ApplyRootTurnToolEvent(string payload, StreamBridge bridge)
  {
    if (RootTurnToolPayload.Parse(payload) is not { } tool)
    {
      bridge.OnNotice($"[host] unreadable tool event: {payload}");
      return;
    }

    if (tool.IsResult)
    {
      // The full content rides the JSON payload (issue #245): the legacy shape passed the
      // SUMMARY as the full content, so every card body read "ok". A legacy payload that
      // carried no content falls back to the summary (the old rendering), never empty.
      // The rich title travels as a ToolResult (the bridge's own carrier shape).
      // The result's images ride the payload (issue #230): every conversation runs in a
      // host process, so an image that did not travel could never be rendered. They
      // reach the same ToolResult.Images surface computer screenshots use.
      IReadOnlyList<ToolResultImage>? images = tool.Images is { Count: > 0 } wire
          ? [.. wire.Select(image => new ToolResultImage(image.MediaType, image.Base64Data))]
          : null;
      bridge.OnToolResult(tool.Name, tool.Summary, tool.Content ?? tool.Summary, tool.IsError,
          new ToolResult(tool.Content ?? tool.Summary, tool.IsError, tool.Title, images));
      return;
    }

    bridge.OnToolCall(tool.Name, tool.Arguments);
  }

  /// <summary>Handles one host session-request event (issue #234): a chain launch
  ///     or a model's own launch asked the app to start a NEW session in this
  ///     tab's workspace. The event arrives on the wire pump thread, so the PARSE
  ///     happens here (pure) and everything that touches the transcript or the
  ///     handler marshals onto the UI thread through <see cref="AgentSessionViewModelOptions.UiMarshal"/>.
  ///     An unreadable payload surfaces a notice instead of vanishing — a dropped
  ///     request would hide a whole launch (the unreadable-tool-event precedent).
  ///     A faulting handler surfaces a SessionRequestFault notice: the handler is
  ///     the shell's own seam, and its fault must never crash the pump or the VM.</summary>
  private void ApplySessionRequest(string payload)
  {
    SessionRequestPayload? request;
    try
    {
      request = JsonSerializer.Deserialize<SessionRequestPayload>(payload);
    }
    catch (JsonException)
    {
      request = null;
    }

    if (request is null)
    {
      _uiMarshal(() => Transcript.AddNotice($"[host] unreadable session-request: {payload}"));
      return;
    }

    if (_sessionRequestHandler is null)
    {
      _uiMarshal(() => Transcript.AddNotice("Error [SessionRequestRefused]: this session cannot start a new one (no shell seam wired)."));
      return;
    }

    Func<SessionRequestPayload, Task> handler = _sessionRequestHandler;
    _uiMarshal(() => _ = FireSessionRequestAsync(handler, request));
  }

  /// <summary>Awaits the session-request handler and surfaces its fault as a typed
  ///     notice. Fire-and-forget by design (CA1031 named decision): the request is
  ///     one-way over the wire — the host's request already returned — and
  ///     a handler fault must be visible, never an unobserved task exception.</summary>
  private async Task FireSessionRequestAsync(Func<SessionRequestPayload, Task> handler, SessionRequestPayload request)
  {
    try
    {
      await handler(request).ConfigureAwait(true);
    }
#pragma warning disable CA1031 // Named decision: a handler fault must surface as a notice, never crash the pump.
    catch (Exception ex)
    {
      Transcript.AddNotice($"Error [SessionRequestFault]: {ex.Message}");
    }
#pragma warning restore CA1031
  }

  /// <summary>The row status a finished turn leaves: a turn that produced an answer completed,
  ///     and one that did not failed. A turn the user stopped is an interruption, which is the
  ///     same fact a reader of the transcript sees.
  ///     </summary>
  /// <param name="result">The turn's result.</param>
  private static AgentStatus StatusOf(Result<string> result) =>
      result.IsSuccess ? AgentStatus.Completed : AgentStatus.Failed;

  /// <summary>Why a failed turn failed, or null when it succeeded. A stopped turn is an
  ///     interruption rather than a provider fault, so the two are never conflated.</summary>
  /// <param name="result">The turn's result.</param>
  private static AgentFailureReason? ReasonOf(Result<string> result)
  {
    if (result.IsSuccess)
    {
      return null;
    }

    // A STOPPED TURN IS AN INTERRUPTION, NOT A PROVIDER FAULT: the two are different facts and
    // the record states which one happened.
    bool stopped = string.Equals(result.Error.Code, "TurnCancelled", StringComparison.Ordinal);
    return stopped ? AgentFailureReason.Interrupted : AgentFailureReason.ProviderError;
  }

  /// <summary>Persists the finished turn. A compacted or shrunk turn replaces the whole
  ///     transcript (the append slice would double-count); otherwise the append starts at the
  ///     turn's own starting index, and the continuous sink — when this session has one —
  ///     skips whatever it already wrote.</summary>
  private Task PersistTurnAsync(int messageCountBefore, Result<string> result, bool replaced)
  {
    if (replaced)
    {
      return _lifecycle.ReplaceTranscriptAsync(_rootId, _conversation, ReportPersistenceError);
    }

    string assistantText = result.IsSuccess ? result.Value : string.Empty;
    return _lifecycle.AppendExchangeAsync(_rootId, _conversation, messageCountBefore,
        assistantText, ReportPersistenceError);
  }

  /// <summary>
  /// Interrupts the running turn and this session's own sub-agent subtree (FR-C6).
  /// Hard cancel: the domain repairs any half-finished tool batch so history stays
  /// valid, and surfaces the interruption as a TurnCancelled result. No-op with a
  /// notice when idle. Safe to call repeatedly; only the first call per turn has
  /// effect. The subtree interrupt is scoped to this session's root id — other
  /// sessions' children are never touched, even when they share the remote host.
  /// </summary>
  public void RequestStop()
  {
    CancellationTokenSource? cts = _turnCts;
    if (!IsBusy || cts is null)
    {
      Transcript.AddNotice("No active turn to stop.");
      return;
    }
    // Scoped teardown (FR-C6): interrupt THIS session's subtree only. A blanket
    // Interrupt() cancels every active run the runtime owns — in remote-host mode
    // that is every active child in the host, including other sessions' children.
    _childRuntime?.InterruptSubtree(_rootId);

    // Spec D6: the ROOT turn lives in the host, so the stop must reach it there. Cancelling
    // the local token alone only abandons this process's wait — the host would keep running
    // the turn and persist it.
    if (RootTurnChannel is { } channel && _liveTurnId is { Length: > 0 } turnId)
    {
      channel.InterruptRootTurn(turnId);
    }

    cts.Cancel();
  }

  /// <summary>Posts input as steering for the running turn and echoes it into the
  /// transcript ON ACCEPTANCE (issue #189): nothing renders unless the message was actually
  /// queued, so a refusal surfaces as a notice naming the reason and never claims to be
  /// queued - no user entry, no unread bump.
  ///     <para>WHERE IT GOES (issue #253): the running turn belongs to this conversation's
  ///     HOST process (spec D6), so a live host turn routes the message over the channel to
  ///     the ROOT container's inbox - the box the root loop drains. Posting to this
  ///     container's own inbox queued it in a process that runs no agent work: the model
  ///     never saw it.
  ///     The local inbox remains the path for a session with NO host channel (the
  ///     headless/test shape), which is the only case where this container runs the turn.</para>
  ///     <para>The model sees the message at the loop's next safe point: an iteration
  ///     boundary, or - for a turn that answers without tool calls - the mid-stream safe
  ///     point right after the answer lands in history (issue #253 B2).</para></summary>
  private void Steer(string input)
  {
    // The echo is PINNED until the loop's drain fact names it (issue #253 B3). The APP mints
    // the message identity and it travels with the message (the issue #92 handshake), so the
    // drain fact - which names exactly what it consumed - can release exactly this echo.
    Guid pendingId = Guid.NewGuid();
    if (RootTurnChannel is { } channel && _liveTurnId is { Length: > 0 } turnId)
    {
      channel.SteerRootTurn(turnId, input, pendingId);
      MessageCount++;
      Transcript.AddPendingUser(input, pendingId);
      return;
    }

    if (_inbox is null)
    {
      Transcript.AddNotice("Error [NoInbox]: This session cannot accept steering messages.");
      return;
    }

    Result<bool> posted = PostWithIdentity(input, pendingId);
    if (!posted.IsSuccess)
    {
      Transcript.AddNotice($"Error [{posted.Error.Code}]: your message was not queued - {posted.Error.Message}");
      return;
    }

    MessageCount++;
    Transcript.AddPendingUser(input, pendingId);
  }

  /// <summary>Posts to the local inbox carrying the identity the echo was pinned under.
  ///     An inbox that only exposes the minting <see cref="IAgentInbox.TryPost"/> cannot be
  ///     correlated, so the echo is released immediately - the pin is a display refinement
  ///     and must never outlive a message the loop has already taken.</summary>
  private Result<bool> PostWithIdentity(string input, Guid messageId)
  {
    if (_inbox is IAgentMailbox mailbox)
    {
      return mailbox.Deliver(PendingMessage.New(input, "human") with { Id = messageId });
    }

    Result<bool> posted = _inbox!.TryPost(input);
    if (posted.IsSuccess)
    {
      Transcript.MarkDrained(messageId);
    }

    return posted;
  }

  private void ApplyStreamEvent(UiStreamEvent evt)
  {
    switch (evt)
    {
      case UiStreamEvent.Delta d:
        Status.Phase = TurnPhase.Streaming;
        Transcript.AppendAssistantDelta(d.Text);
        break;
      case UiStreamEvent.Reasoning r:
        Transcript.AppendReasoning(r.Text);
        break;
      case UiStreamEvent.IterationEnd:
        Transcript.EndIteration();
        break;
      case UiStreamEvent.ToolCallEvent tc:
        Transcript.AddToolCall(tc.Name, tc.Arguments);
        break;
      case UiStreamEvent.ToolResultEvent tr:
        // I13: a decode failure degrades to no-image (a notice) - never aborts stream delivery.
        List<TranscriptImage>? decoded = null;
        if (tr.Images is { } images && images.Count > 0)
        {
          decoded = [];
          foreach (ToolResultImage img in images)
          {
            try
            {
              decoded.Add(new TranscriptImage(Convert.FromBase64String(img.Base64Data)));
            }
            // I13 residual: ANY decode failure degrades to no-image, never aborts delivery.
            catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException)
            {
              Transcript.AddNotice("[computer] screenshot image could not be decoded and was skipped.");
            }
          }
        }

        Transcript.AddToolResult(tr.Name, tr.Summary, tr.FullContent, tr.IsError, tr.Title, decoded);
        break;
      case UiStreamEvent.Rewind:
        Transcript.RewindStreamedText();
        break;
      case UiStreamEvent.SystemMessage sm:
        // Same thread contract as notices (see below): bridge-delivered, applied on
        // the sink's thread — the UI thread in production.
        Transcript.AddSystemMessage(sm.Text);
        break;
      case UiStreamEvent.Notice n:
        // Notices arrive through the bridge (turn thread) and apply here on the sink's
        // thread — the UI thread in production — so the transcript mutation honors the
        // UI-thread-only contract, exactly like every other turn-voice event.
        ApplyNotice(n.Text);
        break;
      case UiStreamEvent.ModelDropped d:
        // The walk's drop arrives the same way and for the same reason: the walk runs on the
        // turn's thread, and the surviving list and transcript are UI-owned.
        RecordWalkDrop(d.ModelId, d.Vendor, d.Code);
        break;
      default:
        break;
    }
  }

  /// <summary>Writes one turn-voice notice and, when it states a resolved model, moves the bar's
  ///     model and its vendor together so the two never describe different entries.</summary>
  /// <param name="text">The notice's text.</param>
  private void ApplyNotice(string text)
  {
    Transcript.AddNotice(text);
    if (TryExtractModelId(text) is not { } resolved)
    {
      return;
    }

    _statusModelUpdater?.Invoke(resolved);
  }

  /// <summary>Parses the resolved model id from a RootAgentResolver notice so the status
  ///     bar can track mid-session model changes. The ONLY live notice contract is the
  ///     resolver's preferred-pick line, "Model selected: &lt;id&gt;[ via &lt;provider&gt;]", and the
  ///     notice must START with that prefix. The old fallback contract ("... using
  ///     &lt;id&gt;.") died with the selection machinery; its loose "using " match parsed
  ///     arbitrary notice prose - tool errors, repeat-guard lines - as a model id and
  ///     clobbered the status bar's model name (issue #247). The ' via ' suffix is
  ///     dropped so the provider never leaks into the status bar's model cell.
  ///     Returns null when the notice carries no recognizable model id.</summary>
  private static string? TryExtractModelId(string notice)
  {
    const string selectedPrefix = "Model selected: ";
    if (!notice.StartsWith(selectedPrefix, StringComparison.Ordinal))
    {
      return null;
    }

    string selected = notice[selectedPrefix.Length..].Trim();
    const string viaSeparator = " via ";
    int via = selected.IndexOf(viaSeparator, StringComparison.Ordinal);
    return via >= 0 ? selected[..via].Trim() : selected;
  }

  /// <summary>Applies a stream event on the calling thread. Test seam; also usable when
  ///     the caller has already marshaled onto the UI thread.</summary>
  public Task ApplyUiStreamEventAsync(UiStreamEvent evt)
  {
    ApplyStreamEvent(evt);
    return Task.CompletedTask;
  }

  /// <summary>Production stream sink: marshals the event onto the UI thread before applying
  ///     it, keeping every <see cref="Transcript"/> mutation on the UI thread.</summary>
  public Task ApplyUiStreamEventOnUIThreadAsync(UiStreamEvent evt) =>
      Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => ApplyStreamEvent(evt)).GetTask();

  /// <summary>Appends an agent's newly persisted messages to this cell's transcript (issue
  ///     #329), marshalled onto the UI thread: the poll that produces them runs on a pool
  ///     thread, and transcript entries are bound by the view.
  ///     <para>The append is INCREMENTAL - the caller passes only what has landed since its
  ///     last read - so a growing transcript never re-renders what the reader is looking
  ///     at.</para>
  ///     <para>THE TASK COMPLETES WHEN THE ENTRIES ARE IN THE TRANSCRIPT, not when the post is
  ///     made: the caller advances its read cursor on this, and a cursor that ran ahead of the
  ///     append would drop the messages it had already counted.</para>
  ///     <para>A STEERED MESSAGE ARRIVES TWICE AND MUST RENDER ONCE (issue #330): the submit
  ///     echoes it locally the moment the host confirmed the deliver, and the agent loop
  ///     persists the same message when it drains it. The local echo is registered in
  ///     <c>_awaitingStoreCopy</c> under the identity it was rendered with; a persisted user
  ///     message matching one of those registrations RELEASES it instead of appending a second
  ///     copy.</para>
  ///     <para>MATCHED ANYWHERE IN THE QUEUE, NEVER ONLY AT THE HEAD (issue #330 review F2). A
  ///     steer the host accepted but the run never drained - it settled first, or an interrupt
  ///     landed before the safe point - leaves a registration with no store copy ever coming.
  ///     A head-only comparison wedges on that entry and every later message renders beside its
  ///     own echo for the rest of the session. Matching the whole queue means a lost
  ///     registration costs its own message nothing but a stale entry, which
  ///     <see cref="StaleEchoHorizon"/> bounds.</para></summary>
  /// <param name="messages">The messages to render, in store order.</param>
  public Task AppendPersistedMessagesAsync(IReadOnlyList<Message> messages)
  {
    ArgumentNullException.ThrowIfNull(messages);
    if (messages.Count == 0)
    {
      return Task.CompletedTask;
    }

    // Every read is a chance to retire registrations no store copy will ever release.
    DropStaleEchoes(DateTimeOffset.UtcNow);
    TaskCompletionSource applied = new(TaskCreationOptions.RunContinuationsAsynchronously);
    _uiMarshal(() =>
    {
      foreach (Message message in messages)
      {
        if (message.Role is Role.User && ReleaseLocalEcho(message.Content))
        {
          continue; // this message is already on screen as the steer's own echo
        }

        Transcript.AppendPersisted([message]);
      }

      _ = applied.TrySetResult();
    });
    return applied.Task;
  }

  /// <summary>Renders one locally typed message and registers it as awaiting its store copy, in
  ///     that order and as ONE act (issue #330).
  ///     <para>WHY ONE ACT: the registration and the entry are two halves of the same claim -
  ///     'this text is on screen and its persisted copy has not been read back yet' - and a
  ///     caller that did one without the other would either render a message twice or hold a
  ///     registration for an entry that does not exist.</para>
  ///     <para>IT RUNS BEFORE THE HOST IS ASKED, so a store copy that lands first still finds
  ///     its registration (issue #330 review F2). A refused host call retracts it through
  ///     <see cref="RetractLocalEcho"/>.</para></summary>
  /// <param name="input">The submitted text.</param>
  /// <param name="pendingId">The identity the echo is rendered under.</param>
  private void EchoLocalMessage(string input, Guid pendingId)
  {
    NoteLocalEcho(input, pendingId);
    MessageCount++;
    Transcript.AddPendingUser(input, pendingId);
  }

  /// <summary>Withdraws an echo whose host call was refused (issue #330): the entry and its
  ///     registration both go, because the message was never queued anywhere. The caller renders
  ///     the typed notice in their place.</summary>
  /// <param name="pendingId">The identity the echo was rendered under.</param>
  private void RetractLocalEcho(Guid pendingId)
  {
    ForgetLocalEcho(pendingId);
    if (Transcript.RemovePendingUser(pendingId))
    {
      MessageCount = Math.Max(0, MessageCount - 1);
    }
  }

  /// <summary>Drops one registration without touching the transcript (issue #330): used when the
  ///     echo it named is being withdrawn, so no later store copy can release an entry that is
  ///     gone.</summary>
  /// <param name="pendingId">The identity to forget.</param>
  private void ForgetLocalEcho(Guid pendingId)
  {
    lock (_echoGate)
    {
      if (!_awaitingStoreCopy.Any(pending => pending.PendingId == pendingId))
      {
        return;
      }

      List<PendingEcho> kept = [.. _awaitingStoreCopy.Where(pending => pending.PendingId != pendingId)];
      _awaitingStoreCopy.Clear();
      foreach (PendingEcho pending in kept)
      {
        _awaitingStoreCopy.Enqueue(pending);
      }
    }
  }

  /// <summary>Registers a locally rendered message whose store copy is still to arrive (issue
  ///     #330): the resumed run persists this text as its prompt, and a drained steer is
  ///     persisted by the agent loop, so both land in the store as a user message the poll will
  ///     read back.
  ///     <para>THE IDENTITY IS THE PIN: the same value the echo was rendered under, so the
  ///     release can find THAT entry rather than the first one whose text happens to match.
  ///     </para></summary>
  /// <param name="text">The text the local echo shows.</param>
  /// <param name="pendingId">The identity the echo was rendered under.</param>
  private void NoteLocalEcho(string text, Guid pendingId)
  {
    ArgumentNullException.ThrowIfNull(text);
    lock (_echoGate)
    {
      _awaitingStoreCopy.Enqueue(new PendingEcho(text, pendingId, DateTimeOffset.UtcNow));
    }
  }

  /// <summary>Releases the local echo whose store copy just arrived (issue #330), so the
  ///     message renders once.
  ///     <para>WHICH REGISTRATION IS CHOSEN (issue #330 review F2). Two messages can carry the
  ///     same text, so the text alone does not name the entry this copy belongs to. The choice
  ///     is made in three steps, strongest evidence first:</para>
  ///     <list type="number">
  ///     <item>A registration whose echo is ALREADY released by the loop's own drain fact is
  ///     this copy's registration: the loop consumed that message and persisted it, so the copy
  ///     cannot belong to an older message the loop never drained.</item>
  ///     <item>Otherwise the OLDEST registration still pinned: with nothing drained yet, the
  ///     copies arrive in submission order, so the first copy is the first message's.</item>
  ///     </list>
  ///     <para>WHY NOT THE OLDEST TEXT MATCH ALONE, which is what this replaced: a lost steer -
  ///     accepted by the host, never drained because the run settled first - keeps its
  ///     registration forever. Choosing it made the lost message's registration absorb the
  ///     release, so the LIVE message stayed pinned for the rest of the session. Step one
  ///     prefers the drained registration and leaves the lost one where
  ///     <see cref="StaleEchoHorizon"/> can retire it.</para>
  ///     <para>REBUILDS THE QUEUE rather than peeking: the entry being released is not
  ///     necessarily at the head. <see cref="StaleEchoHorizon"/> is what stops undrained
  ///     registrations from accumulating.</para></summary>
  /// <param name="text">The persisted user message's text.</param>
  /// <returns>True when a local echo was released and the caller must not append.</returns>
  private bool ReleaseLocalEcho(string text)
  {
    ArgumentNullException.ThrowIfNull(text);
    PendingEcho? released = null;
    lock (_echoGate)
    {
      if (_awaitingStoreCopy.Count == 0)
      {
        return false;
      }

      List<PendingEcho> matches = [.. _awaitingStoreCopy.Where(
          pending => string.Equals(pending.Text, text, StringComparison.Ordinal))];
      if (matches.Count == 0)
      {
        return false;
      }

      // The transcript's own pending state is the only honest evidence that the loop consumed a
      // message: a registration is a claim the app made, while a released echo is a fact the loop
      // reported.
      released = matches.FirstOrDefault(pending => !Transcript.IsPending(pending.PendingId))
          ?? matches[0];

      List<PendingEcho> kept = [];
      bool dropped = false;
      foreach (PendingEcho pending in _awaitingStoreCopy)
      {
        if (!dropped && ReferenceEquals(pending, released))
        {
          dropped = true;
          continue;
        }

        kept.Add(pending);
      }

      _awaitingStoreCopy.Clear();
      foreach (PendingEcho pending in kept)
      {
        _awaitingStoreCopy.Enqueue(pending);
      }
    }

    Transcript.MarkDrained(released.PendingId);
    return true;
  }

  /// <summary>Drops the registrations older than <see cref="StaleEchoHorizon"/> (issue #330):
  ///     a steer the host accepted but the run never drained leaves a registration no store
  ///     copy will ever release, and an unbounded queue of them is a leak on a long session.
  ///     <para>AGE, NOT COUNT: a count would drop registrations a slow agent still owes a copy
  ///     for, and the cost of keeping one too long is a single entry that renders once instead
  ///     of twice - while the cost of dropping one too early is a message rendered twice. The
  ///     horizon is far longer than any safe point, so an owed copy always wins.</para>
  ///     <para>Dropping a registration does NOT retract its echo: the user typed it, the host
  ///     accepted it, and it belongs on screen. It only stops that echo being released, which
  ///     costs a duplicate only if the store later produces a copy - the case the horizon is
  ///     long enough to make implausible.</para></summary>
  /// <param name="now">The instant the read ran, so the horizon is measured against it.</param>
  private void DropStaleEchoes(DateTimeOffset now)
  {
    lock (_echoGate)
    {
      if (_awaitingStoreCopy.Count == 0)
      {
        return;
      }

      List<PendingEcho> kept = [.. _awaitingStoreCopy.Where(pending => now - pending.NotedAt < StaleEchoHorizon)];
      if (kept.Count == _awaitingStoreCopy.Count)
      {
        return;
      }

      _awaitingStoreCopy.Clear();
      foreach (PendingEcho pending in kept)
      {
        _awaitingStoreCopy.Enqueue(pending);
      }
    }
  }

  /// <summary>How long a local echo may wait for its store copy before the registration is
  ///     abandoned (issue #330). Longer than any agent's safe point, so an owed copy is never
  ///     dropped early.</summary>
  private static readonly TimeSpan StaleEchoHorizon = TimeSpan.FromMinutes(10);

  /// <summary>One locally rendered message whose store copy has not been read back yet (issue
  ///     #330): the text the copy is matched on, the identity the echo was rendered under, and
  ///     when it was registered, so a copy that never comes cannot accumulate.</summary>
  /// <param name="Text">The text the store copy is matched against.</param>
  /// <param name="PendingId">The identity the transcript entry was rendered under.</param>
  /// <param name="NotedAt">When the echo was registered.</param>
  private sealed record PendingEcho(string Text, Guid PendingId, DateTimeOffset NotedAt);

  /// <summary>Guards <see cref="_awaitingStoreCopy"/>, which the submit path writes on the UI
  ///     thread and the store read releases on its own.</summary>
  private readonly Lock _echoGate = new();

  /// <summary>Echoes this cell rendered locally whose store copy has not been read back yet
  ///     (issue #330), in submission order.</summary>
  private readonly Queue<PendingEcho> _awaitingStoreCopy = new();

  private void ReportPersistenceError(string message) => Transcript.AddNotice(message);

  /// <summary>States a fault in the session's own ROW, which is bookkeeping rather than turn
  ///     content. It goes to stderr, never to the transcript: a row that could not be written is
  ///     a fact about the store, and putting it in the chat would displace the answer the user
  ///     just received with a line about a write they did not ask for.</summary>
  /// <param name="message">The fault, already formatted.</param>
  private static void ReportRowFault(string message) =>
      Console.Error.WriteLine("[session] " + message);

  /// <summary>Out-of-band supervisory notice (host health, orphan repair) posted by the
  ///     session container. Caller must be on the UI thread — the shell marshals before
  ///     invoking — because transcript mutation is UI-thread-only.</summary>
  public void AddSystemNotice(string message) => Transcript.AddNotice(message);

  /// <summary>Runs <paramref name="action"/> on the UI thread through this view-model's own
  ///     marshal (issue #331): a card that read the store off-thread mutates its bound state
  ///     through here, so the surface uses the same seam the shell and every append already do
  ///     rather than a second, separately-configured dispatcher post.
  ///     <para>The transcript is UI-thread-only, so a cell that wants to append a notice from a
  ///     stream thread has no other door.</para></summary>
  /// <param name="action">The mutation to run on the UI thread.</param>
  public void MarshalToUi(Action action)
  {
    ArgumentNullException.ThrowIfNull(action);
    _uiMarshal(action);
  }
}
