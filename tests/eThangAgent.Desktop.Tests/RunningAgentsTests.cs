using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.StateDomain;
using eThangAgent.Transport.ACL;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop.Tests;

/// <summary>The window's list of live agents and the three acts it offers on one: open it in a
///     cell, move it to the background, and stop it.
///     <para>AN AGENT IS THE SAME SESSION WHEREVER IT IS SHOWN: opening a background agent in a
///     cell and moving a cell's agent to the background change where the user sees it and
///     nothing about the run.</para></summary>
public class RunningAgentsTests
{
  /// <summary>The shell under test: every created session resolves its own host channel, held
  ///     open so a launched agent stays working until the test stops it.</summary>
  private sealed class Shell
  {
    public List<FakeRootTurnChannel> Hosts { get; } = [];

    public FakeRootTurnChannel Host => Hosts[0];

    /// <summary>Scripted events the next created session's turn emits, one entry per session.
    ///     </summary>
    public Queue<RootTurnEvent[]> NextScripts { get; } = new();

    /// <summary>Whether the next created session's turn is held open, one entry per session.
    ///     </summary>
    public Queue<bool> NextHoldOpen { get; } = new();

    public MainViewModel ViewModel { get; }

    public Shell(bool holdOpen = true)
      => ViewModel = new MainViewModel((root, provider) => Create(root, provider, holdOpen),
          new MainViewModelOptions { UiMarshal = action => action() });

    public async Task<AgentTabViewModel> OpenAsync(string root, string provider = "openrouter")
      => (await ViewModel.OpenAgentAsync(root, provider).ConfigureAwait(true)).Value!;

    private Task<Result<AgentSession>> Create(string root, string provider, bool holdOpen)
    {
      FakeRootTurnChannel host = new([], NextHoldOpen.Count > 0 ? NextHoldOpen.Dequeue() : holdOpen);
      if (NextScripts.Count > 0)
      {
        host.Script.AddRange(NextScripts.Dequeue());
      }
      Hosts.Add(host);
      ServiceProvider services = new ServiceCollection()
          .AddSingleton<IAgentStore>(new TestFixtures.StubStore())
          .AddSingleton<IWorkspaceContext>(new FixedWorkspaceContext("ws-alpha", root))
          .AddSingleton<IRootTurnChannel>(host)
          .BuildServiceProvider();
      return Task.FromResult(Result.Success(new AgentSession(
          services, AgentId.NewId(), new Conversation(), Handler: null!,
          Lifecycle: new RootSessionLifecycle(new TestFixtures.StubStore()),
          Model: ModelConfig.Create("test/model", 128, 0.1f, 8192).Value!,
          WorkspaceRoot: root, ProviderName: provider,
          Inbox: new BoundedAgentMailbox(),
          ChildRuntime: new TestFixtures.StubAgentRuntime())));
    }
  }

  private static SessionRequestPayload BackgroundRequest(string prompt, string workspace,
      string? label = null)
      => new("req-" + Guid.NewGuid().ToString("N"), prompt)
      {
        WorkspaceId = workspace,
        Placement = SessionRequestPlacements.Background,
        Label = label,
      };

  /// <summary>Launches one background agent from the caller's cell and returns its id.</summary>
  private static async Task<AgentId> LaunchBackgroundAsync(Shell shell, AgentTabViewModel tab,
      AgentCellViewModel caller, string? label = null)
  {
    await shell.ViewModel.HandleSessionRequestAsync(tab,
        BackgroundRequest("audit the retry path", tab.WorkspaceId!, label), caller.RootId)
        .ConfigureAwait(true);
    (string _, string? sessionId, string? errorCode, string? message) =
        shell.Host.SessionResponses[^1];
    Assert.Null(errorCode);
    Assert.Null(message);
    return new AgentId(Guid.Parse(sessionId!));
  }

  [Fact]
  public async Task RunningAgents_ListsTheCellAndTheBackgroundAgent()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha").ConfigureAwait(true);
    AgentCellViewModel caller = Assert.Single(tab.Cells);
    AgentId backgroundId = await LaunchBackgroundAsync(shell, tab, caller, "auditor")
        .ConfigureAwait(true);

    IReadOnlyList<RunningAgent> running = shell.ViewModel.RunningAgents();

    Assert.Equal(2, running.Count);
    RunningAgent cell = running.Single(entry => entry.Id == caller.RootId);
    Assert.True(cell.InCell);
    RunningAgent background = running.Single(entry => entry.Id == backgroundId);
    Assert.False(background.InCell);
    Assert.Equal("auditor", background.Title);
    Assert.Same(tab, background.Tab);
    Assert.Same(tab.FindDetachedViewModel(backgroundId), background.ViewModel);

    background.ViewModel.RequestStop();
    await background.ViewModel.WaitForTurnAsync().ConfigureAwait(true);
  }

  [Fact]
  public async Task OpenInCell_PutsTheBackgroundAgentInACell_WithoutStartingItAgain()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha").ConfigureAwait(true);
    AgentCellViewModel caller = Assert.Single(tab.Cells);
    AgentId backgroundId = await LaunchBackgroundAsync(shell, tab, caller, "auditor")
        .ConfigureAwait(true);
    AgentSessionViewModel background = tab.FindDetachedViewModel(backgroundId)!;
    int turnsBefore = shell.Hosts[1].TurnsSent;

    Result<AgentCellViewModel> opened = await shell.ViewModel.OpenAgentInCellAsync(backgroundId)
        .ConfigureAwait(true);

    Assert.True(opened.IsSuccess, opened.Error?.Message);
    AgentCellViewModel cell = opened.Value;
    Assert.Equal(backgroundId, cell.RootId);
    Assert.Same(background, cell.ViewModel);
    Assert.Equal("auditor", cell.Title);
    Assert.Contains(cell, tab.Cells);
    Assert.Null(tab.FindDetachedViewModel(backgroundId));
    Assert.Equal(turnsBefore, shell.Hosts[1].TurnsSent);
    Assert.True(shell.ViewModel.RunningAgents().Single(entry => entry.Id == backgroundId).InCell);

    cell.ViewModel.RequestStop();
    await cell.ViewModel.WaitForTurnAsync().ConfigureAwait(true);
  }

  [Fact]
  public async Task OpenInCell_KeepsTheSessionAlive_WhenTheBackgroundTurnSettles()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha").ConfigureAwait(true);
    AgentCellViewModel caller = Assert.Single(tab.Cells);
    AgentId backgroundId = await LaunchBackgroundAsync(shell, tab, caller, "auditor")
        .ConfigureAwait(true);
    Result<AgentCellViewModel> opened = await shell.ViewModel.OpenAgentInCellAsync(backgroundId)
        .ConfigureAwait(true);
    Assert.True(opened.IsSuccess, opened.Error?.Message);
    AgentCellViewModel cell = opened.Value;

    cell.ViewModel.RequestStop();
    await cell.ViewModel.WaitForTurnAsync().ConfigureAwait(true);
    await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.NotNull(cell.Container);
    Assert.False(cell.IsFinished, "the cell's agent is still the user's to continue");
    Assert.NotNull(cell.Container.Services.GetService(typeof(IAgentStore)));
  }

  [Fact]
  public async Task MoveToBackground_RemovesTheCard_AndKeepsTheAgentWorking()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha").ConfigureAwait(true);
    AgentCellViewModel caller = Assert.Single(tab.Cells);
    caller.ViewModel.IsBusy = true;

    Result<AgentId> moved = shell.ViewModel.MoveAgentToBackground(caller.RootId);

    Assert.True(moved.IsSuccess, moved.Error?.Message);
    Assert.Empty(tab.Cells);
    AgentSessionViewModel? background = tab.FindDetachedViewModel(caller.RootId);
    Assert.NotNull(background);
    Assert.Same(caller.ViewModel, background);
    Assert.True(background.IsBusy, "moving the card must not stop the agent");
    Assert.Equal(1, tab.WorkingCount);
    Assert.Empty(shell.Host.InterruptedTurnIds);
    Assert.False(shell.ViewModel.RunningAgents().Single(entry => entry.Id == caller.RootId).InCell);
  }

  [Fact]
  public async Task StopAgent_StopsABackgroundAgentById()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha").ConfigureAwait(true);
    AgentCellViewModel caller = Assert.Single(tab.Cells);
    AgentId backgroundId = await LaunchBackgroundAsync(shell, tab, caller, "auditor")
        .ConfigureAwait(true);
    AgentSessionViewModel background = tab.FindDetachedViewModel(backgroundId)!;

    Result<AgentId> stopped = shell.ViewModel.StopAgent(backgroundId);

    Assert.True(stopped.IsSuccess, stopped.Error?.Message);
    await background.WaitForTurnAsync().ConfigureAwait(true);
    Assert.False(background.IsBusy, "the stopped agent's turn is over");
    Assert.NotEmpty(shell.Hosts[1].InterruptedTurnIds);
  }

  /// <summary>A MODEL'S STOP REQUEST reaches a background agent: the request names the agent's id,
  ///     the shell stops it wherever it is shown, and the answer carries the id back.</summary>
  [Fact]
  public async Task StopRequest_StopsABackgroundAgent_AndAnswersWithItsId()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha").ConfigureAwait(true);
    AgentCellViewModel caller = Assert.Single(tab.Cells);
    AgentId backgroundId = await LaunchBackgroundAsync(shell, tab, caller, "auditor")
        .ConfigureAwait(true);
    AgentSessionViewModel background = tab.FindDetachedViewModel(backgroundId)!;

    await shell.ViewModel.HandleSessionRequestAsync(tab,
        new SessionRequestPayload("req-stop", string.Empty)
        {
          StopAgentId = backgroundId.ToString(),
        },
        caller.RootId).ConfigureAwait(true);

    (string requestId, string? sessionId, string? errorCode, string? _) =
        shell.Host.SessionResponses[^1];
    Assert.Equal("req-stop", requestId, StringComparer.Ordinal);
    Assert.Null(errorCode);
    Assert.Equal(backgroundId.ToString(), sessionId, StringComparer.Ordinal);
    await background.WaitForTurnAsync().ConfigureAwait(true);
    Assert.False(background.IsBusy, "the stopped agent's turn is over");
    Assert.NotEmpty(shell.Hosts[1].InterruptedTurnIds);
  }

  /// <summary>A STOP REQUEST FOR AN AGENT THAT IS NOT WORKING is refused with the reason: an
  ///     unknown id is NotFound, and a live but idle agent is NotRunning.</summary>
  [Fact]
  public async Task StopRequest_RefusesAnUnknownOrIdleAgent()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha").ConfigureAwait(true);
    AgentCellViewModel caller = Assert.Single(tab.Cells);

    await shell.ViewModel.HandleSessionRequestAsync(tab,
        new SessionRequestPayload("req-missing", string.Empty)
        {
          StopAgentId = AgentId.NewId().ToString(),
        },
        caller.RootId).ConfigureAwait(true);
    await shell.ViewModel.HandleSessionRequestAsync(tab,
        new SessionRequestPayload("req-idle", string.Empty)
        {
          StopAgentId = caller.RootId.ToString(),
        },
        caller.RootId).ConfigureAwait(true);

    Assert.Equal("NotFound", shell.Host.SessionResponses[^2].ErrorCode);
    Assert.Equal("NotRunning", shell.Host.SessionResponses[^1].ErrorCode);
  }
  /// <summary>A BACKGROUND AGENT'S OWN STOP REQUEST reaches the shell: a model running in the
  ///     background can stop another agent by id, exactly as a model in a cell can.</summary>
  [Fact]
  public async Task StopRequest_FromABackgroundAgent_StopsAnotherAgentById()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha").ConfigureAwait(true);
    AgentCellViewModel caller = Assert.Single(tab.Cells);
    AgentId first = await LaunchBackgroundAsync(shell, tab, caller, "first")
        .ConfigureAwait(true);
    AgentSessionViewModel target = tab.FindDetachedViewModel(first)!;

    // The second background agent's turn raises a stop request for the first.
    SessionRequestPayload stop = new("req-stop", string.Empty)
    {
      StopAgentId = first.ToString(),
    };
    shell.NextHoldOpen.Enqueue(false);
    shell.NextScripts.Enqueue(
    [
        new RootTurnEvent("t", "session-request", System.Text.Json.JsonSerializer.Serialize(stop), 0),
    ]);
    _ = await LaunchBackgroundAsync(shell, tab, caller, "second").ConfigureAwait(true);

    await target.WaitForTurnAsync().ConfigureAwait(true);
    Assert.False(target.IsBusy, "the stopped agent's turn is over");
  }
  [Fact]
  public async Task StopAgent_RefusesAnUnknownId()
  {
    Shell shell = new();
    _ = await shell.OpenAsync(@"C:\work\alpha").ConfigureAwait(true);

    Result<AgentId> stopped = shell.ViewModel.StopAgent(AgentId.NewId());

    Assert.False(stopped.IsSuccess);
    Assert.Equal("NotFound", stopped.Error.Code);
  }
}
