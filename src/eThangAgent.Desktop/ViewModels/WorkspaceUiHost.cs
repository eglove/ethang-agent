using System.Runtime.CompilerServices;
using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;
using eThangAgent.WorkspaceUiDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>The seams a workspace's own UI acts through, performed in this window's own
///     process.
///     <para>THE SHELL IS THE ONLY THING THAT CAN PERFORM THEM. A session is a container, a
///     host process and a root row, and a workflow run is driven by the container that owns
///     the workflow stack - so the UI asks the shell, and the shell's own launch path does the
///     work. No HTTP surface, no second process and no workspace lock stand between them.
///     </para></summary>
internal interface IWorkspaceUiHost
{
  /// <summary>Launches a background agent in this workspace.</summary>
  IAgentLaunchCommand Agents { get; }

  /// <summary>Runs one turn in a background agent and answers when it settles.</summary>
  IWorkspaceUiAgentTurns AgentTurns { get; }

  /// <summary>Starts, resumes, pauses and cancels workflow runs, and streams their facts.
  ///     <para>THE RUNNER IS RESOLVED ON FIRST USE: a workspace whose UI never runs a workflow
  ///     pays nothing for the container that would drive one.</para></summary>
  IWorkflowGraphRunner WorkflowRuns { get; }

  /// <summary>Opens one of the workspace's files in this window's Files tab.</summary>
  IWorkspaceFileNavigation Navigation { get; }
}

/// <summary>The shell's implementation of <see cref="IWorkspaceUiHost"/>: three delegates the
///     window supplies, and the deferred runner that asks for the workflow host only when a
///     workflow command arrives.</summary>
internal sealed class WorkspaceUiHost : IWorkspaceUiHost, IAgentLaunchCommand,
    IWorkspaceUiAgentTurns, IWorkspaceFileNavigation
{
  private readonly Func<AgentLaunchRequest, CancellationToken, Task<Result<AgentId>>> _launch;
  private readonly Func<AgentId, CancellationToken, Task<Result<WorkspaceUiAgentOutcome>>> _settle;
  private readonly Func<string, int?, CancellationToken, Task<Result<bool>>> _openFile;
  private readonly DeferredGraphRunner _workflowRuns;

  /// <summary>Builds the host over the shell's acts.</summary>
  /// <param name="launch">Launches a background agent and answers with its id.</param>
  /// <param name="settle">Waits for one background agent's turn and answers its outcome.
  ///     </param>
  /// <param name="workflowRuns">Resolves the graph runner that drives this workspace's runs.
  ///     </param>
  /// <param name="openFile">Opens a file in this window's Files tab.</param>
  internal WorkspaceUiHost(
      Func<AgentLaunchRequest, CancellationToken, Task<Result<AgentId>>> launch,
      Func<AgentId, CancellationToken, Task<Result<WorkspaceUiAgentOutcome>>> settle,
      Func<CancellationToken, Task<Result<IWorkflowGraphRunner>>> workflowRuns,
      Func<string, int?, CancellationToken, Task<Result<bool>>> openFile)
  {
    _launch = launch ?? throw new ArgumentNullException(nameof(launch));
    _settle = settle ?? throw new ArgumentNullException(nameof(settle));
    _openFile = openFile ?? throw new ArgumentNullException(nameof(openFile));
    _workflowRuns = new DeferredGraphRunner(workflowRuns
        ?? throw new ArgumentNullException(nameof(workflowRuns)));
  }

  /// <inheritdoc />
  public IAgentLaunchCommand Agents => this;

  /// <inheritdoc />
  public IWorkspaceUiAgentTurns AgentTurns => this;

  /// <inheritdoc />
  public IWorkflowGraphRunner WorkflowRuns => _workflowRuns;

  /// <inheritdoc />
  public IWorkspaceFileNavigation Navigation => this;

  /// <inheritdoc />
  public Task<Result<bool>> OpenFileAsync(string path, int? line = null,
      CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrEmpty(path);
    return _openFile(path, line, ct);
  }

  /// <inheritdoc />
  public Task<Result<AgentId>> StartAsync(AgentLaunchRequest request,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(request);
    return request.IsLaunchable
        ? _launch(request, ct)
        : Task.FromResult(Result.Failure<AgentId>(new DomainError("InvalidActionInput",
            "a launch needs a non-empty prompt: an agent started with nothing to do would park "
            + "until a human typed into it, which is not a launch.")));
  }

  /// <inheritdoc />
  public async Task<Result<WorkspaceUiAgentOutcome>> RunAsync(WorkspaceUiAgentTurn turn,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(turn);
    if (!turn.IsRunnable)
    {
      return Result.Failure<WorkspaceUiAgentOutcome>(new DomainError("InvalidActionInput",
          "a turn needs a non-empty prompt: an agent started with nothing to do would park "
          + "until a human typed into it."));
    }

    Result<AgentId> launched = await _launch(
        new AgentLaunchRequest(turn.Prompt, AgentLaunchPlacement.Background, turn.Label,
            turn.Choice), ct).ConfigureAwait(false);
    return launched.IsSuccess
        ? await _settle(launched.Value, ct).ConfigureAwait(false)
        : Result.Failure<WorkspaceUiAgentOutcome>(launched.Error);
  }

  /// <summary>The graph runner a workspace UI is handed: resolved on the first command, then
  ///     kept for the window's life.
  ///     <para>ONE RESOLUTION AT A TIME, so two commands arriving together build one host
  ///     rather than two.</para></summary>
  private sealed class DeferredGraphRunner
      (Func<CancellationToken, Task<Result<IWorkflowGraphRunner>>> resolve) : IWorkflowGraphRunner
  {
    private readonly Lock _gate = new();
    private Task<Result<IWorkflowGraphRunner>>? _pending;
    private IWorkflowGraphRunner? _resolved;

    /// <inheritdoc />
    public async Task<Result<bool>> StartAsync(int runId, CancellationToken ct = default)
    {
      Result<IWorkflowGraphRunner> runner = await RunnerAsync(ct).ConfigureAwait(false);
      return runner.IsSuccess
          ? await runner.Value.StartAsync(runId, ct).ConfigureAwait(false)
          : Result.Failure<bool>(runner.Error);
    }

    /// <inheritdoc />
    public async Task<Result<bool>> ResumeAsync(int runId, CancellationToken ct = default)
    {
      Result<IWorkflowGraphRunner> runner = await RunnerAsync(ct).ConfigureAwait(false);
      return runner.IsSuccess
          ? await runner.Value.ResumeAsync(runId, ct).ConfigureAwait(false)
          : Result.Failure<bool>(runner.Error);
    }

    /// <inheritdoc />
    public async Task<Result<bool>> PauseAsync(int runId, CancellationToken ct = default)
    {
      Result<IWorkflowGraphRunner> runner = await RunnerAsync(ct).ConfigureAwait(false);
      return runner.IsSuccess
          ? await runner.Value.PauseAsync(runId, ct).ConfigureAwait(false)
          : Result.Failure<bool>(runner.Error);
    }

    /// <inheritdoc />
    public async Task<Result<bool>> CancelAsync(int runId, CancellationToken ct = default)
    {
      Result<IWorkflowGraphRunner> runner = await RunnerAsync(ct).ConfigureAwait(false);
      return runner.IsSuccess
          ? await runner.Value.CancelAsync(runId, ct).ConfigureAwait(false)
          : Result.Failure<bool>(runner.Error);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<WorkflowGraphEvent> EventsAsync(int runId,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
      Result<IWorkflowGraphRunner> runner = await RunnerAsync(ct).ConfigureAwait(false);
      if (!runner.IsSuccess)
      {
        yield break;
      }

      await foreach (WorkflowGraphEvent fact in runner.Value.EventsAsync(runId, ct)
          .ConfigureAwait(false))
      {
        yield return fact;
      }
    }

    /// <summary>The runner, resolved once: a resolved runner answers every later call.
    ///     </summary>
    /// <param name="ct">Cancellation.</param>
    private async Task<Result<IWorkflowGraphRunner>> RunnerAsync(CancellationToken ct)
    {
      Task<Result<IWorkflowGraphRunner>> pending;
      lock (_gate)
      {
        if (_resolved is { } ready)
        {
          return Result.Success(ready);
        }

        pending = _pending ??= resolve(ct);
      }

      Result<IWorkflowGraphRunner> resolved = await pending.ConfigureAwait(false);
      lock (_gate)
      {
        _pending = null;
        if (resolved.IsSuccess)
        {
          _resolved = resolved.Value;
        }
      }

      return resolved;
    }
  }
}
