using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>The tab's run owner: it launches a real cell for every session node and installs itself
///     as the container's workflow owner, so a run the model starts is performed in this tab.
///     <para>ONE RUNNER PER TAB, NEVER ONE PER SESSION. Two sessions in one tab share one store, so
///     a runner per session would let two of them advance the same run.</para>
///     <para>IT LAUNCHES, IT DOES NOT JOIN. A launch answers with the session's id and the runner
///     observes settlement on the container's event stream; awaiting the session's turn would make
///     the tab a supervisor, which is the harness's job.</para>
///     <para>THE AUTHOR'S TURN ENDS WHEN ITS RUN STARTS. A start is issued from inside the
///     authoring turn, so the cell is retired before the run advances - otherwise the first session
///     node would share a tree with a turn still writing it.</para></summary>
internal sealed class WorkflowRunner : IWorkflowSessionRunner
{
  /// <summary>Starts one session for a workflow node: the shell's own launch path, which builds the
  ///     container, appends the cell, and fires the brief as the session's first turn.
  ///     </summary>
  /// <param name="brief">The rendered brief, which becomes the session's first turn.</param>
  /// <param name="label">The caption its cell shows.</param>
  internal delegate Task<Result<AgentId>> NodeLauncher(string brief, string label);

  /// <summary>Ends one session's chat: the run's author, once its run has started.</summary>
  /// <param name="sessionId">The session to retire.</param>
  internal delegate Task AuthorRetirer(AgentId sessionId);

  /// <summary>The tag a resume carries.</summary>
  internal const string ResumeTag = "resumed";

  /// <summary>The tag a handed-over pause carries.</summary>
  internal const string PauseTag = "pause";

  /// <summary>The tag a handed-over cancel carries.</summary>
  internal const string CancelTag = "cancel";

  private readonly IWorkflowGraphRunner _graph;
  private readonly IWorkflowStore _store;
  private readonly WorkflowOwnerCarrier _carrier;
  private readonly NodeLauncher _launch;
  private readonly ISessionSettlementObserver _settled;
  private readonly AuthorRetirer _retireAuthor;
  private readonly Lock _gate = new();
  private readonly HashSet<int> _advancing = [];

  /// <summary>Builds the runner over the container's workflow seams and the shell's two acts,
  ///     installing this tab as the container's workflow owner.</summary>
  /// <param name="graph">The runner that performs graph commands.</param>
  /// <param name="store">The runs, read to decide whether an advance starts or resumes one.
  ///     </param>
  /// <param name="gate">The container's completion gate, or null when it wired none.</param>
  /// <param name="carrier">The container's owner carrier.</param>
  /// <param name="launch">The shell's session-start path, which owns the UI thread.</param>
  /// <param name="settled">How a launched session's settlement is observed.</param>
  /// <param name="retireAuthor">The shell's cell-retirement path.</param>
  internal WorkflowRunner(IWorkflowGraphRunner graph, IWorkflowStore store,
      IWorkflowCompletionGate? gate, WorkflowOwnerCarrier carrier, NodeLauncher launch,
      ISessionSettlementObserver settled, AuthorRetirer retireAuthor)
  {
    _graph = graph ?? throw new ArgumentNullException(nameof(graph));
    _store = store ?? throw new ArgumentNullException(nameof(store));
    _carrier = carrier ?? throw new ArgumentNullException(nameof(carrier));
    _launch = launch ?? throw new ArgumentNullException(nameof(launch));
    _settled = settled ?? throw new ArgumentNullException(nameof(settled));
    _retireAuthor = retireAuthor ?? throw new ArgumentNullException(nameof(retireAuthor));
    _carrier.Install(new WorkflowOwner(graph, this, gate));
  }

  /// <summary>Launches the session one node asks for and answers once it settles.</summary>
  /// <param name="request">What the node asks for.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task<Result<WorkflowSessionOutcome>> RunAsync(WorkflowSessionRequest request,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(request);
    Result<AgentId> launched = await _launch(request.Prompt, request.Label).ConfigureAwait(true);
    if (!launched.IsSuccess)
    {
      return Result.Failure<WorkflowSessionOutcome>(launched.Error);
    }

    Result<WorkflowSessionOutcome> settled = await _settled
        .AwaitAsync(launched.Value, ct).ConfigureAwait(true);
    return settled;
  }

  /// <summary>Starts a run and ends the turn that authored it.
  ///     <para>THE ORDER IS THE CONTRACT: retire, then start. The author's turn is still running
  ///     when this is called - the model issued the start from inside it.</para></summary>
  /// <param name="runId">The run to start.</param>
  /// <param name="author">The session whose turn issued the start, or null when none is known.
  ///     </param>
  /// <param name="ct">Cancellation.</param>
  internal async Task<Result<bool>> StartAsync(int runId, AgentId? author,
      CancellationToken ct = default)
  {
    if (author is { } session)
    {
      await _retireAuthor(session).WaitAsync(ct).ConfigureAwait(true);
    }

    return await _graph.StartAsync(runId, ct).ConfigureAwait(true);
  }

  /// <summary>Resumes a paused run from its last checkpoint.</summary>
  /// <param name="runId">The run to resume.</param>
  /// <param name="ct">Cancellation.</param>
  internal Task<Result<bool>> ResumeAsync(int runId, CancellationToken ct = default) =>
      _graph.ResumeAsync(runId, ct);

  /// <summary>Pauses a running run at its next node boundary.</summary>
  /// <param name="runId">The run to pause.</param>
  /// <param name="ct">Cancellation.</param>
  internal Task<Result<bool>> PauseAsync(int runId, CancellationToken ct = default) =>
      _graph.PauseAsync(runId, ct);

  /// <summary>Cancels a run and its in-flight sessions.</summary>
  /// <param name="runId">The run to cancel.</param>
  /// <param name="ct">Cancellation.</param>
  internal Task<Result<bool>> CancelAsync(int runId, CancellationToken ct = default) =>
      _graph.CancelAsync(runId, ct);

  /// <summary>Performs the command one run fact carries, at most once at a time.
  ///     <para>IDEMPOTENT BY CONSTRUCTION. Every path that could want a run to move calls this -
  ///     a run fact, a start, a session settling - and the gate below decides whether anything
  ///     happens, so two facts arriving together move the run once.</para>
  ///     <para>PAUSE AND CANCEL ARE THE FACT'S OWN COMMANDS, because the run's status cannot
  ///     express them: a run handed over for cancellation is still Pending, and reading its
  ///     status would start the very run the user asked to stop. Every other tag ADVANCES, and
  ///     there the run's status is what decides: Pending is STARTED, because Pending is the state
  ///     a run is left in by the process that could not perform it - a conversation host owns no
  ///     cell, so it publishes the start and answers, and the tab that owns the cell is what
  ///     performs it. A Running or Paused run is resumed, and a terminal run is left alone.
  ///     </para>
  ///     <para>A START RETIRES THE AUTHOR FIRST. The run records the session that created it,
  ///     and that session's turn is still running - the model issued the start from inside it -
  ///     so the first node's session must not share a tree with a live turn.</para></summary>
  /// <param name="runId">The run the fact names.</param>
  /// <param name="change">The fact's tag: <c>started</c>, <c>resumed</c>, <c>pause</c>,
  ///     <c>cancel</c>, or one of the publisher's own (<c>node</c>, <c>status</c>,
  ///     <c>checkpoint</c>).</param>
  /// <param name="ct">Cancellation.</param>
  /// <returns>True when this call is the one that moved the run.</returns>
  internal async Task<bool> AdvanceAsync(int runId, string change, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(change);
    lock (_gate)
    {
      if (!_advancing.Add(runId))
      {
        return false;
      }
    }

    try
    {
      if (string.Equals(change, PauseTag, StringComparison.Ordinal))
      {
        return await _graph.PauseAsync(runId, ct).ConfigureAwait(true) is { IsSuccess: true };
      }

      if (string.Equals(change, CancelTag, StringComparison.Ordinal))
      {
        return await _graph.CancelAsync(runId, ct).ConfigureAwait(true) is { IsSuccess: true };
      }

      Result<WorkflowRun> loaded = await _store.GetRunAsync(runId, ct).ConfigureAwait(true);
      return loaded.IsSuccess && !loaded.Value.IsTerminal
          && (loaded.Value.Status == WorkflowRunStatus.Pending
              ? await StartAsync(runId, AuthorOf(loaded.Value), ct).ConfigureAwait(true)
                  is { IsSuccess: true }
              : await _graph.ResumeAsync(runId, ct).ConfigureAwait(true) is { IsSuccess: true });
    }
    finally
    {
      lock (_gate)
      {
        _ = _advancing.Remove(runId);
      }
    }
  }

  /// <summary>The session that created a run, or null when the record names none it can
  ///     address.
  ///     <para>THE RUN CARRIES IT: the provider stamps the creating session's id on the run, so
  ///     the performer learns who to retire from the record rather than from the fact that woke
  ///     it.</para></summary>
  /// <param name="run">The run being advanced.</param>
  private static AgentId? AuthorOf(WorkflowRun run) =>
      Guid.TryParse(run.SessionId, out Guid session) ? new AgentId(session) : null;

  /// <summary>Performs every run this workspace left open, which is what makes a handover
  ///     survive the process that missed it.
  ///     <para>A HANDOVER IS AN EPHEMERAL FACT. A run whose start was published while no
  ///     cell-owning process was listening - the app was closing, or restarting - is left Pending
  ///     with nothing to wake it, and nothing else in the record names it, because a Pending run
  ///     belongs to a definition no caller knows. A tab that owns a cell is the only thing that
  ///     can perform one, so it asks the record when it opens.
  ///     </para>
  ///     <para>EVERY OPEN RUN IS OFFERED, and the advance decides: a Pending run is started, a
  ///     Running or Paused one is resumed, and one that is already advancing in this process is
  ///     refused by the gate. A fault on one run never stops the others, because they are
  ///     unrelated pieces of work that happen to share a workspace.</para></summary>
  /// <param name="ct">Cancellation.</param>
  internal async Task RecoverOpenRunsAsync(CancellationToken ct = default)
  {
    Result<IReadOnlyList<WorkflowRun>> open = await _store.ListOpenRunsAsync(ct).ConfigureAwait(true);
    if (!open.IsSuccess)
    {
      return;
    }

    foreach (WorkflowRun run in open.Value)
    {
      _ = await AdvanceAsync(run.Id, ResumeTag, ct).ConfigureAwait(true);
    }
  }

  /// <summary>Stops this tab being the container's workflow owner.</summary>
  internal void Detach() => _carrier.Remove(_graph);
}
