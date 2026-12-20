using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>The workbench's Workflows view: the workspace's workflow definitions, the selected
///     one's runs, the selected run's graph, and the script the graph is a rendering of.
///     <para>THE SCRIPT IS THE ARTIFACT AND THE GRAPH IS A READ-ONLY RENDERING OF IT (D5). A
///     script declares no node list - its steps are whatever its calls produce - so the graph
///     draws nothing until a run records its journal, and the run's steps are then what it
///     shows. A workflow that has never run therefore has no graph, and the pane says so rather
///     than drawing an empty canvas that reads as a broken script.</para>
///     <para>EVENT-DRIVEN, WITH THE OTHER RAIL VIEWS' SHAPE. The primary source is
///     <see cref="WorkflowChangedEvent"/> on the session's agent event stream, which the host
///     forwards over the wire - so a node that settles in a host process reaches this view with
///     no polling. <see cref="IChangeSignal"/> (SQLite's data_version) is the BACKSTOP for a
///     write that published no fact, never the primary mechanism.</para>
///     <para>READ-ONLY (D5). There is no command here that changes a workflow, a run or a step:
///     editing happens in the script file, through the workflow tool. The view has no writer to
///     offer and a test asserts it.</para>
///     <para>A CORRUPT ROW RENDERS AS ITS OWN LINE and never blanks the list: one unreadable
///     definition is not 'no workflows', and a view that showed an empty pane would hide the
///     row that needs fixing.</para></summary>
internal sealed partial class WorkflowsViewViewModel(
    IWorkflowStore? store,
    IChangeSignal? signal,
    Action<Action> marshal,
    TimeSpan? pollInterval = null,
    IAgentEvents? events = null,
    WorkflowScriptLocator? scripts = null,
    IWorkflowRunLiveness? liveness = null) : ObservableObject, IDisposable
{
  private readonly IWorkflowStore? _store = store;
  private readonly WorkflowScriptLocator? _scripts = scripts;
  private readonly IAgentEvents? _events = events;
  private readonly IChangeSignal? _signal = signal;
  private readonly IWorkflowRunLiveness? _liveness = liveness;
  private readonly Action<Action> _marshal = marshal ?? throw new ArgumentNullException(nameof(marshal));
  private readonly TimeSpan _pollInterval = pollInterval ?? TimeSpan.FromSeconds(1);
  private readonly CancellationTokenSource _cts = new();
  private IDisposable? _eventsSubscription;
  private long _lastVersion = long.MinValue;
  private bool _refreshInFlight;
  private bool _refreshAgain;
  private bool _started;
  private bool _disposed;
  private List<WorkflowCardViewModel> _cards = [];
  private List<WorkflowRunRowViewModel> _runs = [];
  private int? _logRunId;

  /// <summary>A view with no seams: renders its unavailable state. The default a rail gets from
  ///     a container that wired no workflow machinery (a headless stub), so the rail stays a
  ///     working pane rather than a blank one.
  ///     <para>A METHOD, NOT A SHARED INSTANCE: the view is disposed with the rail that owns it,
  ///     so one shared instance would be killed by the first tab that closed.</para></summary>
  public static WorkflowsViewViewModel CreateUnavailable() =>
      new(store: null, signal: null, marshal: static render => render());

  /// <summary>The workspace's workflows, most recently edited first.</summary>
  public ObservableCollection<WorkflowCardViewModel> Workflows { get; } = [];

  /// <summary>The selected workflow's runs, newest first. Empty until one is selected, which is
  ///     what the 'select a workflow' hint renders against.</summary>
  public ObservableCollection<WorkflowRunRowViewModel> Runs { get; } = [];

  /// <summary>The scripts the configured directories hold: what a reader consults to find a
  ///     workflow it has never started.
  ///     <para>THE FILES COME FIRST, THE DEFINITIONS SECOND. A script is the artifact and a
  ///     definition is the record of its runs, so a reader looking for work to start reads the
  ///     files; the definitions below are what a run is addressed by.</para>
  ///     <para>MOST RECENTLY RUN FIRST, with a script that has never run after the ones that
  ///     have, in name order.</para></summary>
  public ObservableCollection<WorkflowScriptRowViewModel> Scripts { get; } = [];

  /// <summary>The selected run's log: what the run reported as it advanced, newest first.
  ///     <para>IT IS READ FROM THE STORE, NOT ACCUMULATED FROM EVENTS. A line published while
  ///     this tab was not the selected one - or while the app was closed - is still part of what
  ///     the run said, and a view that only appended what it happened to hear would show a
  ///     partial log that reads like the whole one.</para></summary>
  public ObservableCollection<WorkflowLogRowViewModel> Log { get; } = [];

  /// <summary>True when the selected run has written no line yet, which is a fact about the run
  ///     rather than a failure to read it.</summary>
  [ObservableProperty]
  public partial bool HasNoLog { get; private set; } = true;

  /// <summary>The selected run's graph. Replaced whole on every render rather than mutated, so a
  ///     step that moved cannot leave a stale box behind.</summary>
  [ObservableProperty]
  public partial WorkflowGraphViewModel Graph { get; private set; } =
      WorkflowGraphViewModel.Empty("select a workflow to see its graph.");

  /// <summary>The header's right-hand status: 'live \u00B7 N workflow(s)', or the load failure.
  ///     A view that cannot read must SAY so rather than look empty.</summary>
  [ObservableProperty]
  public partial string StatusLine { get; private set; } = "live";

  /// <summary>True when the workspace holds no workflows and no scripts, and there is no failure
  ///     to report.</summary>
  [ObservableProperty]
  public partial bool IsEmpty { get; private set; } = true;

  /// <summary>The script catalog's diagnostics: collisions, unreadable directories and unreadable
  ///     files. Rendered beneath the list so a shadowed copy is named rather than dropped.
  ///     </summary>
  [ObservableProperty]
  public partial string? ScriptDiagnostics { get; private set; }

  /// <summary>True when the configured directories hold at least one script.</summary>
  public bool HasScripts => Scripts.Count > 0;

  /// <summary>Non-null when the last refresh failed; renders instead of the empty state. A
  ///     storage failure is not 'no workflows' - the two must never look the same.</summary>
  [ObservableProperty]
  public partial string? LoadError { get; private set; }

  /// <summary>True when any workflow row could not be read. The corrupt cards are in
  ///     <see cref="Workflows"/>; this flag only drives a header warning.</summary>
  [ObservableProperty]
  public partial bool HasCorruptRows { get; private set; }

  /// <summary>The selected workflow's id, or null when none is open.</summary>
  [ObservableProperty]
  public partial int? SelectedWorkflowId { get; private set; }

  /// <summary>The selected run's id, or null when the workflow has no run selected.</summary>
  [ObservableProperty]
  public partial int? SelectedRunId { get; private set; }

  /// <summary>The selected workflow's heading: its id and name, or null when none is open.
  ///     </summary>
  [ObservableProperty]
  public partial string? SelectedTitle { get; private set; }

  /// <summary>The selected workflow's script, verbatim, or null when none is open.
  ///     <para>VERBATIM, NEVER RE-RENDERED (D5). The graph is a rendering of this text, so a
  ///     view that reformatted it would be showing a second document.</para></summary>
  [ObservableProperty]
  public partial string? Script { get; private set; }

  /// <summary>True once a workflow is open, so the detail panes replace the 'select one' hint.
  ///     </summary>
  public bool HasSelection => SelectedWorkflowId is not null;

  /// <summary>True when the selected workflow has no run at all, which is a fact about the
  ///     workflow rather than a failure to read it.</summary>
  public bool HasNoRuns => HasSelection && Runs.Count == 0;

  /// <summary>The sentence the pane shows when the selected run can still advance and nothing is
  ///     advancing it, or null when there is nothing to say.
  ///     <para>NOTHING CONTINUES A RUN ON ITS OWN. A run left behind by a closed app, a failed run
  ///     and a paused run all wait for a resume, and a reader who saw only the status would wait
  ///     for work that is never coming.</para></summary>
  public string? StalledRun
  {
    get
    {
      WorkflowRunRowViewModel? run = Runs.FirstOrDefault(row => row.RunId == SelectedRunId);
      return run is { Status: WorkflowRunStatus.Pending or WorkflowRunStatus.Running } && !run.IsLive
          ? string.Create(CultureInfo.InvariantCulture,
              $"run #{run.RunId} is not advancing: nothing in this app is driving it. "
              + $"Resume it with workflow.resume-run {run.RunId}.")
          : null;
    }
  }

  /// <summary>Starts the realtime sources. Idempotent: a second call is a no-op.
  ///     <para>Called when the view is SELECTED (the other rail views' rule), so a view nobody
  ///     is looking at costs nothing.</para></summary>
  public void Start()
  {
    if (_disposed || _started)
    {
      return;
    }

    _started = true;
    _eventsSubscription = _events?.Subscribe(new WorkflowChangeSubscriber(
        () => _ = RefreshAsync(CancellationToken.None)));
    if (_signal is not null)
    {
      _lastVersion = _signal.Read();
      _ = PollAsync(_cts.Token);
    }
  }

  /// <summary>Re-reads the workflows and re-renders, keeping the open workflow and run open.
  ///     Concurrent calls collapse, and a change landing mid-refresh is remembered rather than
  ///     dropped - the in-flight read may already have passed the write.</summary>
  /// <param name="ct">Cancellation.</param>
  public async Task RefreshAsync(CancellationToken ct)
  {
    if (_disposed)
    {
      return;
    }

    if (_refreshInFlight)
    {
      _refreshAgain = true;
      return;
    }

    _refreshInFlight = true;
    try
    {
      do
      {
        _refreshAgain = false;
        await LoadAsync(ct).ConfigureAwait(false);
      }
      while (_refreshAgain && !_disposed);
    }
    finally
    {
      _refreshInFlight = false;
    }
  }

  /// <summary>Opens one workflow: its runs, its script and its graph.
  ///     <para>THE SELECTION SURVIVES BY ID, not by object identity: the cards are replaced on
  ///     every read, so a selection held only on the old card would close the detail pane the
  ///     moment anything changed.</para></summary>
  /// <param name="workflowId">The definition to open.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task SelectAsync(int workflowId, CancellationToken ct)
  {
    if (_disposed || _store is null)
    {
      return;
    }

    Result<WorkflowDefinition> loaded = await _store.GetAsync(workflowId, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      Apply(() =>
      {
        LoadError = $"workflow #{workflowId} unavailable: {loaded.Error.Message}";
        StatusLine = "error";
      });
      return;
    }

    Result<IReadOnlyList<WorkflowRun>> runs =
        await _store.ListRunsAsync(workflowId, ct).ConfigureAwait(false);
    IReadOnlyList<WorkflowRun> listed = runs.IsSuccess ? runs.Value : [];
    string? failure = runs.IsSuccess ? null : runs.Error.Message;
    Apply(() => RenderSelection(loaded.Value, listed, failure));

    // THE LOG IS RE-READ AFTER EVERY REFRESH, which is what makes the tab live: a fact the
    // run published wakes this view, and the lines that fact produced are already stored.
    if (SelectedRunId is { } open)
    {
      await RefreshLogAsync(open, ct).ConfigureAwait(false);
    }
  }

  /// <summary>Re-reads one run's log and renders it, keeping what is already shown.</summary>
  /// <param name="runId">The run whose log to read.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task RefreshLogAsync(int runId, CancellationToken ct)
  {
    if (_store is null)
    {
      return;
    }

    Result<IReadOnlyList<WorkflowRunLogEntry>> log =
        await _store.ReadRunLogAsync(runId, ct).ConfigureAwait(false);
    if (!log.IsSuccess)
    {
      return;
    }

    IReadOnlyList<WorkflowRunLogEntry> lines = log.Value;
    Apply(() => RenderLog(runId, lines));
  }

  /// <summary>Opens one run of the selected workflow: its graph is what the view draws.
  ///     </summary>
  /// <param name="runId">The run to draw.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task SelectRunAsync(int runId, CancellationToken ct)
  {
    if (_disposed || _store is null)
    {
      return;
    }

    Result<WorkflowRun> loaded = await _store.GetRunAsync(runId, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      Apply(() =>
      {
        LoadError = $"run #{runId} unavailable: {loaded.Error.Message}";
        StatusLine = "error";
      });
      return;
    }

    WorkflowRun run = loaded.Value;
    Result<WorkflowDefinition> definition = await _store.GetAsync(run.WorkflowId, ct).ConfigureAwait(false);
    Result<IReadOnlyList<WorkflowRunLogEntry>> log =
        await _store.ReadRunLogAsync(runId, ct).ConfigureAwait(false);
    IReadOnlyList<WorkflowRunLogEntry> lines = log.IsSuccess ? log.Value : [];
    Apply(() =>
    {
      SelectedRunId = run.Id;
      RenderRuns();
      Graph = WorkflowGraphViewModel.For(run.Journal, WaitingOn(run));
      Script = definition.IsSuccess ? definition.Value.Script : Script;
      RenderLog(run.Id, lines);
      OnPropertyChanged(nameof(StalledRun));
    });
  }

  /// <summary>Re-reads everything and re-renders, keeping the open workflow and run open.
  ///     </summary>
  private async Task LoadAsync(CancellationToken ct)
  {
    if (_store is null)
    {
      return;
    }

    Result<WorkflowCatalog> listed = await _store.ListAsync(null, ct).ConfigureAwait(false);
    if (!listed.IsSuccess)
    {
      Apply(() =>
      {
        LoadError = $"workflows unavailable: {listed.Error.Message}";
        StatusLine = "error";
        // A FAILURE IS NOT AN EMPTY WORKSPACE. The two must never look the same, so the
        // empty-state line is suppressed while the failure has its own.
        IsEmpty = false;
      });
      return;
    }

    List<WorkflowCardViewModel> cards = [.. listed.Value.Workflows
        .OrderByDescending(workflow => workflow.UpdatedAt)
        .ThenByDescending(workflow => workflow.Id)
        .Select(WorkflowCardViewModel.For)];
    cards.AddRange(listed.Value.Corrupt.Select(WorkflowCardViewModel.Corrupt));
    (WorkflowScriptCatalog scriptCatalog, string? scriptFailure) = await ScriptsAsync(ct)
        .ConfigureAwait(false);

    int count = listed.Value.Workflows.Count;
    Apply(() =>
    {
      _cards = cards;
      RenderCards();

      Scripts.Clear();
      foreach (WorkflowScriptEntry script in scriptCatalog.Scripts
          .OrderByDescending(entry => entry.LastRunId ?? int.MinValue)
          .ThenBy(entry => entry.Name, StringComparer.Ordinal))
      {
        Scripts.Add(WorkflowScriptRowViewModel.For(script));
      }

      ScriptDiagnostics = scriptCatalog.Diagnostics.Count == 0
          ? null
          : string.Join("\n", scriptCatalog.Diagnostics);
      HasCorruptRows = listed.Value.Corrupt.Count > 0;
      LoadError = scriptFailure is null ? null : $"scripts unavailable: {scriptFailure}";
      StatusLine = string.Create(CultureInfo.InvariantCulture,
          $"live \u00B7 {count} workflow(s) \u00B7 {Scripts.Count} script(s)");
      IsEmpty = Workflows.Count == 0 && Scripts.Count == 0;
    });

    // THE OPEN WORKFLOW IS RE-READ, so a step that settled updates the graph in place instead of
    // needing a second click.
    if (SelectedWorkflowId is { } selected)
    {
      await SelectAsync(selected, ct).ConfigureAwait(false);
    }
  }

  /// <summary>The script catalog as it now stands, and why it could not be read when it could
  ///     not.
  ///     <para>A HOST THAT READS NO DIRECTORY ANSWERS AN EMPTY CATALOG, which is a different
  ///     fact from a directory that failed to read - so the two travel apart.</para></summary>
  /// <param name="ct">Cancellation.</param>
  private async Task<(WorkflowScriptCatalog Catalog, string? Failure)> ScriptsAsync(
      CancellationToken ct)
  {
    if (_scripts is null)
    {
      return (WorkflowScriptCatalog.Empty, null);
    }

    Result<WorkflowScriptCatalog> listed = await _scripts.ListAsync(ct).ConfigureAwait(false);
    return listed.IsSuccess
        ? (listed.Value, null)
        : (WorkflowScriptCatalog.Empty, listed.Error.Message);
  }

  /// <summary>Renders one run's log NEWEST FIRST, keeping the lines a reader is already
  ///     watching.
  ///     <para>THE LINES ARE PREPENDED, NOT REPLACED. A refresh arrives on every fact the run
  ///     publishes, and clearing the collection would reset the reader's place in a log they are
  ///     watching - the one thing a live view must not do.</para>
  ///     <para>IT RECONCILES BY POSITION because the log is append-only: a stored line never
  ///     changes, so the lines already shown are the stored log's tail, reversed. Opening a
  ///     different run clears what the previous one wrote.</para></summary>
  /// <param name="runId">The run the lines belong to.</param>
  /// <param name="lines">The run's stored log, oldest first.</param>
  private void RenderLog(int runId, IReadOnlyList<WorkflowRunLogEntry> lines)
  {
    if (_logRunId != runId)
    {
      Log.Clear();
      _logRunId = runId;
    }

    for (int at = Log.Count; at < lines.Count; at++)
    {
      Log.Insert(0, WorkflowLogRowViewModel.For(lines[at]));
    }

    HasNoLog = Log.Count == 0;
  }

  /// <summary>Renders one workflow's runs, its script and its graph. A run is opened when the
  ///     workflow gains one and none was selected, so a first run appears without a second click.
  ///     </summary>
  private void RenderSelection(WorkflowDefinition workflow, IReadOnlyList<WorkflowRun> runs,
      string? failure)
  {
    SelectedWorkflowId = workflow.Id;
    SelectedTitle = string.Create(CultureInfo.InvariantCulture,
        $"#{workflow.Id} \u00B7 {workflow.Name}");
    Script = workflow.Script;
    _runs = [.. runs.OrderByDescending(run => run.Id)
        .Select(run => WorkflowRunRowViewModel.For(run, _liveness?.IsBeingDriven(run.Id) == true))];
    LoadError = failure is null ? null : $"runs unavailable: {failure}";
    WorkflowRun? selected = runs.FirstOrDefault(run => run.Id == SelectedRunId) ?? runs
        .OrderByDescending(run => run.Id)
        .FirstOrDefault();
    SelectedRunId = selected?.Id;
    RenderCards();
    RenderRuns();
    if (selected is null)
    {
      // NO RUN IS NOT A FAILURE: the workflow has simply never started, and the graph area says
      // so rather than rendering an empty canvas that reads as a broken document.
      Graph = WorkflowGraphViewModel.Empty(
          "this workflow has no run yet; its graph appears when one starts.");
      OnPropertyChanged(nameof(StalledRun));
      return;
    }

    Graph = WorkflowGraphViewModel.For(selected.Journal, WaitingOn(selected));
    // AFTER THE SELECTION IS SETTLED, so the sentence describes the run now open rather than the
    // one that was open before this render.
    OnPropertyChanged(nameof(StalledRun));
  }

  /// <summary>Renders the workflow cards, marking the open one.</summary>
  private void RenderCards()
  {
    Workflows.Clear();
    foreach (WorkflowCardViewModel card in _cards)
    {
      Workflows.Add(card with { IsSelected = card.WorkflowId == SelectedWorkflowId });
    }

    OnPropertyChanged(nameof(HasSelection));
  }

  /// <summary>Renders the selected workflow's runs, marking the run the graph draws.</summary>
  private void RenderRuns()
  {
    Runs.Clear();
    foreach (WorkflowRunRowViewModel row in _runs)
    {
      Runs.Add(row with { IsSelected = row.RunId == SelectedRunId });
    }

    OnPropertyChanged(nameof(HasNoRuns));
  }

  /// <summary>The session the run's in-flight step is waiting for, or null when nothing is in
  ///     flight.
  ///     <para>THE SESSION IS THE OWNING ONE, because a script's agent step launches a session and
  ///     waits for its turn; the run records the session that created it, and an agent step's
  ///     launched session is what its own journal detail names. Nothing else in the record can
  ///     say which session a blocked run is blocked on.</para></summary>
  /// <param name="run">The run to inspect.</param>
  private static string? WaitingOn(WorkflowRun run) =>
      run.Journal.Steps.FirstOrDefault(step => step.Status == WorkflowNodeStatus.Running)
          is { Kind: WorkflowStepKind.Agent } ? run.SessionId : null;

  /// <summary>Applies a render on the UI thread. Every mutation of the observable collections
  ///     goes through here: refreshes complete on pool threads.</summary>
  private void Apply(Action render)
  {
    if (_disposed)
    {
      return;
    }

    _marshal(render);
  }

  /// <summary>Re-reads when another process commits, discovered by polling data_version. A
  ///     BACKSTOP, not the primary mechanism.</summary>
  private async Task PollAsync(CancellationToken ct)
  {
    if (_signal is null)
    {
      return;
    }

    using PeriodicTimer timer = new(_pollInterval);
    try
    {
      while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
      {
        long version = _signal.Read();
        if (version == _lastVersion)
        {
          continue;
        }

        _lastVersion = version;
        await RefreshAsync(ct).ConfigureAwait(false);
      }
    }
    catch (OperationCanceledException)
    {
      // Disposal is the only cancellation source.
    }
  }

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _cts.Cancel();
    _cts.Dispose();
    _eventsSubscription?.Dispose();
    // The change signal holds a live database connection for its whole lifetime, so it is
    // released with the view that owns it.
    (_signal as IDisposable)?.Dispose();
  }

  /// <summary>Subscribes the refresh to workflow-change facts. Only
  ///     <see cref="WorkflowChangedEvent"/> is wake-worthy here: every other event in the family
  ///     is unrelated telemetry this view does not render.</summary>
  private sealed class WorkflowChangeSubscriber(Action onWorkflowChanged) : IAgentEventSubscriber
  {
    public void OnEvent(AgentEvent evt)
    {
      if (evt is WorkflowChangedEvent)
      {
        onWorkflowChanged();
      }
    }
  }
}
