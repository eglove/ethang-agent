using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using eThangAgent.Agent.Application.Sessions;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain.Mcp;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop.Views;

/// <summary>The main window shell: a thin left icon rail (labels are hover
///     tooltips) plus a tab host with one tab per open agent. The window is bound to ONE
///     workspace for its whole life, so every tab belongs to that folder; 'New Agent' opens
///     another agent in it, each backed by its own isolated session container. The title
///     names the workspace.</summary>
internal partial class MainWindow : Window
{
  private readonly MainViewModel? _vm;

  // Window-close teardown state (issue #274): the first close request cancels itself, runs
  // the app-wide shutdown, then closes for real. These two flags are what keep a re-entrant
  // or repeated close from running the teardown twice or exiting mid-teardown.
  private bool _shutdownRunning;
  private bool _shutdownComplete;

  public MainWindow() => InitializeComponent();

  public MainWindow(MainViewModel vm) : this()
  {
    ArgumentNullException.ThrowIfNull(vm);
    _vm = vm;
    DataContext = vm;
    Title = vm.WindowTitle;

    // The New Agent button opens an agent in the bound workspace through the shell's
    // own command, so no dialog is involved. The Sessions
    // button shows the sessions dialog, its pick flowing through
    // ResumeSessionAsync. The gear button shows the settings modal the same way, and
    // its result flows through ApplySettingsAsync. The Model Settings button shows
    // the selected tab's settings window — model choice, effort, sampling knobs,
    // provider routing — with its save flowing through ApplySamplingSettingsAsync.
    vm.SessionsRequested += async (_, _) => await ShowSessionsDialogAsync();
    vm.SettingsRequested += async (_, _) => await ShowSettingsDialogAsync();
    vm.WorkspaceSettingsRequested += async (_, _) => await ShowWorkspaceSettingsDialogAsync();
    vm.ModelSettingsRequested += async (_, _) => await ShowModelSettingsDialogAsync();
    vm.McpServersRequested += async (_, _) => await ShowMcpServersDialogAsync();
    vm.LanguageServersRequested += async (_, languageId) => await ShowLanguageServersAsync(languageId);
    // The rail's close-workspace entry runs the shell's teardown through its command; the
    // announcement follows the teardown, so a host that reacts to it finds no agent running.
    vm.WorkspaceClosed += (_, _) => CloseWorkspaceRequested?.Invoke(this, EventArgs.Empty);
  }

  /// <summary>Raised when the user asks to close the workspace: every agent is torn down and the
  ///     process stays alive. The window does not close itself - the host decides what to show
  ///     next - so this is an announcement, not a close.</summary>
  public event EventHandler? CloseWorkspaceRequested;

  /// <summary>Selects the workspace view one strip tab names. The view-model starts that view's
  ///     realtime source and stops the one that was showing, so a pane nobody is looking at
  ///     costs nothing.</summary>
  private void OnWorkspaceTabClick(object? sender, RoutedEventArgs e)
  {
    if (sender is Button { Tag: WorkspaceView view } && _vm is { } vm)
    {
      vm.Workbench?.Select(view);
    }
  }

  /// <summary>Shows the Sessions dialog (persisted root sessions, already-open ones
  ///     greyed) and resumes the pick. A cancelled dialog is a no-op. Failures surface
  ///     as a dialog.</summary>
  private async Task ShowSessionsDialogAsync()
  {
    Func<CancellationToken, Task<Result<IReadOnlyList<SessionCatalogEntry>>>>? loader =
        _vm!.SessionCatalogLoader;
    if (loader is null)
    {
      await ShowOpenFailedAsync("The session catalog is unavailable in this host.");
      return;
    }

    SessionsWindow dialog = new(loader, () => _vm.OpenSessionIds);
    AgentId? resumed = await dialog.ShowDialog<AgentId?>(this);
    if (resumed is null)
    {
      return; // user cancelled — no-op
    }

    Result<AgentTabViewModel> result = await _vm.ResumeSessionAsync(resumed.Value);
    if (!result.IsSuccess)
    {
      await ShowOpenFailedAsync(result.Error.Message);
    }
  }

  /// <summary>Shows the settings window on the workspace page over the bound workspace's stored
  ///     lists and persists what it confirms. A cancelled window is a no-op; a refused save is a
  ///     named failure surfaced in a dialog, never an escaping exception.</summary>
  private async Task ShowWorkspaceSettingsDialogAsync() => await ShowSettingsHubDialogAsync(SettingsPage.Workspace);

  /// <summary>Shows the settings window on the model page for the selected agent's live session,
  ///     or the workspace's stored preferences when no agent is open. A cancelled window is a
  ///     no-op; the model snapshot persists through the shell's sampling apply.</summary>
  private async Task ShowModelSettingsDialogAsync() => await ShowSettingsHubDialogAsync(SettingsPage.Model);

  /// <summary>Shows the settings window on <paramref name="page"/>. Both pages are built when the
  ///     host can supply them; a request for a page the host cannot build shows nothing. The
  ///     workspace save is applied after the window confirms; the model save applies through the
  ///     view-model's persist callback.</summary>
  private async Task ShowSettingsHubDialogAsync(SettingsPage page)
  {
    if (_vm is not { } shell)
    {
      return;
    }

    try
    {
      ModelSettingsViewModel? modelVm = await BuildModelSettingsAsync(shell);
      if (page == SettingsPage.Model && modelVm is null)
      {
        return;
      }

      WorkspaceSettingsViewModel? workspaceVm = await BuildWorkspaceSettingsAsync(shell);
      if (page == SettingsPage.Workspace && workspaceVm is null)
      {
        return;
      }

      SettingsHubWindow dialog = new(new SettingsHubViewModel(modelVm, workspaceVm, page));
      SettingsHubResult? result = await dialog.ShowDialog<SettingsHubResult?>(this);
      if (result?.Workspace is { } save)
      {
        await ApplyWorkspaceSaveAsync(shell, save);
      }
    }
    // An async-void handler that faults tears the process down, so a failed save surfaces as a
    // dialog instead of an exception.
#pragma warning disable CA1031, S2486 // Do not catch general exception types
    catch (Exception ex)
#pragma warning restore CA1031, S2486
    {
      await ShowOpenFailedAsync("The settings could not be saved: " + ex.Message);
    }
  }

  /// <summary>The model page over the shell's resolved target, or null when the host composed the
  ///     session without model preferences.</summary>
  private static async Task<ModelSettingsViewModel?> BuildModelSettingsAsync(MainViewModel shell)
      => await shell.PrepareModelSettingsAsync() is not { } target
          ? null
          : new ModelSettingsViewModel(
              target.Preferences,
              target.ProviderName,
              persist: snapshot => _ = shell.ApplySamplingSettingsAsync(snapshot),
              target.StoredKnobs,
              target.ModelSection);

  /// <summary>The workspace page over the bound workspace's stored lists, or null when the shell
  ///     has no bound workspace.</summary>
  private static async Task<WorkspaceSettingsViewModel?> BuildWorkspaceSettingsAsync(MainViewModel shell)
      => shell.WorkspaceRoot is not { } root
          ? null
          : new WorkspaceSettingsViewModel(root,
              await shell.GetWorkspaceSessionFilesAsync(root),
              await shell.GetWorkspaceSkillDirectoriesAsync(root),
              await shell.GetTrustedDirectoriesAsync(root),
              await shell.GetWorkspaceWorkflowDirectoriesAsync(root));

  private async Task ApplyWorkspaceSaveAsync(MainViewModel shell, WorkspaceSettingsSave save)
  {
    Result<bool> applied = await shell.ApplyWorkspaceSettingsAsync(save);
    if (!applied.IsSuccess)
    {
      await ShowOpenFailedAsync(applied.Error.Message);
    }
  }

  /// <summary>Shows the settings modal prefilled with the current key. A cancelled
  ///     dialog is a no-op; a confirmed one applies the settings (persist + factory
  ///     rebind) on the shell.</summary>
  private async Task ShowSettingsDialogAsync()
  {
    SettingsWindow dialog = new(new SettingsValues
    {
      OpenRouterKey = _vm!.ConfiguredOpenRouterKey,
      CloudflareAccountId = _vm.ConfiguredCloudflareAccountId,
      CloudflareApiToken = _vm.ConfiguredCloudflareApiToken,
      CloudflareGatewayId = _vm.ConfiguredCloudflareGatewayId,
      LocalServerBaseUrl = _vm.ConfiguredLocalServerBaseUrl,
      CommitStyle = _vm.ConfiguredCommitStyle,
      WorkspaceRoot = _vm.SelectedTab?.Container.WorkspaceRoot,
      MaxConcurrentAgentsText = _vm.ConfiguredMaxConcurrentAgents,
      DefaultModelText = _vm.ConfiguredDefaultModel,
      RootTurnIdleText = _vm.ConfiguredRootTurnIdle,
      WatchdogTickText = _vm.ConfiguredWatchdogTick,
      WatchdogIdleText = _vm.ConfiguredWatchdogIdle,
      WatchdogWrapUpText = _vm.ConfiguredWatchdogWrapUp,
      OpenRouterBaseUrlText = _vm.ConfiguredOpenRouterBaseUrl,
      ComputerUse = _vm.ConfiguredComputerUse,
      SkillRegistryDefaultTarget = await _vm.GetSkillRegistryDefaultTargetAsync(),
      OpenRouterManagementKey = _vm.ConfiguredOpenRouterManagementKey,
      PathToolsText = await _vm.GetPathToolsTextAsync(),
      GlobalSessionFiles = await _vm.GetGlobalSessionFilesAsync(),
      GlobalSkillDirectories = await _vm.GetGlobalSkillDirectoriesAsync(),
      GlobalWorkflowDirectories = await _vm.GetGlobalWorkflowDirectoriesAsync(),
      ToolsPage = ToolsPage(),
      LanguageServersPage = LanguageServersPage(),
      ProviderSignInFactory = _vm.ProviderSignInFactory,
      ProviderProbe = _vm.ProviderProbe is null ? null : _vm.ProbeProviderAsync,
    });
    SettingsUpdate? update = await dialog.ShowDialog<SettingsUpdate?>(this);
    if (update is null)
    {
      return; // user cancelled — no-op
    }

    await _vm.ApplySettingsAsync(update);
  }

  /// <summary>Opens the language-servers page for the selected tab, from the session prompt's
  ///     Choose command. A host that wired no language-server seams shows nothing rather than
  ///     an empty page.</summary>
  /// <param name="languageId">The language the requesting prompt named first.</param>
  private async Task ShowLanguageServersAsync(string languageId)
  {
    if (LanguageServersPage()?.Invoke() is not { } page)
    {
      return;
    }

    page.SelectedLanguageId = languageId;
    LanguageServersWindow dialog = new(page);
    await dialog.ShowDialog(this);
  }
  /// <summary>The language-servers page over the selected tab's own composition seams, or
  ///     null when this host wired none (the page is then not offered). The page is built per
  ///     open so its rows reflect the stored state at that moment.</summary>
  private Func<LanguageServersViewModel>? LanguageServersPage()
  {
    if (_vm?.SelectedTab is not { } tab)
    {
      return null;
    }

    ServiceProvider services = tab.Container.Services;
    ILanguageServerCatalog? catalog = services.GetService<ILanguageServerCatalog>();
    ILanguageServerInstaller? installer = services.GetService<ILanguageServerInstaller>();
    IWorkspaceLanguageDetector? detector = services.GetService<IWorkspaceLanguageDetector>();
    return catalog is null || installer is null || detector is null
        ? null
        : () => new LanguageServersViewModel(catalog, installer, detector, tab.Container.WorkspaceRoot);
  }

  /// <summary>The tools tab's page over this shell's app-scoped preference store, or null when
  ///     the host wired none (the tab then says a selection could not be saved). The page is
  ///     built per open so it scans the PATH at that moment, and the scan belongs to the page
  ///     rather than to app launch.</summary>
  private Func<ToolsSettingsViewModel>? ToolsPage()
  {
    IAppPreferenceStore? preferences = _vm?.AppPreferences;
    return preferences is null ? null : () => new ToolsSettingsViewModel(preferences);
  }



  /// <summary>Shows the MCP servers dialog (issue #106) over the shell's seams: the store the
  ///     form writes through, the SHARED pooled access the status view reads (the same object
  ///     the mcp tool dispatches through), and the workspace id. The selected agent's session
  ///     answers when one is open, else the workspace's own services. Neither: structured
  ///     failure, not silence.</summary>
  private async Task ShowMcpServersDialogAsync()
  {
    if (_vm is not { } vm)
    {
      return; // design-time / headless shell without a view-model
    }

    Func<(IMcpServerStore Store, IMcpServerAccess Access, string WorkspaceId)>? loader =
        vm.SelectedMcpServersLoader;
    if (loader is null)
    {
      await ShowOpenFailedAsync("This workspace has no MCP configuration surface to open.");
      return;
    }

    (IMcpServerStore store, IMcpServerAccess access, string workspaceId) = loader();
    McpServersWindow dialog = new(new McpServersViewModel(store, access, workspaceId));
    await dialog.ShowDialog(this);
  }

  private async Task ShowOpenFailedAsync(string message)
  {
    Window dialog = new()
    {
      Title = "eThang Agent — could not open agent",
      SizeToContent = SizeToContent.WidthAndHeight,
      CanResize = false,
      Content = new StackPanel
      {
        Margin = new Avalonia.Thickness(24),
        Spacing = 16,
        Children =
                {
                    new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 },
                    new Button { Content = "OK" },
                },
      },
    };
    Button okButton = (Button)((StackPanel)dialog.Content).Children[^1];
    okButton.Click += (_, _) => dialog.Close();
    await dialog.ShowDialog(this);
  }

  /// <summary>Tears the app down BEFORE the process exits (issue #274).
  ///     <para>THE ORDERING HAZARD this closes: the previous handler was <c>async void</c> on
  ///     <c>Closed</c>, and <c>ShutdownMode.OnLastWindowClose</c> terminates the process the
  ///     moment the last window closes - so the handler's awaits raced process exit. Worse,
  ///     it only completed each root session gracefully and never disposed the containers,
  ///     so every conversation host process survived the app.</para>
  ///     <para>The close is therefore CANCELLED first, the teardown runs to completion, and
  ///     only then is the window closed for real — the second pass is what lets Avalonia's
  ///     last-window shutdown fire with nothing left running.</para>
  ///     <para>Closing is a decision to kill everything: in-flight turns are interrupted by
  ///     <see cref="MainViewModel.ShutdownAllAsync"/>, not awaited.</para></summary>
  private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
  {
    if (_shutdownComplete)
    {
      return; // the teardown already ran; let this close through
    }

    // Hold the window open while teardown runs. Without this the process exits mid-teardown
    // and the containers are never disposed - the bug this handler exists to fix.
    e.Cancel = true;
    if (_shutdownRunning)
    {
      return; // a second close request while teardown runs is the same request
    }

    _shutdownRunning = true;
    try
    {
      if (_vm is { } vm)
      {
        await vm.ShutdownAllAsync();
      }
    }
    // Named decision (CA1031): shutdown on close is best effort — a failing teardown must
    // never prevent the window from closing. The kernel-level containment (the host's
    // kill-on-close Job Object) is the backstop if a disposal path faults.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync(ex.ToString());
    }
#pragma warning restore CA1031

    _shutdownComplete = true;
    Close();
  }
}
