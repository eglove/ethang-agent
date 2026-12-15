using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.StateDomain;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain;
using eThangAgent.ToolDomain.Mcp;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop.Tests;

/// <summary>The shell a workspace opens on, before any agent exists: the top strip carries the
///     workspace's views, the rail carries Model Settings and MCP Servers, and both dialogs
///     read the workspace's own services rather than an agent's session.</summary>
[Trait("Category", "Process")]
public class WorkspaceShellAtLoadTests
{
  private const string Root = @"C:\work\alpha";

  [AvaloniaFact]
  public void AWorkspace_ShowsTheStripAndRailEntries_BeforeAnyAgentIsOpen()
  {
    MainViewModel shell = CreateBoundShell();
    MainWindow window = new(shell) { Width = 1400, Height = 800 };
    window.Show();
    Dispatcher.UIThread.RunJobs();

    Assert.Empty(shell.Tabs);
    WorkbenchViewModel workbench = shell.Workbench ?? throw new InvalidOperationException("no workbench");
    ItemsControl strip = window.GetVisualDescendants().OfType<ItemsControl>()
        .First(c => c.Name == "WorkspaceTabStrip");
    Assert.True(strip.IsEffectivelyVisible, "the strip must render before any agent is open");
    Assert.Equal(workbench.Tabs.Count, strip.ItemCount);
    Assert.True(window.GetControl<Button>("ModelSettingsMenuItem").IsEffectivelyVisible);
    Assert.True(window.GetControl<Button>("McpServersMenuItem").IsEffectivelyVisible);
    Assert.True(window.GetControl<Button>("ModelSettingsMenuItem").IsEffectivelyEnabled);
    Assert.True(window.GetControl<Button>("McpServersMenuItem").IsEffectivelyEnabled);
    window.Close();
  }

  [AvaloniaFact]
  public void AWorkspace_ShowsTheEmptyPrompt_OnTheAgentsView()
  {
    MainViewModel shell = CreateBoundShell();
    MainWindow window = new(shell) { Width = 1400, Height = 800 };
    window.Show();
    Dispatcher.UIThread.RunJobs();

    WorkbenchViewModel workbench = shell.Workbench ?? throw new InvalidOperationException("no workbench");
    Assert.Equal(WorkspaceView.Agents, workbench.SelectedView);
    StackPanel empty = window.GetVisualDescendants().OfType<StackPanel>()
        .First(p => p.Name == "EmptyState");
    Assert.True(empty.IsEffectivelyVisible, "the empty prompt is what the agents view shows");
    Assert.Contains("No agent is open", shell.EmptyStateText, StringComparison.Ordinal);
    window.Close();
  }

  [AvaloniaFact]
  public void ClickingGit_BeforeAnyAgent_ShowsTheGitPane()
  {
    MainViewModel shell = CreateBoundShell();
    MainWindow window = new(shell) { Width = 1400, Height = 800 };
    window.Show();
    Dispatcher.UIThread.RunJobs();

    Button git = window.GetVisualDescendants().OfType<Button>()
        .First(b => b.Tag is WorkspaceView.Git);
    git.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Dispatcher.UIThread.RunJobs();

    Assert.Equal(WorkspaceView.Git, shell.Workbench?.SelectedView);
    ItemsControl changes = window.GetVisualDescendants().OfType<ItemsControl>()
        .First(c => c.Name == "GitChangeGroups");
    Assert.True(changes.IsEffectivelyVisible, "the git pane must render before any agent is open");
    StackPanel empty = window.GetVisualDescendants().OfType<StackPanel>()
        .First(p => p.Name == "EmptyState");
    Assert.False(empty.IsEffectivelyVisible, "the agents prompt must not render beside another view");
    window.Close();
  }

  [Fact]
  public async Task ModelSettings_Opens_OnTheWorkspacesStoredPreferences_BeforeAnyAgent()
  {
    FakePreferenceStore preferences = new();
    preferences.Stored[$"effort_choice:openrouter:{Root}"] = "High";
    preferences.Stored[$"sampling_prefs:openrouter:{Root}"] =
        /*lang=json,strict*/ "{\"temperature\":\"0.25\"}";
    MainViewModel shell = CreateBoundShell(preferences);

    ModelSettingsTarget? target = await shell.PrepareModelSettingsAsync();

    Assert.NotNull(target);
    Assert.Equal("openrouter", target.ProviderName);
    Assert.Equal(ReasoningEffort.High, target.Preferences.ReasoningEffort);
    Assert.Equal(0.25f, target.Preferences.Temperature);
    Assert.Equal("0.25", target.StoredKnobs!["temperature"]);
  }

  [Fact]
  public async Task ModelSettings_Save_BeforeAnyAgent_Persists_TheWorkspacePreferences()
  {
    FakePreferenceStore preferences = new();
    MainViewModel shell = CreateBoundShell(preferences);
    ModelSettingsTarget target = (await shell.PrepareModelSettingsAsync())!;
    target.Preferences.Temperature = 0.4f;

    await shell.ApplySamplingSettingsAsync(new ModelSettingsSnapshot(
        target.Preferences,
        new Dictionary<string, string> { ["temperature"] = "0.4" },
        ProviderSettingsJson: null));

    Assert.Equal(
        /*lang=json,strict*/ "{\"temperature\":\"0.4\"}",
        preferences.Stored[$"sampling_prefs:openrouter:{Root}"]);
    IReadOnlyDictionary<string, string>? reloaded = await shell.ReadSamplingPrefsForSelectedTabAsync();
    Assert.Equal("0.4", reloaded!["temperature"]);
  }

  [Fact]
  public void McpServers_Exposes_TheWorkspacesSeams_BeforeAnyAgent()
  {
    FakeMcpStore store = new();
    FakeMcpAccess access = new(store);
    MainViewModel shell = CreateBoundShell(workspaceServices: WorkspaceServicesFor(store, access));

    Assert.NotNull(shell.SelectedMcpServersLoader);
    (IMcpServerStore Store, IMcpServerAccess Access, string WorkspaceId) = shell.SelectedMcpServersLoader();
    Assert.Same(store, Store);
    Assert.Same(access, Access);
    Assert.Equal(WorkspaceIdentity.For(Root), WorkspaceId);

    McpServersViewModel dialog = new(Store, Access, WorkspaceId);
    dialog.BeginAdd();
    dialog.FormJson = /*lang=json,strict*/ "{\"server\":\"saved\",\"command\":\"npx saved\"}";
    dialog.SaveCommand.Execute(null);
    Assert.Equal("saved", Assert.Single(store.Rows).Name);
  }

  [Fact]
  public async Task Opening_An_Agent_Adopts_TheSessionWorkbench_And_Closing_Restores_TheWorkspaceOne()
  {
    MainViewModel shell = CreateBoundShell(factory: (root, provider) => FakeSession(root, provider));
    WorkbenchViewModel workspaceWorkbench = shell.Workbench!;
    workspaceWorkbench.Select(WorkspaceView.Git);

    AgentTabViewModel tab = (await shell.OpenAgentAsync(Root, "openrouter")).Value!;

    Assert.NotNull(shell.Workbench);
    Assert.NotSame(workspaceWorkbench, shell.Workbench);
    Assert.Equal(WorkspaceView.Git, shell.Workbench.SelectedView);

    await shell.CloseTabAsync(tab);

    // THE WORKSPACE'S OWN VIEWS COME BACK, on the view the reader was looking at. The
    // instance is the same one the window started with: a workbench is not rebuilt to be
    // returned to, and the one a closed tab owned is gone with that tab.
    Assert.NotNull(shell.Workbench);
    Assert.Same(workspaceWorkbench, shell.Workbench);
    Assert.Equal(WorkspaceView.Git, shell.Workbench.SelectedView);
  }

  private static MainViewModel CreateBoundShell(FakePreferenceStore? preferences = null,
      Func<string, string, AgentSession>? factory = null,
      WorkspaceServices? workspaceServices = null)
  {
    Task<Result<AgentSession>> Create(string root, string provider) =>
        factory is null
            ? Task.FromResult(Result.Failure<AgentSession>(new DomainError("NoFactory", "unused")))
            : Task.FromResult(Result.Success(factory(root, provider)));
    return new MainViewModel(Create, new MainViewModelOptions
    {
      WorkspaceRoot = Root,
      Preferences = preferences,
      WorkspaceServicesFactory = workspaceServices is null ? null : _ => workspaceServices,
    });
  }

  private static WorkspaceServices WorkspaceServicesFor(FakeMcpStore store, FakeMcpAccess access)
  {
    ServiceProvider provider = new ServiceCollection()
        .AddSingleton<IMcpServerStore>(store)
        .AddSingleton<IMcpServerAccess>(access)
        .AddSingleton<IWorkspaceContext>(FixedWorkspaceContext.ForPath(Root))
        .BuildServiceProvider();
    return new WorkspaceServices(provider, WorkspaceIdentity.For(Root), Root);
  }

  private static AgentSession FakeSession(string root, string provider)
  {
    ServiceProvider services = new ServiceCollection()
        .AddSingleton(new TestFixtures.StubStore())
        .BuildServiceProvider();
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
        Preferences: new SessionModelPreferences());
  }

  private sealed class FakePreferenceStore : IAppPreferenceStore
  {
    public Dictionary<string, string> Stored { get; } = [];

    public Task<string?> GetAsync(string key, CancellationToken ct = default)
        => Task.FromResult(Stored.TryGetValue(key, out string? value) ? value : null);

    public Task<bool> SetAsync(string key, string value, CancellationToken ct = default)
    {
      Stored[key] = value;
      return Task.FromResult(true);
    }

    public Task<bool> DeleteAsync(string key, CancellationToken ct = default)
        => Task.FromResult(Stored.Remove(key));
  }

  private sealed class FakeMcpStore : IMcpServerStore
  {
    public List<McpServerConfig> Rows { get; } = [];

    public Task<Result<IReadOnlyList<McpServerConfig>>> ListAsync(string workspaceId, CancellationToken ct = default)
        => Task.FromResult(Result.Success<IReadOnlyList<McpServerConfig>>([.. Rows]));

    public Task<Result<McpServerConfig>> GetAsync(int id, string workspaceId, CancellationToken ct = default)
        => Task.FromResult(Rows.FirstOrDefault(r => r.Id == id) is { } row
            ? Result.Success(row)
            : Result.Failure<McpServerConfig>(new DomainError("McpServerNotFound", "no")));

    public Task<Result<McpServerConfig>> AddAsync(McpServerConfig server, CancellationToken ct = default)
    {
      McpServerConfig stored = server with { Id = Rows.Count + 1 };
      Rows.Add(stored);
      return Task.FromResult(Result.Success(stored));
    }

    public Task<Result<McpServerConfig>> UpdateAsync(McpServerConfig server, CancellationToken ct = default)
        => Task.FromResult(Result.Success(server));

    public Task<Result<bool>> DeleteAsync(int id, string workspaceId, CancellationToken ct = default)
        => Task.FromResult(Result.Success(true));

    public Task<Result<McpOAuthTokens>> SaveTokensAsync(int serverId, McpOAuthTokens tokens, CancellationToken ct = default)
        => Task.FromResult(Result.Success(tokens));

    public Task<Result<bool>> AppendDecisionAsync(int serverId, string decision, string? detail, CancellationToken ct = default)
        => Task.FromResult(Result.Success(true));

    public Task<Result<IReadOnlyList<McpDecision>>> ListDecisionsAsync(int serverId, int take, CancellationToken ct = default)
        => Task.FromResult(Result.Success<IReadOnlyList<McpDecision>>([]));

    public Task<Result<McpOAuthTokens?>> GetTokensAsync(int serverId, CancellationToken ct = default)
        => Task.FromResult(Result.Success<McpOAuthTokens?>(null));
  }

  private sealed class FakeMcpAccess(IMcpServerStore store) : IMcpServerAccess
  {
    public Task<McpOutcome> ExecuteAsync(McpCommand command, CancellationToken ct = default)
    {
      if (command is McpCommand.ListServers)
      {
        Result<IReadOnlyList<McpServerConfig>> configs =
            store.ListAsync(WorkspaceIdentity.For(Root), CancellationToken.None).GetAwaiter().GetResult();
        McpServerStatus[] statuses = [.. (configs.Value ?? []).Select(c => new McpServerStatus(
            c.Name, c.ApprovalState, c.Transport, c.CommandOrUrl,
            McpConnectionState.NotConnected, [], null, null))];
        return Task.FromResult<McpOutcome>(new McpOutcome.Status(statuses));
      }

      return Task.FromResult<McpOutcome>(new McpOutcome.Failure("InvalidAction", "unused"));
    }
  }
}
