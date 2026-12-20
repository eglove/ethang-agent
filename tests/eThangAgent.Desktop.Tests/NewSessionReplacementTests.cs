using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop.Tests;

/// <summary>Starting a new session in a tab APPENDS a cell (issue #332): the new agent gets its
///     own card, the agent it supersedes keeps its card and its transcript, and the old session
///     closes gracefully so the Sessions dialog can still resume it.
/// <para>Two entry points share one core: the user's /new command
///     (<see cref="MainViewModel.StartNewSessionAsync"/>) and the host's session-request
///     (a chain launch or a model's own launch,
///     <see cref="MainViewModel.HandleSessionRequestAsync"/>). The host BLOCKS on the answer,
///     so every request must be answered exactly once — with the new session's id, or with a
///     typed refusal.</para>
/// <para>Session creation is faked at the factory seam; the real factory's seeded create is
///     covered in Composition tests.</para></summary>
public class NewSessionReplacementTests
{
  /// <summary>A session whose container is never disposed (no ServiceProvider) — tests that
  ///     replace tabs must not touch Services. Built via a throwaway ServiceCollection so
  ///     DisposeAsync stays legal.</summary>
  private static AgentSession FakeSession(string root, string provider = "openrouter",
      IRootTurnChannel? channel = null)
  {
    IServiceCollection registrations = new ServiceCollection()
        .AddSingleton<IAgentStore>(new TestFixtures.StubStore());
    if (channel is not null)
    {
      _ = registrations.AddSingleton(channel);
    }

    ServiceProvider services = registrations.BuildServiceProvider();
    return new AgentSession(
        services,
        AgentId.NewId(),
        new Conversation(),
        Handler: null!,
        Lifecycle: new RootSessionLifecycle(new TestFixtures.StubStore()),
        Model: ModelConfig.Create("test/model", 128, 0.1f, 8192).Value!,
        WorkspaceRoot: root,
        ProviderName: provider,
        Inbox: new BoundedAgentMailbox(),
        ChildRuntime: new TestFixtures.StubAgentRuntime(),
        Preferences: null);
  }

  /// <summary>The shell under test plus what it was asked to create: every creation call is
  ///     recorded so a test can assert the seed and the (workspace, provider) pair that were
  ///     actually used. <see cref="FailFromCall"/> makes creation fail from that call onward
  ///     (1-based), which is how a replacement's failure is exercised without a second shell.</summary>
  private sealed class Shell
  {
    public List<(string Root, string Provider, IReadOnlyList<Message>? Seed)> Created { get; } = [];

    /// <summary>The checkout each creation was told to work in, in call order: null is the
    ///     workspace itself, which is every launch but a group member's.</summary>
    public List<string?> Anchors { get; } = [];

    /// <summary>Creation calls from this index onward (0-based) fail.</summary>
    public int? FailFromCall { get; set; }

    /// <summary>The host every created session talks to, so a fired first turn streams from
    ///     a fake host instead of reaching the (absent) in-process handler.</summary>
    public FakeRootTurnChannel Host { get; } = new(["ok"], holdOpen: false);

    public MainViewModel ViewModel { get; }

    public Shell()
    {
      ViewModel = new MainViewModel(
          (root, provider) => Create(root, provider, seed: null),
          new MainViewModelOptions
          {
            SeededSessionCreator = (root, provider, seed, anchorRoot) =>
                Create(root, provider, seed, anchorRoot),
            UiMarshal = action => action(),
          });
    }

    private Task<Result<AgentSession>> Create(string root, string provider, IReadOnlyList<Message>? seed,
        string? anchorRoot = null)
    {
      Created.Add((root, provider, seed));
      Anchors.Add(anchorRoot);
      return Task.FromResult(FailFromCall is { } from && Created.Count > from
          ? Result.Failure<AgentSession>(new DomainError("HostUnavailable", "no host"))
          : Result.Success(FakeSession(root, provider, Host)));
    }

    public async Task<AgentTabViewModel> OpenAsync(string root, string provider = "openrouter")
      => (await ViewModel.OpenAgentAsync(root, provider).ConfigureAwait(true)).Value!;
  }

  /// <summary>ISSUE #332 CHANGED THIS CONTRACT. #307's grid appended a cell for a chain step
  ///     but still SWAPPED the primary cell for a handoff and for `/new`, so a tab that
  ///     restarted its conversation lost the one it had. Every route appends now: the old
  ///     agent keeps its card as a finished record, and the new one arrives beside it.
  ///     <para>WHAT DOES NOT CHANGE: the STRIP. Two tabs stay two tabs, in order, and the
  ///     selection does not move - a new cell never steals the view (D2).</para></summary>
  [Fact]
  public async Task StartNewSession_AppendsACell_AndTheTabSurvives()
  {
    Shell shell = new();
    AgentTabViewModel alpha = await shell.OpenAsync(@"C:\work\alpha");
    AgentTabViewModel beta = await shell.OpenAsync(@"C:\work\beta");
    AgentId retired = beta.Container.RootId;
    AgentCellViewModel original = Assert.Single(beta.Cells);

    Result<AgentTabViewModel> started = await shell.ViewModel.StartNewSessionAsync(beta, "keep going", seed: null);

    Assert.True(started.IsSuccess, started.Error?.Message);
    // The STRIP is unchanged: two tabs, in the same order, and the SAME tab object.
    Assert.Equal(2, shell.ViewModel.Tabs.Count);
    Assert.Same(alpha, shell.ViewModel.Tabs[0]);
    Assert.Same(beta, shell.ViewModel.Tabs[1]);
    Assert.Same(beta, started.Value);
    Assert.Same(beta, shell.ViewModel.SelectedTab);
    // THE CARD THE USER WAS READING IS STILL THERE, in cell zero, and still live.
    Assert.Equal(2, beta.Cells.Count);
    Assert.Same(original, beta.Cells[0]);
    Assert.Equal(retired, original.RootId);
    Assert.False(original.IsFinished);
    Assert.NotNull(original.Container);
    Assert.False(original.ViewModel.IsRetired);
    // The new agent is the LAST cell, and the tab's live session is still the one it was.
    Assert.NotEqual(retired, beta.Cells[1].RootId);
    Assert.Same(original.ViewModel, beta.ViewModel);
  }

  [Fact]
  public async Task StartNewSession_NewSessionHasADifferentId_AndTheSameWorkspace()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha");
    AgentId before = tab.Container.RootId;

    Result<AgentTabViewModel> started = await shell.ViewModel.StartNewSessionAsync(tab, "go", seed: null);

    Assert.True(started.IsSuccess, started.Error?.Message);
    AgentCellViewModel newest = tab.Cells[^1];
    Assert.NotEqual(before, newest.RootId);
    Assert.Equal(@"C:\work\alpha", newest.Container!.WorkspaceRoot, StringComparer.OrdinalIgnoreCase);
    // The new card's status bar names the NEW session.
    Assert.Equal(newest.RootId.ToString()[..8], newest.ViewModel.SessionIdShort);
  }

  /// <summary>The card the user was reading keeps what it ran: its transcript is still there
  ///     after the new agent arrives beside it.
  ///     <para>THE ENTRIES ARE THE ASSERTION, not a flag: a card that keeps its outline while
  ///     rendering an empty transcript is exactly the 'work is unreachable' failure this guards,
  ///     and a flag would have been green through it.</para></summary>
  [Fact]
  public async Task StartNewSession_KeepsTheOldCardsTranscript()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha");
    AgentCellViewModel original = Assert.Single(tab.Cells);
    original.ViewModel.Transcript.AddUser("the question I asked the first agent");
    original.ViewModel.Transcript.AppendAssistantDelta("and the answer it gave");

    Result<AgentTabViewModel> started = await shell.ViewModel.StartNewSessionAsync(tab, "go", seed: null);

    Assert.True(started.IsSuccess, started.Error?.Message);
    Assert.Equal("the question I asked the first agent",
        Assert.Single(original.ViewModel.Transcript.Entries.OfType<UserMessageEntry>()).Text);
    Assert.Contains("and the answer it gave", original.ViewModel.Transcript.AssistantText,
        StringComparison.Ordinal);
  }

  /// <summary>A TURN IN FLIGHT IS NO LONGER A REFUSAL: /new retires nothing, so the turn the
  ///     old chat is running keeps running while the new agent starts beside it.</summary>
  [Fact]
  public async Task StartNewSession_WhileATurnRuns_StartsTheNewAgent_AndLeavesTheTurnAlone()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha");
    AgentCellViewModel original = Assert.Single(tab.Cells);
    original.ViewModel.IsBusy = true;

    Result<AgentTabViewModel> started = await shell.ViewModel.StartNewSessionAsync(tab, "go", seed: null);

    Assert.True(started.IsSuccess, started.Error?.Message);
    Assert.Equal(2, tab.Cells.Count);
    Assert.True(original.ViewModel.IsBusy);
    Assert.NotNull(original.Container);
    Assert.Equal(2, shell.Created.Count);
  }

  /// <summary>/new starts the new agent BESIDE the one that asked: the chat the user was in
  ///     keeps its session, its host, and its input, so the next message typed there runs a
  ///     turn of its own.</summary>
  [Fact]
  public async Task StartNewSession_LeavesTheOldChatUsable()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha");
    AgentCellViewModel original = Assert.Single(tab.Cells);

    Result<AgentTabViewModel> started = await shell.ViewModel.StartNewSessionAsync(tab, "go", seed: null);
    Assert.True(started.IsSuccess, started.Error?.Message);

    await original.ViewModel.SubmitAsync("still here").ConfigureAwait(true);

    Assert.False(original.ViewModel.IsRetired);
    Assert.NotNull(original.Container);
    Assert.Equal("still here", shell.Host.LastRequest!.Input, StringComparer.Ordinal);
  }

  [Fact]
  public async Task StartNewSession_ForAClosedTab_IsRefused_AndCreatesNothing()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha");
    await shell.ViewModel.CloseTabAsync(tab);

    Result<AgentTabViewModel> started = await shell.ViewModel.StartNewSessionAsync(tab, "go", seed: null);

    Assert.False(started.IsSuccess);
    Assert.Equal("TabClosed", started.Error.Code);
    Assert.Empty(shell.ViewModel.Tabs);
    _ = Assert.Single(shell.Created);
  }

  [Fact]
  public async Task StartNewSession_WithASeededBrief_SeedsTheNewConversation()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha");
    Message brief = new(Role.System, "[chain brief] step 1: do the work", DateTimeOffset.UtcNow,
        IsSummary: true);

    Result<AgentTabViewModel> started =
        await shell.ViewModel.StartNewSessionAsync(tab, prompt: null, seed: [brief]);

    Assert.True(started.IsSuccess, started.Error?.Message);
    (string _, string _, IReadOnlyList<Message>? seed) = shell.Created[^1];
    Message seeded = Assert.Single(seed!);
    // A summary message, not user voice: the model must read it as harness context.
    Assert.True(seeded.IsSummary);
    Assert.Equal(Role.System, seeded.Role);
    Assert.Equal(brief.Content, seeded.Content);
  }

  [Fact]
  public async Task StartNewSession_WithoutASeededCreator_RefusesASeed_RatherThanDroppingIt()
  {
    // A host that supplied only the plain creation delegate has no store to seed. Silently
    // launching a seedless session would lose the brief the launch exists to carry.
    MainViewModel vm = new((root, provider) =>
        Task.FromResult(Result.Success(FakeSession(root, provider))));
    AgentTabViewModel tab = (await vm.OpenAgentAsync(@"C:\work\alpha", "openrouter")).Value!;

    Result<AgentTabViewModel> started = await vm.StartNewSessionAsync(tab, prompt: null,
        seed: [new Message(Role.System, "the brief", DateTimeOffset.UtcNow, IsSummary: true)]);

    Assert.False(started.IsSuccess);
    Assert.Equal("SeedUnsupported", started.Error.Code);
    Assert.Same(tab, Assert.Single(vm.Tabs));
  }

  [Fact]
  public async Task StartNewSession_PlainLaunch_CreatesWithNoSeed()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha");

    _ = await shell.ViewModel.StartNewSessionAsync(tab, "a fresh start", seed: null);

    (string _, string _, IReadOnlyList<Message>? seed) = shell.Created[^1];
    Assert.Null(seed);
  }

  [Fact]
  public async Task SlashNewCommand_ReachesTheShell_AndAppendsACell()
  {
    // The user-facing path end to end: /new <prompt> resolves BEFORE the skill lookup
    // (issue #234) and reaches the shell's start, which fires the prompt as the new
    // session's first turn.
    // Issue #332: the CELL is APPENDED and the TAB survives, so the tab object is the same
    // one, the cell the user was in is still there, and a new one arrived beside it.
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha").ConfigureAwait(true);
    AgentId retired = tab.Container.RootId;
    AgentCellViewModel original = Assert.Single(tab.Cells);

    await tab.ViewModel.SubmitAsync("/new explore the auth module").ConfigureAwait(true);

    Assert.Equal(2, shell.Created.Count);
    Assert.Same(tab, Assert.Single(shell.ViewModel.Tabs));
    Assert.Equal(2, tab.Cells.Count);
    Assert.Same(original, tab.Cells[0]);
    Assert.Equal(retired, tab.Cells[0].RootId);
    Assert.False(original.IsFinished);
    Assert.NotNull(original.Container);
    Assert.NotEqual(retired, tab.Cells[^1].RootId);
    // The prompt became the new session's FIRST TURN — the host received it, not the
    // in-process runner.
    Assert.Equal("explore the auth module", shell.Host.LastRequest!.Input, StringComparer.Ordinal);
  }

  [Fact]
  public async Task SlashNewCommand_WithNoPrompt_IsRefusedByTheViewModel_AndCreatesNothing()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\alpha").ConfigureAwait(true);

    await tab.ViewModel.SubmitAsync("/new").ConfigureAwait(true);

    _ = Assert.Single(shell.Created); // only the original open
    Assert.Same(tab, Assert.Single(shell.ViewModel.Tabs));
    Assert.Contains(tab.ViewModel.Transcript.Notices(),
        n => n.Contains("/new <prompt>", StringComparison.Ordinal));
  }

  [Fact]
  public async Task StartNewSession_FactoryFailure_IsSurfaced_AndTheTabSurvives()
  {
    Shell shell = new();
    AgentTabViewModel tab = await shell.OpenAsync(@"C:\work\ok");
    shell.FailFromCall = 1; // the replacement's creation fails; the original open succeeded

    Result<AgentTabViewModel> started = await shell.ViewModel.StartNewSessionAsync(tab, "go", seed: null);

    Assert.False(started.IsSuccess);
    Assert.Equal("HostUnavailable", started.Error.Code);
    // A failed launch must never cost the user the tab they were reading.
    Assert.Same(tab, Assert.Single(shell.ViewModel.Tabs));
  }
}
