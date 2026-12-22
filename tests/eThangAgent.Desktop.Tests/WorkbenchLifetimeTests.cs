using eThangAgent.AgentDomain;
using eThangAgent.AgentInfrastructure;
using eThangAgent.Composition;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop.Tests;

/// <summary>The window's workbench is the one the SELECTED tab owns, and it is alive: a tab
///     that closes takes only its own workbench with it.
///     <para>THE SYMPTOM THESE GUARD: a window left holding a DISPOSED workbench renders every
///     harness tab at its constructor default - 'no workflows', 'no ledgers', an empty git
///     pane - and never updates again until the app restarts, because every refresh returns
///     early once the view is disposed.</para></summary>
public class WorkbenchLifetimeTests
{
  private const string Root = @"C:\work\alpha";

  private static MainViewModel CreateShell()
  {
    static Task<Result<AgentSession>> create(string root, string provider) =>
        Task.FromResult(Result.Success(Session(root, provider)));
    return new MainViewModel(create, new MainViewModelOptions
    {
      WorkspaceRoot = Root,
      UiMarshal = action => action(),
    });
  }

  /// <summary>A shell bound to a workspace whose own services answer the rail, over a session
  ///     factory the test drives.</summary>
  private static MainViewModel CreateShell(WorkspaceServices workspace,
      Func<string, string, AgentSession> createSession) =>
      new((root, provider) => Task.FromResult(Result.Success(createSession(root, provider))),
          new MainViewModelOptions
          {
            WorkspaceRoot = Root,
            UiMarshal = action => action(),
            WorkspaceServicesFactory = _ => workspace,
          });

  /// <summary>A session whose container answers the Workflows view with one seeded
  ///     definition, so a live view renders a card and a disposed one renders nothing.</summary>
  private static AgentSession Session(string root, string provider)
  {
    TestFixtures.FakeWorkflowStore workflows = new();
    workflows.Seed(
        WorkflowDefinition.New("demo", "var x = 1;", null, null, null, DateTimeOffset.UtcNow),
        []);
    ServiceProvider services = new ServiceCollection()
        .AddSingleton(new TestFixtures.StubStore())
        .AddSingleton<IWorkflowStore>(workflows)
        .BuildServiceProvider();
    return new AgentSession(
        services,
        AgentId.NewId(),
        new ConversationDomain.Conversation(),
        Handler: null!,
        Lifecycle: new RootSessionLifecycle(new TestFixtures.StubStore()),
        Model: ModelConfig.Create("test/model", 128, 0.1f, 8192).Value!,
        WorkspaceRoot: root,
        ProviderName: provider,
        Inbox: new BoundedAgentMailbox(),
        ChildRuntime: new TestFixtures.StubAgentRuntime(),
        Preferences: null);
  }

  /// <summary>A session whose container carries the git seam the rail would read from it.
  ///     </summary>
  private static AgentSession SessionWith(string root, string provider, string branch,
      IWorkflowRunLiveness? liveness = null, IAgentEvents? events = null)
  {
    IServiceCollection collection = new ServiceCollection()
        .AddSingleton(new TestFixtures.StubStore())
        .AddSingleton<IGitRepositoryAccess>(_ => new DisposableGit(branch));
    if (liveness is not null)
    {
      _ = collection.AddSingleton(liveness);
    }

    if (events is not null)
    {
      _ = collection.AddSingleton(events);
    }

    ServiceProvider services = collection.BuildServiceProvider();
    return new AgentSession(
        services,
        AgentId.NewId(),
        new ConversationDomain.Conversation(),
        Handler: null!,
        Lifecycle: new RootSessionLifecycle(new TestFixtures.StubStore()),
        Model: ModelConfig.Create("test/model", 128, 0.1f, 8192).Value!,
        WorkspaceRoot: root,
        ProviderName: provider,
        Inbox: new BoundedAgentMailbox(),
        ChildRuntime: new TestFixtures.StubAgentRuntime(),
        Preferences: null);
  }

  /// <summary>The workspace's own services, carrying the seams the rail reads.</summary>
  private static WorkspaceServices WorkspaceServicesFor(string branch, IWorkflowStore? workflows = null,
      IAgentEvents? events = null)
  {
    IServiceCollection collection = new ServiceCollection()
        .AddSingleton<IGitRepositoryAccess>(_ => new DisposableGit(branch));
    if (workflows is not null)
    {
      _ = collection.AddSingleton(workflows);
    }

    if (events is not null)
    {
      _ = collection.AddSingleton(events);
    }

    return new WorkspaceServices(collection.BuildServiceProvider(), WorkspaceIdentity.For(Root), Root);
  }

  /// <summary>A git seam that behaves like the real one once its container is disposed: every
  ///     read throws, and the branch it reports says which container it came from.</summary>
  private sealed class DisposableGit(string branch) : IGitRepositoryAccess, IDisposable
  {
    private bool _disposed;

    public void Dispose() => _disposed = true;

    public Task<Result<GitRepositorySnapshot>> GetSnapshotAsync(string repoPath,
        CancellationToken ct = default)
    {
      ObjectDisposedException.ThrowIf(_disposed, this);
      return Task.FromResult(Result.Success(new GitRepositorySnapshot(
          branch, false, null, 0, 0, new GitHeadCommit("10bde14", "init"), [], [], [], [])));
    }

    public Task<Result<string>> GetBranchAsync(string repoPath, CancellationToken ct = default)
    {
      ObjectDisposedException.ThrowIf(_disposed, this);
      return Task.FromResult(Result.Success(branch));
    }

    public Task<Result<GitHistoryPage>> GetHistoryAsync(string repoPath, string? fromSha,
        int take, CancellationToken ct = default)
    {
      ObjectDisposedException.ThrowIf(_disposed, this);
      return Task.FromResult(Result.Success(new GitHistoryPage([], false)));
    }

    public Task<Result<GitCommitDetail>> GetCommitAsync(string repoPath, string sha,
        CancellationToken ct = default)
    {
      ObjectDisposedException.ThrowIf(_disposed, this);
      return Task.FromResult(Result.Failure<GitCommitDetail>(
          new DomainError("GitError", "no commit")));
    }

    public Task<Result<GitFilePatch>> GetWorkingFilePatchAsync(string repoPath,
        GitPatchScope scope, string path, CancellationToken ct = default)
    {
      ObjectDisposedException.ThrowIf(_disposed, this);
      return Task.FromResult(Result.Failure<GitFilePatch>(
          new DomainError("GitError", "no patch")));
    }

    public Task<Result<GitFilePatch>> GetCommitFilePatchAsync(string repoPath, string sha,
        string path, CancellationToken ct = default)
    {
      ObjectDisposedException.ThrowIf(_disposed, this);
      return Task.FromResult(Result.Failure<GitFilePatch>(
          new DomainError("GitError", "no patch")));
    }

    public Task<Result<GitBlame>> GetBlameAsync(
        string repoPath, string path, CancellationToken ct = default)
        => Task.FromResult(Result.Success(new GitBlame([])));

  }

  [Fact]
  public async Task Closing_A_Tab_Leaves_The_Window_On_A_Live_Workbench()
  {
    TestFixtures.FakeWorkflowStore workflows = new();
    workflows.Seed(
        WorkflowDefinition.New("demo", "var x = 1;", null, null, null, DateTimeOffset.UtcNow),
        []);
    MainViewModel vm = CreateShell(WorkspaceServicesFor("workspace-branch", workflows),
        Session);
    _ = await vm.OpenAgentAsync(Root, "openrouter");
    AgentTabViewModel second = (await vm.OpenAgentAsync(Root, "local")).Value!;
    Assert.Equal(2, vm.Tabs.Count);

    await vm.CloseTabAsync(second);

    AgentTabViewModel remaining = Assert.Single(vm.Tabs);
    Assert.Same(remaining.Workbench, vm.Workbench);
    await vm.Workbench!.Workflows.RefreshAsync(CancellationToken.None)
        .WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken);
    Assert.NotEmpty(vm.Workbench.Workflows.Workflows);
  }

  [Fact]
  public async Task Selecting_A_Tab_Shows_That_Tabs_Workbench()
  {
    MainViewModel vm = CreateShell();
    AgentTabViewModel first = (await vm.OpenAgentAsync(Root, "openrouter")).Value!;
    _ = await vm.OpenAgentAsync(Root, "local");

    vm.SelectedTab = first;

    Assert.Same(first.Workbench, vm.Workbench);
  }

  [Fact]
  public async Task A_Tabs_Rail_Reads_The_Workspace_After_The_Session_It_Opened_With_Is_Retired()
  {
    MainViewModel vm = CreateShell(
        WorkspaceServicesFor("workspace-branch"),
        (root, provider) => SessionWith(root, provider, "session-branch"));

    AgentTabViewModel tab = (await vm.OpenAgentAsync(Root, "openrouter")).Value!;
    // '/new': the tab starts a second agent and retires the card it superseded - the session
    // whose container the rail was built over.
    Result<AgentTabViewModel> started = await vm.StartNewSessionAsync(tab, null, null);
    Assert.True(started.IsSuccess, started.IsSuccess ? string.Empty : started.Error.Message);

    await vm.Workbench!.Git.RefreshAsync(CancellationToken.None)
        .WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken);

    Assert.Null(vm.Workbench.Git.EmptyReason);
    Assert.Equal("workspace-branch", vm.Workbench.Git.BranchDisplay);
  }

  [Fact]
  public async Task Saving_Settings_Rebuilds_An_Open_Tabs_Rail()
  {
    int builds = 0;
    MainViewModel vm = new(
        (root, provider) => Task.FromResult(Result.Success(Session(root, provider))),
        new MainViewModelOptions
        {
          WorkspaceRoot = Root,
          UiMarshal = action => action(),
          Settings = new AgentSettings(
              new OpenRouterSettings("sk-or-v1-abc", new Uri("https://openrouter.test")),
              new AgentRunOptions(null, 2)),
          WorkspaceServicesFactory = _ => WorkspaceServicesFor($"workspace-{++builds}"),
        });

    AgentTabViewModel tab = (await vm.OpenAgentAsync(Root, "openrouter")).Value!;
    WorkbenchViewModel replaced = tab.Workbench;
    await replaced.Git.RefreshAsync(CancellationToken.None)
        .WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken);
    Assert.Equal("workspace-1", replaced.Git.BranchDisplay);

    await vm.ApplySettingsAsync(new SettingsUpdate("sk-or-v1-abc", CommitStyle.Conventional))
        .WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken);

    Assert.NotSame(replaced, tab.Workbench);
    Assert.Same(tab.Workbench, vm.Workbench);
    await tab.Workbench.Git.RefreshAsync(CancellationToken.None)
        .WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken);
    Assert.Equal("workspace-2", tab.Workbench.Git.BranchDisplay);

    // The rail that was replaced reads nothing: it went with the services it held.
    await replaced.Git.RefreshAsync(CancellationToken.None)
        .WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken);
    Assert.Null(replaced.Git.EmptyReason);
  }

  [Fact]
  public async Task A_Sessions_Facts_Reach_The_Workspaces_Own_Stream()
  {
    InProcessAgentEvents workspaceEvents = new();
    List<AgentEvent> heard = [];
    _ = workspaceEvents.Subscribe(new EventRecorder(heard));
    InProcessAgentEvents sessionEvents = new();
    MainViewModel vm = CreateShell(
        WorkspaceServicesFor("workspace-branch", events: workspaceEvents),
        (root, provider) => SessionWith(root, provider, "session-branch", events: sessionEvents));

    _ = await vm.OpenAgentAsync(Root, "openrouter");
    sessionEvents.Publish(new StateChangedEvent(AgentId.NewId(), DateTimeOffset.UtcNow, "k", "set"));

    AgentEvent fact = Assert.Single(heard);
    _ = Assert.IsType<StateChangedEvent>(fact);
  }

  [Fact]
  public async Task The_Rails_Liveness_Answers_For_The_Runs_An_Open_Session_Drives()
  {
    TestFixtures.FakeWorkflowStore workflows = new();
    WorkflowDefinition definition = WorkflowDefinition.New(
        "demo", "var x = 1;", null, null, null, DateTimeOffset.UtcNow);
    workflows.Seed(definition, [new WorkflowRun(1, definition.Id, definition.Version,
        WorkflowRunStatus.Running, null, null, null, [])]);
    MainViewModel vm = CreateShell(
        WorkspaceServicesFor("workspace-branch", workflows),
        (root, provider) => SessionWith(root, provider, "session-branch", new DrivenRuns(1)));

    _ = await vm.OpenAgentAsync(Root, "openrouter");
    await vm.Workbench!.Workflows.RefreshAsync(CancellationToken.None)
        .WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken);
    await vm.Workbench.Workflows.SelectAsync(definition.Id, CancellationToken.None)
        .WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken);

    WorkflowRunRowViewModel row = Assert.Single(vm.Workbench.Workflows.Runs);
    Assert.True(row.IsLive);
    Assert.Null(vm.Workbench.Workflows.StalledRun);
  }

  [Fact]
  public async Task Saving_Settings_Keeps_A_Sessions_Facts_Reaching_The_Workspace()
  {
    List<List<AgentEvent>> heardPerBus = [];
    InProcessAgentEvents sessionEvents = new();
    MainViewModel vm = new(
        (root, provider) => Task.FromResult(Result.Success(
            SessionWith(root, provider, "session-branch", events: sessionEvents))),
        new MainViewModelOptions
        {
          WorkspaceRoot = Root,
          UiMarshal = action => action(),
          Settings = new AgentSettings(
              new OpenRouterSettings("sk-or-v1-abc", new Uri("https://openrouter.test")),
              new AgentRunOptions(null, 2)),
          WorkspaceServicesFactory = settings =>
          {
            _ = settings;
            InProcessAgentEvents events = new();
            List<AgentEvent> heard = [];
            _ = events.Subscribe(new EventRecorder(heard));
            heardPerBus.Add(heard);
            return WorkspaceServicesFor("workspace-branch", events: events);
          },
        });

    _ = await vm.OpenAgentAsync(Root, "openrouter");
    sessionEvents.Publish(new StateChangedEvent(AgentId.NewId(), DateTimeOffset.UtcNow, "a", "set"));
    _ = Assert.Single(heardPerBus[0]);

    await vm.ApplySettingsAsync(new SettingsUpdate("sk-or-v1-abc", CommitStyle.Conventional))
        .WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken);
    sessionEvents.Publish(new StateChangedEvent(AgentId.NewId(), DateTimeOffset.UtcNow, "b", "set"));

    // The fact after the save lands on the bus the rail now reads, not the one it left.
    Assert.Equal(2, heardPerBus.Count);
    _ = Assert.Single(heardPerBus[1]);
  }

  /// <summary>A liveness answer for the runs one session container is driving.</summary>
  private sealed class DrivenRuns(params int[] runIds) : IWorkflowRunLiveness
  {
    public bool IsBeingDriven(int runId) => runIds.Contains(runId);

    public IReadOnlyCollection<int> DrivenRunIds() => runIds;
  }

  /// <summary>Records every fact a stream publishes.</summary>
  private sealed class EventRecorder(List<AgentEvent> heard) : IAgentEventSubscriber
  {
    public void OnEvent(AgentEvent evt) => heard.Add(evt);
  }
}
