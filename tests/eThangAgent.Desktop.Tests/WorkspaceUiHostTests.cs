using eThangAgent.AgentDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;
using eThangAgent.WorkspaceUiDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The seams a workspace UI acts through: a background agent's launch, one turn's
///     answer, and the graph runner that drives the workspace's workflow runs.</summary>
public sealed class WorkspaceUiHostTests
{
  /// <summary>A launch with no prompt is refused before the shell is asked to start anything.
  ///     </summary>
  [Fact]
  public async Task StartAsync_WithABlankPrompt_RefusesWithoutLaunching()
  {
    int launches = 0;
    WorkspaceUiHost host = Host(onLaunch: (_, _) =>
    {
      launches++;
      return Task.FromResult(Result.Success(new AgentId(Guid.NewGuid())));
    });

    Result<AgentId> started = await host.StartAsync(
        new AgentLaunchRequest("   ", AgentLaunchPlacement.Background),
        TestContext.Current.CancellationToken);

    Assert.False(started.IsSuccess);
    Assert.Equal("InvalidActionInput", started.Error.Code);
    Assert.Equal(0, launches);
  }

  /// <summary>A launch answers with the id the shell gave it, carrying the request through.
  ///     </summary>
  [Fact]
  public async Task StartAsync_WhenTheShellLaunches_AnswersWithItsId()
  {
    AgentId id = new(Guid.NewGuid());
    AgentLaunchRequest? seen = null;
    WorkspaceUiHost host = Host(onLaunch: (request, _) =>
    {
      seen = request;
      return Task.FromResult(Result.Success(id));
    });

    Result<AgentId> started = await host.StartAsync(
        new AgentLaunchRequest("score these postings", AgentLaunchPlacement.Background,
            "scoring", ModelChoice.For("openai/gpt")),
        TestContext.Current.CancellationToken);

    Assert.True(started.IsSuccess, started.IsSuccess ? string.Empty : started.Error.Message);
    Assert.Equal(id, started.Value);
    Assert.NotNull(seen);
    Assert.Equal("score these postings", seen.Prompt);
    Assert.Equal("scoring", seen.Label);
    Assert.NotNull(seen.Choice);
    Assert.Equal("openai/gpt", seen.Choice.Entries![0].ModelId);
  }

  /// <summary>One turn launches an agent and answers with its settled outcome.</summary>
  [Fact]
  public async Task RunAsync_WhenTheTurnSettles_AnswersWithItsOutcome()
  {
    AgentId id = new(Guid.NewGuid());
    WorkspaceUiHost host = Host(
        onLaunch: (_, _) => Task.FromResult(Result.Success(id)),
        onSettle: (_, _) => Task.FromResult(Result.Success(
            new WorkspaceUiAgentOutcome(id.ToString(), true, "the report"))));

    Result<WorkspaceUiAgentOutcome> settled = await host.RunAsync(
        new WorkspaceUiAgentTurn("write the resume"), TestContext.Current.CancellationToken);

    Assert.True(settled.IsSuccess, settled.IsSuccess ? string.Empty : settled.Error.Message);
    Assert.Equal("the report", settled.Value.Report);
    Assert.True(settled.Value.Succeeded);
  }

  /// <summary>A turn whose launch is refused never waits for a settlement.</summary>
  [Fact]
  public async Task RunAsync_WhenTheLaunchIsRefused_AnswersTheRefusal()
  {
    int settles = 0;
    WorkspaceUiHost host = Host(
        onLaunch: (_, _) => Task.FromResult(Result.Failure<AgentId>(
            new DomainError("ShellClosing", "closing"))),
        onSettle: (_, _) =>
        {
          settles++;
          return Task.FromResult(Result.Success(new WorkspaceUiAgentOutcome("id", true, "x")));
        });

    Result<WorkspaceUiAgentOutcome> settled = await host.RunAsync(
        new WorkspaceUiAgentTurn("do the work"), TestContext.Current.CancellationToken);

    Assert.False(settled.IsSuccess);
    Assert.Equal("ShellClosing", settled.Error.Code);
    Assert.Equal(0, settles);
  }

  /// <summary>The graph runner is resolved on the first command and kept: a UI that never runs
  ///     a workflow costs no host, and one that runs two pays for the host once.</summary>
  [Fact]
  public async Task WorkflowRuns_WhenCommandsArrive_ResolvesTheRunnerOnce()
  {
    int resolved = 0;
    FakeGraphRunner graph = new();
    WorkspaceUiHost host = Host(onWorkflowRuns: _ =>
    {
      resolved++;
      return Task.FromResult(Result.Success<IWorkflowGraphRunner>(graph));
    });

    Result<bool> started = await host.WorkflowRuns.StartAsync(7,
        TestContext.Current.CancellationToken);
    Result<bool> paused = await host.WorkflowRuns.PauseAsync(7,
        TestContext.Current.CancellationToken);

    Assert.True(started.IsSuccess);
    Assert.True(paused.IsSuccess);
    Assert.Equal(1, resolved);
    Assert.Equal(["start:7", "pause:7"], graph.Calls);
  }

  /// <summary>A graph runner that cannot be resolved answers every command with its refusal.
  ///     </summary>
  [Fact]
  public async Task WorkflowRuns_WhenTheHostCannotBeBuilt_AnswersTheRefusal()
  {
    WorkspaceUiHost host = Host(onWorkflowRuns: _ => Task.FromResult(
        Result.Failure<IWorkflowGraphRunner>(new DomainError("ShellClosing", "closing"))));

    Result<bool> started = await host.WorkflowRuns.StartAsync(7,
        TestContext.Current.CancellationToken);

    Assert.False(started.IsSuccess);
    Assert.Equal("ShellClosing", started.Error.Code);
  }

  /// <summary>A workspace UI's navigation seam opens the file it names, at the line it names.
  ///     </summary>
  [Fact]
  public async Task Navigation_OpensTheFileTheUiNames()
  {
    (string Path, int? Line) seen = default;
    WorkspaceUiHost host = Host(onOpenFile: (path, line, _) =>
    {
      seen = (path, line);
      return Task.FromResult(Result.Success(true));
    });

    Result<bool> opened = await host.Navigation.OpenFileAsync("src/App.cs", 12,
        TestContext.Current.CancellationToken);

    Assert.True(opened.IsSuccess);
    Assert.Equal("src/App.cs", seen.Path);
    Assert.Equal(12, seen.Line);
  }

  /// <summary>A file the shell refuses is refused to the UI, never swallowed.</summary>
  [Fact]
  public async Task Navigation_WhenTheShellRefuses_AnswersTheRefusal()
  {
    WorkspaceUiHost host = Host(onOpenFile: (_, _, _) => Task.FromResult(Result.Failure<bool>(
        new DomainError("FileNotFound", "not here"))));

    Result<bool> opened = await host.Navigation.OpenFileAsync("src/Missing.cs",
        ct: TestContext.Current.CancellationToken);

    Assert.False(opened.IsSuccess);
    Assert.Equal("FileNotFound", opened.Error.Code);
  }

  /// <summary>Builds a host over the delegates a test supplies, with defaults that refuse.
  ///     </summary>
  private static WorkspaceUiHost Host(
      Func<AgentLaunchRequest, CancellationToken, Task<Result<AgentId>>>? onLaunch = null,
      Func<AgentId, CancellationToken, Task<Result<WorkspaceUiAgentOutcome>>>? onSettle = null,
      Func<CancellationToken, Task<Result<IWorkflowGraphRunner>>>? onWorkflowRuns = null,
      Func<string, int?, CancellationToken, Task<Result<bool>>>? onOpenFile = null)
  {
    Func<AgentLaunchRequest, CancellationToken, Task<Result<AgentId>>> launch = onLaunch
        ?? ((_, _) => Task.FromResult(Result.Failure<AgentId>(
            new DomainError("Unused", "this test launches nothing"))));
    Func<AgentId, CancellationToken, Task<Result<WorkspaceUiAgentOutcome>>> settle = onSettle
        ?? ((_, _) => Task.FromResult(Result.Failure<WorkspaceUiAgentOutcome>(
            new DomainError("Unused", "this test waits for nothing"))));
    Func<CancellationToken, Task<Result<IWorkflowGraphRunner>>> runs = onWorkflowRuns
        ?? (_ => Task.FromResult(Result.Failure<IWorkflowGraphRunner>(
            new DomainError("Unused", "this test drives no workflow"))));
    Func<string, int?, CancellationToken, Task<Result<bool>>> openFile = onOpenFile
        ?? ((_, _, _) => Task.FromResult(Result.Failure<bool>(
            new DomainError("Unused", "this test opens no file"))));
    return new WorkspaceUiHost(launch, settle, runs, openFile);
  }

  /// <summary>A graph runner that records the commands it receives.</summary>
  private sealed class FakeGraphRunner : IWorkflowGraphRunner
  {
    /// <summary>Every command this runner received, as 'name:runId'.</summary>
    internal List<string> Calls { get; } = [];

    public Task<Result<bool>> StartAsync(int runId, CancellationToken ct = default) =>
        Record("start", runId, ct);

    public Task<Result<bool>> ResumeAsync(int runId, CancellationToken ct = default) =>
        Record("resume", runId, ct);

    public Task<Result<bool>> PauseAsync(int runId, CancellationToken ct = default) =>
        Record("pause", runId, ct);

    public Task<Result<bool>> CancelAsync(int runId, CancellationToken ct = default) =>
        Record("cancel", runId, ct);

    public async IAsyncEnumerable<WorkflowGraphEvent> EventsAsync(int runId,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
      _ = runId;
      await Task.CompletedTask.ConfigureAwait(false);
      _ = ct;
      yield break;
    }

    private Task<Result<bool>> Record(string name, int runId, CancellationToken ct)
    {
      _ = ct;
      Calls.Add(name + ":" + runId.ToString(System.Globalization.CultureInfo.InvariantCulture));
      return Task.FromResult(Result.Success(true));
    }
  }
}
