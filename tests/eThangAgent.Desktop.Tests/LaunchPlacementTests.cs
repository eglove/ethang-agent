using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.StateDomain;
using eThangAgent.TestSupport;
using eThangAgent.Transport.ACL;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop.Tests;

/// <summary>Where a launch puts the agent it starts: a cell beside the caller, no cell at all
///     (the background), or in place of the caller's own cell (a context handoff).
///     <para>THE THREE PLACEMENTS ARE READ FROM THE GRID THE USER SEES: a sibling adds a cell
///     and retires nothing, a background agent adds none and rolls its spend into the
///     requesting cell's statusline, and a replacement leaves the successor where the agent
///     that handed off stood.</para></summary>
public class LaunchPlacementTests
{
  /// <summary>The shell under test: every created session resolves its own host channel, so a
  ///     test can tell which host received an answer.</summary>
  private sealed class Shell
  {
    private readonly bool _holdOpen;

    public List<FakeRootTurnChannel> Hosts { get; } = [];

    public FakeRootTurnChannel Host => Hosts[0];

    public MainViewModel ViewModel { get; }

    public Shell(bool holdOpen = false)
    {
      _holdOpen = holdOpen;
      ViewModel = new MainViewModel((root, provider) => Create(root, provider));
    }

    public async Task<AgentTabViewModel> OpenAsync(string root, string provider = "openrouter")
      => (await ViewModel.OpenAgentAsync(root, provider).ConfigureAwait(true)).Value!;

    private Task<Result<AgentSession>> Create(string root, string provider)
    {
      FakeRootTurnChannel host = new([], _holdOpen);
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

  private static SessionRequestPayload Request(string prompt, string workspace, string? placement,
      string? label = null)
      => new("req-" + Guid.NewGuid().ToString("N"), prompt)
      {
        WorkspaceId = workspace,
        Placement = placement,
        Label = label,
      };

  [Fact]
  public async Task BackgroundLaunch_AddsNoCell_AndAnswersWithTheNewAgentsId()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha").ConfigureAwait(true);
    AgentCellViewModel caller = Assert.Single(tab.Cells);
    SessionRequestPayload request = Request("audit the retry path", tab.WorkspaceId!,
        SessionRequestPlacements.Background);

    await shell.ViewModel.HandleSessionRequestAsync(tab, request, caller.RootId).ConfigureAwait(true);

    // ONE CELL: a background agent has no card, and the caller keeps its own.
    Assert.Same(caller, Assert.Single(tab.Cells));
    (string requestId, string? sessionId, string? errorCode, string? _) =
        Assert.Single(shell.Host.SessionResponses);
    Assert.Equal(request.RequestId, requestId, StringComparer.Ordinal);
    Assert.Null(errorCode);
    Assert.NotNull(sessionId);
    Assert.NotEqual(caller.RootId.ToString(), sessionId, StringComparer.Ordinal);
  }

  [Fact]
  public async Task BackgroundLaunch_NamingAnotherWorkspace_IsRefused_AndStartsNothing()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha").ConfigureAwait(true);

    await shell.ViewModel.HandleSessionRequestAsync(tab,
        Request("go", "some-other-workspace", SessionRequestPlacements.Background))
        .ConfigureAwait(true);

    (string _, string? sessionId, string? errorCode, string? message) =
        Assert.Single(shell.Host.SessionResponses);
    Assert.Null(sessionId);
    Assert.Equal("SessionRequestWrongWorkspace", errorCode);
    Assert.False(string.IsNullOrEmpty(message));
    _ = Assert.Single(tab.Cells);
  }

  /// <summary>THE SPEND ROLLS UP: a background agent's calls land in the requesting cell's
  ///     statusline, and the model that statusline names does not move.</summary>
  [Fact]
  public async Task BackgroundLaunch_RollsItsSpendIntoTheRequestingCellsStatusline()
  {
    Shell shell = new(holdOpen: true);
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha").ConfigureAwait(true);
    AgentCellViewModel caller = Assert.Single(tab.Cells);
    caller.ViewModel.Status.ModelId = "caller/model";

    await shell.ViewModel.HandleSessionRequestAsync(tab,
        Request("audit the retry path", tab.WorkspaceId!, SessionRequestPlacements.Background),
        caller.RootId).ConfigureAwait(true);

    (string _, string? sessionId, string? errorCode, string? _) =
        Assert.Single(shell.Host.SessionResponses);
    Assert.Null(errorCode);
    AgentSessionViewModel background = tab.FindDetachedViewModel(new AgentId(Guid.Parse(sessionId!)))!;
    Assert.NotNull(background);
    background.Status.AddUsage(new UsageRow("main_loop", "background/model", "openrouter",
        "ws-alpha", 1000, 100, 900, null, 0.000002m, 0.0000002m, 0.000004m,
        ServedModelId: "background/model"));

    Assert.Equal("~$0.0008", caller.ViewModel.Status.CostDisplay);
    Assert.Equal("caller/model", caller.ViewModel.Status.ModelId);
    Assert.Contains("includes background agents", caller.ViewModel.Status.CostBreakdownText,
        StringComparison.Ordinal);

    // Release the held turn so the background session settles and the test leaves nothing
    // running behind it.
    background.RequestStop();
    await background.WaitForTurnAsync().WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
  }

  /// <summary>A HANDOFF REPLACES THE CELL: one cell remains, it is the successor, and it
  ///     stands where the agent that handed off stood.</summary>
  [Fact]
  public async Task ReplaceLaunch_TakesTheCallersPlace_AndRemovesTheOldCard()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha").ConfigureAwait(true);
    AgentCellViewModel caller = Assert.Single(tab.Cells);
    caller.ViewModel.Transcript.AddUser("the work that was handed off");

    await shell.ViewModel.HandleSessionRequestAsync(tab,
        Request("continue the migration", tab.WorkspaceId!, SessionRequestPlacements.Replace),
        caller.RootId).ConfigureAwait(true);

    AgentCellViewModel successor = Assert.Single(tab.Cells);
    Assert.NotEqual(caller.RootId, successor.RootId);
    Assert.DoesNotContain(caller, tab.Cells);
    // THE SCREEN RESETS ON THE SUCCESSOR: its transcript is its own first turn, not the
    // handed-off conversation.
    Assert.NotEqual("the work that was handed off",
        successor.ViewModel.Transcript.Entries.OfType<UserMessageEntry>().FirstOrDefault()?.Text);
  }

  [Fact]
  public async Task ReplaceLaunch_LeavesTheOtherCellsWhereTheyAre()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha").ConfigureAwait(true);
    AgentCellViewModel caller = tab.Cells[0];
    Result<AgentCellViewModel> added = await shell.ViewModel.AddCellAsync(tab, prompt: null)
        .ConfigureAwait(true);
    Assert.True(added.IsSuccess, added.Error?.Message);
    AgentCellViewModel other = added.Value;

    await shell.ViewModel.HandleSessionRequestAsync(tab,
        Request("continue the migration", tab.WorkspaceId!, SessionRequestPlacements.Replace),
        caller.RootId).ConfigureAwait(true);

    Assert.Equal(2, tab.Cells.Count);
    Assert.NotEqual(caller.RootId, tab.Cells[0].RootId);
    Assert.Same(other, tab.Cells[1]);
  }

  /// <summary>THE CONTROL: a chain launch names no placement, and it keeps the card of the
  ///     session it continues - the grid is the record of what ran.</summary>
  [Fact]
  public async Task ChainLaunch_WithNoPlacement_KeepsTheOldCard()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha").ConfigureAwait(true);
    AgentCellViewModel caller = Assert.Single(tab.Cells);

    await shell.ViewModel.HandleSessionRequestAsync(tab,
        Request("step two", tab.WorkspaceId!, placement: null), caller.RootId).ConfigureAwait(true);

    Assert.Equal(2, tab.Cells.Count);
    Assert.Same(caller, tab.Cells[0]);
    Assert.True(caller.IsFinished);
  }

  [Fact]
  public async Task Launch_NamingAPlacementThisBuildDoesNotKnow_IsRefused_AndStartsNothing()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha").ConfigureAwait(true);

    await shell.ViewModel.HandleSessionRequestAsync(tab,
        Request("go", tab.WorkspaceId!, "teleport")).ConfigureAwait(true);

    (string _, string? sessionId, string? errorCode, string? message) =
        Assert.Single(shell.Host.SessionResponses);
    Assert.Null(sessionId);
    Assert.Equal("SessionRequestUnknownPlacement", errorCode);
    Assert.False(string.IsNullOrEmpty(message));
    _ = Assert.Single(tab.Cells);
  }
}
