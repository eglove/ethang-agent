using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using eThangAgent.Transport.ACL;
using eThangAgent.WorkflowDomain;
using eThangAgent.WorkspaceUiDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>The shell's side of the workspace UI's acting seams: a background agent's launch
///     and settlement, and the workflow host that drives this workspace's runs.
///     <para>A BACKGROUND SESSION IS THE WORKSPACE'S, NOT A TAB'S. It has no card and no tab,
///     so the shell holds it directly: the registry below is what resolves its view-model for
///     a settlement wait, and what the shutdown walks so no host process outlives the window.
///     </para></summary>
internal sealed partial class MainViewModel
{
  /// <summary>One background session: the session, the view-model that observes its turn, the
  ///     watcher that answers when that turn settles, the caption its launch named, and the
  ///     cell the user opened over it (null while it runs with no cell).</summary>
  /// <param name="Session">The session the launch created.</param>
  /// <param name="ViewModel">The view-model rendering its transcript.</param>
  /// <param name="Watcher">The settlement watcher over its container's stream.</param>
  /// <param name="Label">The caption the launch named, or null.</param>
  /// <param name="Cell">The cell showing this session, or null when it has none.</param>
  private sealed record BackgroundSession(AgentSession Session, AgentSessionViewModel ViewModel,
      AgentSettlementWatcher Watcher, string? Label = null, AgentCellViewModel? Cell = null);

  /// <summary>The background sessions this shell runs, keyed by their agent id.</summary>
  private readonly Dictionary<AgentId, BackgroundSession> _background = [];

  /// <summary>Guards <see cref="_background"/>: a settlement wait and a launch arrive on
  ///     different threads.</summary>
  private readonly Lock _backgroundGate = new();

  /// <summary>The session whose container hosts this workspace's workflow stack, or null until
  ///     a workflow command arrives.</summary>
  private AgentSession? _workflowHostSession;

  /// <summary>The workflow-fact subscription and settlement watcher the host owns, released
  ///     with it.</summary>
  private IDisposable? _workflowHostFacts;

  /// <summary>The subscription that re-reads the activity counts when the workflow host's
  ///     runner reports a run fact.</summary>
  private IDisposable? _workflowHostActivity;
  private AgentSettlementWatcher? _workflowHostSettled;

  /// <summary>The resolved graph runner, or null until a workflow command resolves one.
  ///     </summary>
  private IWorkflowGraphRunner? _workflowHost;

  /// <summary>The resolution in flight, so two commands arriving together build one host.
  ///     </summary>
  private Task<Result<IWorkflowGraphRunner>>? _workflowHostTask;

  /// <summary>Guards the workflow host's resolution.</summary>
  private readonly Lock _workflowHostGate = new();

  /// <summary>The seams this window's workspace UI acts through.</summary>
  internal IWorkspaceUiHost UiHost { get; }

  /// <summary>Builds the workspace UI's host over this shell's acts.</summary>
  private WorkspaceUiHost BuildUiHost() => new(
      LaunchBackgroundAgentAsync, SettleBackgroundAgentAsync, ResolveWorkflowRunsAsync,
      (path, line, _) => OpenFileAsync(path, line));

  /// <summary>The view-model of a background session, or null when this shell runs none with
  ///     that id.</summary>
  /// <param name="agentId">The session to resolve.</param>
  private AgentSessionViewModel? FindBackgroundViewModel(AgentId agentId)
  {
    lock (_backgroundGate)
    {
      return _background.TryGetValue(agentId, out BackgroundSession? entry) ? entry.ViewModel : null;
    }
  }

  /// <summary>Launches one background agent in this workspace: a session of its own with no
  ///     card and no tab, whose first turn is <paramref name="request"/>'s prompt.
  ///     <para>IT ANSWERS AT THE LAUNCH. Reading the outcome is the caller's later act, through
  ///     the settlement watcher or the agent store.</para>
  ///     <para>THE SESSION IS THE SHELL'S OWN, registered before its turn fires so a
  ///     settlement that arrives at once always resolves its view-model.</para></summary>
  /// <param name="request">The work the new agent starts from.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<AgentId>> LaunchBackgroundAgentAsync(AgentLaunchRequest request,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(request);
    if (RefuseBackgroundLaunch(request) is { } refused)
    {
      return Result.Failure<AgentId>(refused);
    }

    string workspaceRoot = WorkspaceRoot!;
    string providerName = SelectedTab?.ProviderName ?? PreferredProviderId;
    Result<AgentSession> created = await CreateBackgroundSessionAsync(workspaceRoot, providerName)
        .ConfigureAwait(true);
    return created.IsSuccess
        ? await WireBackgroundSessionAsync(created.Value, request, ct).ConfigureAwait(true)
        : Result.Failure<AgentId>(created.Error);
  }

  /// <summary>The refusal a background launch earns before anything is built, or null when the
  ///     launch may proceed.</summary>
  /// <param name="request">The launch being checked.</param>
  private DomainError? RefuseBackgroundLaunch(AgentLaunchRequest request) =>
      (request.IsLaunchable, WorkspaceRoot, _shuttingDown) switch
      {
        (false, _, _) => new DomainError("InvalidActionInput",
            "a launch needs a non-empty prompt: an agent started with nothing to do would park "
            + "until a human typed into it, which is not a launch."),
        (_, null, _) => new DomainError("NoWorkspace",
            "this window is not bound to a workspace; no agent was started."),
        (_, _, true) => new DomainError("ShellClosing",
            "the app is shutting down; no agent was started."),
        _ => null,
      };

  /// <summary>Builds one background session's container, counted as a start so a shutdown
  ///     begun meanwhile waits for it.</summary>
  /// <param name="workspaceRoot">The workspace the session belongs to.</param>
  /// <param name="providerName">The provider the session is wired for.</param>
  private async Task<Result<AgentSession>> CreateBackgroundSessionAsync(string workspaceRoot,
      string providerName)
  {
    BeginStart();
    try
    {
      Task<Result<AgentSession>> scheduled;
      OwnerScope? owner = HostProcessLedger.CaptureOwner();
      using (ExecutionContext.SuppressFlow())
      {
        scheduled = Task.Run(() =>
        {
          HostProcessLedger.RestoreOwner(owner);
          return _createSession(workspaceRoot, providerName);
        }, CancellationToken.None);
      }

      try
      {
        return await scheduled.ConfigureAwait(true);
      }
      // Named decision (CA1031): a failed launch is INFORMATION, not a crash - the caller is a
      // workspace UI that renders the refusal rather than a stack.
#pragma warning disable CA1031, S2486 // Do not catch general exception types
      catch (Exception ex)
#pragma warning restore CA1031, S2486
      {
        return Result.Failure<AgentSession>(new DomainError("SessionLaunchFailed",
            "the background agent could not be started: " + ex.Message));
      }
    }
    finally
    {
      EndStart();
    }
  }

  /// <summary>Wires one built background session: its view-model, its settlement watcher, its
  ///     registration and its first turn.</summary>
  /// <param name="session">The session just built.</param>
  /// <param name="request">The launch, whose prompt becomes the first turn.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<AgentId>> WireBackgroundSessionAsync(AgentSession session,
      AgentLaunchRequest request, CancellationToken ct)
  {
    if (_shuttingDown || Workbench is not { } workbench)
    {
      await DisposeOrphanedSessionAsync(session).ConfigureAwait(true);
      return Result.Failure<AgentId>(_shuttingDown
          ? new DomainError("ShellClosing", "the app is shutting down; no agent was started.")
          : new DomainError("SessionLaunchFailed",
              "this window has no workbench to build a session view-model over."));
    }

    AgentSessionViewModel? cellVmRef = null;
    AgentSessionViewModel cellVm = BuildSessionViewModel(session, workbench,
        () => cellVmRef ??
            throw new InvalidOperationException("session view-model not initialized"),
        id => cellVmRef!.Status.ModelId = id,
        () => SelectedTab,
        request => AnswerBackgroundRequestAsync(cellVmRef!, request));
    cellVmRef = cellVm;
    session.NoticeSink = message => _uiMarshal(() => cellVmRef?.AddSystemNotice(message));
    session.DeliverPendingNotices();
    await RestorePinnedModelAsync(session, cellVm).ConfigureAwait(true);
    await RestoreSessionPreferencesAsync(session, cellVm).ConfigureAwait(true);
    ApplyLaunchChoice(session, cellVm, new AgentLaunchPresentation(request.Label,
        request.Choice ?? await ReadSubAgentModelChoiceAsync(session.WorkspaceRoot).ConfigureAwait(true)));
    await cellVm.SeedUsageAsync(ct).ConfigureAwait(true);
    cellVm.Transcript.Restore(session.Conversation.Messages);

    // Named decision (CA2000): the registry owns the watcher and releases it with the session.
#pragma warning disable CA2000 // the background registry owns the watcher
    AgentSettlementWatcher watcher = new(
        session.Services.GetRequiredService<IAgentEvents>(),
        session.Services.GetRequiredService<IAgentStore>(),
        FindBackgroundViewModel);
#pragma warning restore CA2000
    lock (_backgroundGate)
    {
      _background[session.RootId] = new BackgroundSession(session, cellVm, watcher, request.Label);
    }

    cellVm.PropertyChanged += OnBackgroundSessionChanged;
    _sessionOpened?.Invoke(session);
    _ = cellVm.SubmitAsync(request.Prompt);
    Activity.Refresh();
    return Result.Success(session.RootId);
  }

  /// <summary>Answers one session request a background agent raised: the sibling it asked for
  ///     is another background session of this workspace, answered on the channel the request
  ///     arrived on.
  ///     <para>A BACKGROUND SESSION HAS NO TAB, so the request never reaches a tab's handler: the
  ///     shell answers it here, which is what keeps a launched agent's own launch from waiting
  ///     out a budget for an answer that was going nowhere.</para></summary>
  /// <param name="requesting">The background session that asked.</param>
  /// <param name="request">The request as the host sent it.</param>
  private async Task AnswerBackgroundRequestAsync(AgentSessionViewModel requesting,
      SessionRequestPayload request)
  {
    ArgumentNullException.ThrowIfNull(requesting);
    ArgumentNullException.ThrowIfNull(request);
    if (requesting.RootTurnChannel is not { } channel)
    {
      return;
    }

    if (request.StopAgentId is not null)
    {
      AnswerStopRequest(channel, request);
      return;
    }

    if (WorkspaceRoot is not { } workspaceRoot
        || !string.Equals(request.WorkspaceId, WorkspaceIdentity.For(workspaceRoot),
            StringComparison.Ordinal))
    {
      Answer(channel, request, failure: new DomainError("SessionRequestWrongWorkspace",
          "this launch named workspace '" + request.WorkspaceId
          + "', which this background session does not own; no agent was started."));
      return;
    }

    Result<ModelChoice?> choice = ParseChoice(request.Choice);
    if (!choice.IsSuccess)
    {
      Answer(channel, request, failure: choice.Error);
      return;
    }

    Result<AgentId> launched = await LaunchBackgroundAgentAsync(
        new AgentLaunchRequest(request.Prompt, AgentLaunchPlacement.Background, request.Label,
            choice.Value),
        CancellationToken.None).ConfigureAwait(true);
    if (launched.IsSuccess)
    {
      Answer(channel, request, sessionId: launched.Value.ToString());
    }
    else
    {
      Answer(channel, request, failure: launched.Error);
    }
  }

  /// <summary>Waits for one background agent's turn and answers its outcome, then releases the
  ///     session: a turn that answered is a session nothing else needs, and a host process left
  ///     open per question is a cost the machine pays for every question asked.</summary>
  /// <param name="sessionId">The background session to wait for.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<WorkspaceUiAgentOutcome>> SettleBackgroundAgentAsync(AgentId sessionId,
      CancellationToken ct = default)
  {
    BackgroundSession? entry;
    lock (_backgroundGate)
    {
      _ = _background.TryGetValue(sessionId, out entry);
    }

    if (entry is null)
    {
      return Result.Failure<WorkspaceUiAgentOutcome>(new DomainError("SessionNotFound",
          $"this window runs no background session '{sessionId}'."));
    }

    Result<WorkflowSessionOutcome> settled = await entry.Watcher.AwaitAsync(sessionId, ct)
        .ConfigureAwait(true);
    await RetireBackgroundSessionAsync(sessionId).ConfigureAwait(true);
    return settled.IsSuccess
        ? Result.Success(new WorkspaceUiAgentOutcome(sessionId.ToString(),
            settled.Value.IsSuccess, settled.Value.Report))
        : Result.Failure<WorkspaceUiAgentOutcome>(settled.Error);
  }

  /// <summary>Re-reads the activity counts when a background session starts or finishes its
  ///     turn.</summary>
  /// <param name="sender">The background session's view-model.</param>
  /// <param name="e">The property that moved.</param>
  private void OnBackgroundSessionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
  {
    if (e.PropertyName == nameof(AgentSessionViewModel.IsBusy))
    {
      Activity.Refresh();
    }
  }

  /// <summary>Stops and releases one background session, and forgets it.</summary>
  /// <param name="sessionId">The background session to release.</param>
  private async Task RetireBackgroundSessionAsync(AgentId sessionId)
  {
    BackgroundSession? entry;
    lock (_backgroundGate)
    {
      _ = _background.Remove(sessionId, out entry);
    }

    if (entry is not null)
    {
      await ReleaseBackgroundSessionAsync(entry).ConfigureAwait(true);
    }
  }

  /// <summary>Stops one background session's turn, completes its root row and disposes its
  ///     container. Best effort: teardown never throws.
  ///     <para>THE CLOSE HOOK FIRES BEFORE THE CONTAINER GOES, as it does for a closed tab: the
  ///     host that attached a watchdog when the session opened detaches it here, so a retired
  ///     background session leaves nothing attached to the window.</para></summary>
  /// <param name="entry">The session to release.</param>
  private async Task ReleaseBackgroundSessionAsync(BackgroundSession entry)
  {
    ArgumentNullException.ThrowIfNull(entry);
    entry.ViewModel.PropertyChanged -= OnBackgroundSessionChanged;
    _sessionClosed?.Invoke(entry.Session.RootId);
    // A CARD THE USER OPENED OVER THIS SESSION BECOMES A FINISHED CARD: the session behind it
    // is going, so the card must stop naming a container that is about to be disposed.
    if (entry.Cell is { } cell
        && Tabs.FirstOrDefault(tab => tab.FindCell(entry.Session.RootId) is not null) is { } tab)
    {
      tab.RetireCell(cell);
    }
#pragma warning disable CA1031 // Named decision: teardown is best effort, like CloseTabAsync.
    try
    {
      entry.ViewModel.RequestStop();
      await entry.ViewModel.ShutdownAsync().ConfigureAwait(true);
    }
    catch
    {
      // Swallowed deliberately: see the named decision above.
    }
#pragma warning restore CA1031
    entry.Watcher.Dispose();
    _ = await entry.Session.TryDisposeContainerAsync().ConfigureAwait(true);
  }

  /// <summary>The graph runner this workspace's UI drives runs through, resolved on first use.
  ///     <para>THE HOST IS A SESSION CONTAINER, because the workflow stack lives in one: the
  ///     script runner executes the workflow's C# through the container's own exec engine, and
  ///     each node it launches is a background session of this shell.</para>
  ///     <para>THE HOST RUNS NO TURN. Its container exists for the workflow stack and the
  ///     runner installed on it, and its root row is completed when the window closes.</para>
  ///     </summary>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<IWorkflowGraphRunner>> ResolveWorkflowRunsAsync(
      CancellationToken ct = default)
  {
    Task<Result<IWorkflowGraphRunner>> pending;
    lock (_workflowHostGate)
    {
      if (_workflowHost is { } ready)
      {
        return Result.Success(ready);
      }

      if (RefuseWorkflowHost() is { } refused)
      {
        return Result.Failure<IWorkflowGraphRunner>(refused);
      }

      pending = _workflowHostTask ??= BuildWorkflowHostAsync(WorkspaceRoot!,
          SelectedTab?.ProviderName ?? PreferredProviderId);
    }

    Result<IWorkflowGraphRunner> built = await pending.ConfigureAwait(true);
    lock (_workflowHostGate)
    {
      _workflowHostTask = null;
      if (built.IsSuccess)
      {
        _workflowHost = built.Value;
      }
    }

    _ = ct;
    return built;
  }

  /// <summary>The refusal a workflow-host resolution earns before anything is built, or null
  ///     when it may proceed.</summary>
  private DomainError? RefuseWorkflowHost() => (WorkspaceRoot, _shuttingDown) switch
  {
    (null, _) => new DomainError("NoWorkspace",
        "this window is not bound to a workspace; no workflow run can be driven."),
    (_, true) => new DomainError("ShellClosing",
        "the app is shutting down; no workflow host was started."),
    _ => null,
  };

  /// <summary>Builds the workflow host: one session container, the runner installed as its
  ///     workflow owner, and the subscription that advances a run when a fact names it.
  ///     </summary>
  /// <param name="workspaceRoot">The workspace the host belongs to.</param>
  /// <param name="providerName">The provider the host session is wired for.</param>
  private async Task<Result<IWorkflowGraphRunner>> BuildWorkflowHostAsync(string workspaceRoot,
      string providerName)
  {
    Result<AgentSession> created = await CreateBackgroundSessionAsync(workspaceRoot, providerName)
        .ConfigureAwait(true);
    if (!created.IsSuccess)
    {
      return Result.Failure<IWorkflowGraphRunner>(created.Error);
    }

    AgentSession host = created.Value;
    if (_shuttingDown)
    {
      await DisposeOrphanedSessionAsync(host).ConfigureAwait(true);
      return Result.Failure<IWorkflowGraphRunner>(new DomainError("ShellClosing",
          "the app is shutting down; no workflow host was started."));
    }

    if (host.Services.GetService<WorkflowChangePublisher>() is not { } graph
        || host.Services.GetService<WorkflowOwnerCarrier>() is not { } carrier
        || host.Services.GetService<IAgentEvents>() is not { } events
        || host.Services.GetService<IWorkflowStore>() is not { } store)
    {
      await DisposeOrphanedSessionAsync(host).ConfigureAwait(true);
      return Result.Failure<IWorkflowGraphRunner>(new DomainError("WorkflowUnavailable",
          "this session container wired no workflow stack."));
    }

    AgentSettlementWatcher settled = new(events,
        host.Services.GetRequiredService<IAgentStore>(), FindBackgroundViewModel);
    WorkflowRunner runner = new(graph, store, carrier,
        (brief, label, choice) => LaunchBackgroundAgentAsync(
            new AgentLaunchRequest(brief, AgentLaunchPlacement.Background, label, choice),
        CancellationToken.None),
        settled);
    IDisposable facts = events.Subscribe(new WorkflowAdvanceSubscriber(
        (runId, change) => _ = AdvanceWorkflowAsync(runner, runId, change)));
    IDisposable activity = events.Subscribe(new WorkflowActivitySubscriber(Activity.Refresh));
    IWorkflowGraphRunner resolved = host.Services.GetRequiredService<IWorkflowGraphRunner>();
    _workflowHostSession = host;
    _workflowHostFacts = facts;
    _workflowHostActivity = activity;
    _workflowHostSettled = settled;
    return Result.Success(resolved);
  }

  /// <summary>Releases every background session and the workflow host: a window that closes
  ///     takes the host processes it started with it.
  ///     </summary>
  private async Task ShutdownWorkspaceUiHostAsync()
  {
    BackgroundSession[] background;
    lock (_backgroundGate)
    {
      background = [.. _background.Values];
      _background.Clear();
    }

    foreach (BackgroundSession entry in background)
    {
      await ReleaseBackgroundSessionAsync(entry).ConfigureAwait(true);
    }

    _workflowHostFacts?.Dispose();
    _workflowHostFacts = null;
    _workflowHostActivity?.Dispose();
    _workflowHostActivity = null;
    _workflowHostSettled?.Dispose();
    _workflowHostSettled = null;
    _workflowHost = null;
    if (_workflowHostSession is { } host)
    {
      _workflowHostSession = null;
#pragma warning disable CA1031 // Named decision: teardown is best effort, like the tab loop.
      try
      {
        await host.Lifecycle.CompleteAsync(host.RootId, static _ => { }).ConfigureAwait(true);
      }
      catch
      {
        // Swallowed deliberately: see the named decision above.
      }
#pragma warning restore CA1031
      _ = await host.TryDisposeContainerAsync().ConfigureAwait(true);
    }
  }

  /// <summary>Re-reads the activity counts when a workflow run fact arrives.</summary>
  /// <param name="onWorkflowChanged">What to do when a run fact arrives.</param>
  private sealed class WorkflowActivitySubscriber(Action onWorkflowChanged) : IAgentEventSubscriber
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
