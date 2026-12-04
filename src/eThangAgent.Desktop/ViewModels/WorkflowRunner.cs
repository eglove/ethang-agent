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

  private readonly IWorkflowGraphRunner _graph;
  private readonly WorkflowOwnerCarrier _carrier;
  private readonly NodeLauncher _launch;
  private readonly ISessionSettlementObserver _settled;
  private readonly AuthorRetirer _retireAuthor;
  private readonly Lock _gate = new();
  private readonly HashSet<int> _advancing = [];

  /// <summary>Builds the runner over the container's workflow seams and the shell's two acts,
  ///     installing this tab as the container's workflow owner.</summary>
  /// <param name="graph">The runner that performs graph commands.</param>
  /// <param name="gate">The container's completion gate, or null when it wired none.</param>
  /// <param name="carrier">The container's owner carrier.</param>
  /// <param name="launch">The shell's session-start path, which owns the UI thread.</param>
  /// <param name="settled">How a launched session's settlement is observed.</param>
  /// <param name="retireAuthor">The shell's cell-retirement path.</param>
  internal WorkflowRunner(IWorkflowGraphRunner graph, IWorkflowCompletionGate? gate,
      WorkflowOwnerCarrier carrier, NodeLauncher launch, ISessionSettlementObserver settled,
      AuthorRetirer retireAuthor)
  {
    _graph = graph ?? throw new ArgumentNullException(nameof(graph));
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

  /// <summary>Advances one run, at most once at a time.
  ///     <para>IDEMPOTENT BY CONSTRUCTION. Every path that could want an advance calls this - a run
  ///     fact, a start, a session settling - and the gate below decides whether anything happens,
  ///     so two facts arriving together advance the run once.</para></summary>
  /// <param name="runId">The run to advance.</param>
  /// <param name="ct">Cancellation.</param>
  /// <returns>True when this call is the one that advanced the run.</returns>
  internal async Task<bool> AdvanceAsync(int runId, CancellationToken ct = default)
  {
    lock (_gate)
    {
      if (!_advancing.Add(runId))
      {
        return false;
      }
    }

    try
    {
      return await _graph.ResumeAsync(runId, ct).ConfigureAwait(true) is { IsSuccess: true };
    }
    finally
    {
      lock (_gate)
      {
        _ = _advancing.Remove(runId);
      }
    }
  }

  /// <summary>Stops this tab being the container's workflow owner.</summary>
  internal void Detach() => _carrier.Remove(_graph);
}
