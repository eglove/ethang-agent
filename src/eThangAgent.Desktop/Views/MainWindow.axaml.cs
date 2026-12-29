using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using eThangAgent.Agent.Application.Sessions;
using eThangAgent.AgentDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain.Mcp;

namespace eThangAgent.Desktop.Views;

/// <summary>The main window shell: a thin left icon rail (labels are hover
///     tooltips) plus a tab host with one tab per open agent. The window is bound to ONE
///     workspace for its whole life, so every tab belongs to that folder; 'New Agent' opens
///     another agent in it, each backed by its own isolated session container. The title
///     names the workspace.</summary>
#pragma warning disable CA1001 // Named decision (CA1001): _globalHook is disposed in OnWindowClosing, the window's lifecycle boundary.
internal partial class MainWindow : Window
#pragma warning restore CA1001
{
  private const int EscapeWindowMs = 1000;

  private readonly MainViewModel? _vm;
  private readonly DoubleEscapeGesture _escapeGesture;

  // Window-close teardown state (issue #274): the first close request cancels itself, runs
  // the app-wide shutdown, then closes for real. These two flags are what keep a re-entrant
  // or repeated close from running the teardown twice or exiting mid-teardown.
  private bool _shutdownRunning;
  private bool _shutdownComplete;

  private GlobalKeyboardHook? _globalHook;

  internal bool GlobalEscapeHookInstalled => _globalHook is not null;

  public MainWindow() : this(vm: null, escapeClockMs: null)
  {
  }

  public MainWindow(MainViewModel vm) : this(RequiredVm(vm), escapeClockMs: null)
  {
  }

  internal MainWindow(MainViewModel? vm, Func<long>? escapeClockMs)
  {
    InitializeComponent();
    _vm = vm;
    _escapeGesture = new DoubleEscapeGesture(EscapeWindowMs, escapeClockMs, IsEscapeGestureSuppressed);
    if (vm is null)
    {
      return;
    }

    DataContext = vm;
    Title = vm.WindowTitle;
    // The shell's view-models have no top level to reach a clipboard through, so the window
    // that owns one hands it down.
    vm.ClipboardWriter = CopyToClipboardAsync;

    // Each shell command raises its request event; the window shows the matching dialog and
    // applies the confirmed result through the shell.
    vm.SessionsRequested += async (_, _) => await ShowSessionsDialogAsync();
    vm.RunningAgentsRequested += (_, _) => ShowRunningAgents();
    vm.SettingsRequested += async (_, _) => await ShowSettingsDialogAsync();
    vm.ModelSettingsRequested += async (_, _) => await ShowModelSettingsDialogAsync();
    vm.McpServersRequested += async (_, _) => await ShowMcpServersDialogAsync();
    vm.SkillsRequested += async (_, _) => await ShowSkillsDialogAsync();
    vm.LanguageServersRequested += async (_, languageId) => await ShowLanguageServersAsync(languageId);
    // The rail's close-workspace entry opens the confirmation; the confirmation's own button
    // runs the shell's teardown, and the announcement follows the teardown, so a host that
    // reacts to it finds no agent running.
    vm.WorkspaceClosed += (_, _) => CloseWorkspaceRequested?.Invoke(this, EventArgs.Empty);

    // The confirmation opens with Cancel focused, so a stray Enter or Space dismisses it
    // rather than running the teardown.
    vm.PropertyChanged += (_, e) =>
    {
      if (e.PropertyName == nameof(MainViewModel.IsCloseWorkspaceConfirmOpen)
          && vm.IsCloseWorkspaceConfirmOpen)
      {
        Dispatcher.UIThread.Post(() => CancelCloseWorkspaceButton.Focus());
      }
    };

  }

  protected override void OnOpened(EventArgs e)
  {
    base.OnOpened(e);
    TryInstallGlobalEscapeHook();
  }

  /// <summary>Installs the system-wide Escape hook when this window runs inside the desktop
  ///     application. Headless hosts and design-time windows keep the focused-only path.</summary>
  private void TryInstallGlobalEscapeHook()
  {
    if (_vm is null || _globalHook is not null
        || Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime)
    {
      return;
    }

    try
    {
      _globalHook = new GlobalKeyboardHook(_escapeGesture, OnGlobalEscapeDouble);
    }
    catch (Win32Exception ex)
    {
      Console.Error.WriteLine(
          $"global Escape keyboard hook unavailable; Escape x2 works only while the window has focus: {ex.Message}");
    }
  }

  private static MainViewModel RequiredVm(MainViewModel vm)
  {
    ArgumentNullException.ThrowIfNull(vm);
    return vm;
  }

  private bool IsEscapeGestureSuppressed() => _vm is { IsCloseWorkspaceConfirmOpen: true };

  /// <summary>Posts the stop to the UI thread: the hook procedure must return without
  ///     blocking, and the posted work runs after the hook call has returned.</summary>
  internal void OnGlobalEscapeDouble() => Dispatcher.UIThread.Post(StopTurnForGlobalEscapeGesture);

  /// <summary>Stops the selected tab's running turn for a double-Escape completed anywhere on
  ///     the desktop. A close-workspace confirmation outranks the gesture: it is left for the
  ///     window's own Escape handling, and a window mid-teardown ignores the gesture.</summary>
  internal void StopTurnForGlobalEscapeGesture()
  {
    if (_shutdownRunning || IsEscapeGestureSuppressed())
    {
      return;
    }

    TryCancelRunningSession();
  }

  private void OnWindowDeactivated(object? sender, EventArgs e)
  {
    if (_globalHook is null)
    {
      _escapeGesture.Reset();
    }
  }

  /// <summary>Escape dismisses the close-workspace confirmation: the same cancel as the
  ///     confirmation's own button, so the keyboard cannot confirm a teardown. With no
  ///     confirmation open, a second Escape inside <see cref="EscapeWindowMs"/> stops the
  ///     selected tab's running turn. The global hook owns the gesture when installed; the
  ///     window handler owns it otherwise, so the same key press is never counted twice.</summary>
  private void OnWindowKeyDown(object? sender, KeyEventArgs e)
  {
    if (e.Key != Key.Escape)
    {
      return;
    }

    if (_vm is { IsCloseWorkspaceConfirmOpen: true } vm)
    {
      if (_globalHook is null)
      {
        _ = _escapeGesture.KeyDown(injected: false, systemKey: e.KeyModifiers.HasFlag(KeyModifiers.Alt));
      }

      vm.CancelCloseWorkspaceCommand.Execute(null);
      e.Handled = true;
      return;
    }

    if (_globalHook is not null)
    {
      return;
    }

    if (_escapeGesture.KeyDown(injected: false, systemKey: e.KeyModifiers.HasFlag(KeyModifiers.Alt)))
    {
      e.Handled = true;
      TryCancelRunningSession();
    }
  }

  private void OnWindowKeyUp(object? sender, KeyEventArgs e)
  {
    if (e.Key == Key.Escape && _globalHook is null)
    {
      _escapeGesture.KeyUp();
    }
  }

  /// <summary>Stops the selected tab's running turn, if any.</summary>
  private void TryCancelRunningSession()
  {
    if (_vm?.SelectedTab?.LiveViewModel is { IsBusy: true } session)
    {
      session.RequestStop();
    }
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

  /// <summary>Writes text to this window's clipboard. Best effort: a host with no clipboard
  ///     (headless, a restricted session) copies nothing rather than failing the shell.</summary>
  /// <param name="text">The text to copy.</param>
  private async Task CopyToClipboardAsync(string text)
  {
    try
    {
      if (Clipboard is { } clipboard)
      {
        await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, text);
      }
    }
#pragma warning disable CA1031 // Named decision: clipboard copy is best effort; a missing platform clipboard must not crash the shell.
    catch
    {
      // No clipboard available - nothing was copied.
    }
#pragma warning restore CA1031
  }

  /// <summary>The Running Agents window this shell has open, or null when none is.</summary>
  private RunningAgentsWindow? _runningAgentsWindow;

  /// <summary>Shows the Running Agents view as a NON-MODAL window owned by this one: the user
  ///     opens an agent in a cell and keeps watching the list, so the main window must stay
  ///     usable. Asking again brings the open window forward instead of opening a second
  ///     one.</summary>
  private void ShowRunningAgents()
  {
    if (_runningAgentsWindow is { } open)
    {
      open.Activate();
      return;
    }

    RunningAgentsViewModel viewModel = new(_vm!);
    RunningAgentsWindow window = new(viewModel);
    viewModel.CellOpened += (_, _) => Activate();
    window.Closed += (_, _) =>
    {
      _runningAgentsWindow = null;
      viewModel.Dispose();
    };
    _runningAgentsWindow = window;
    window.Show(this);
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

      string? root = shell.WorkspaceRoot;
      ModelChoicesViewModel? modelChoices = root is null
          ? null
          : new ModelChoicesViewModel(await shell.ReadWorkspaceModelChoicesAsync(root));
      SettingsHubWindow dialog = new(new SettingsHubViewModel(modelVm, workspaceVm, page,
          modelChoices,
          persistModelChoices: choices =>
          {
            if (root is not null)
            {
              _ = shell.ApplyWorkspaceModelChoicesAsync(root, choices);
            }
          },
          modelSearch: shell.BuildModelSearch));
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
  /// <summary>The language-servers page over the app's own seams, or null when this host wired
  ///     no preference store (the page is then not offered). The page is built per open so its
  ///     rows reflect the stored state at that moment, and it needs no agent: the selected tab's
  ///     workspace root is carried only for the missing-language answer.</summary>
  private Func<LanguageServersViewModel>? LanguageServersPage() =>
      LanguageServersPageFactory.Create(_vm?.AppPreferences, _vm?.SelectedTab?.Container.WorkspaceRoot);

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

  /// <summary>Shows the skills dialog over this workspace's catalog: the built-in skills and
  ///     the ones installed into the configured directories, with a removal for the installed
  ///     ones. A shell bound to no workspace has no catalog to show and says so.</summary>
  private async Task ShowSkillsDialogAsync()
  {
    if (_vm is not { } vm)
    {
      return; // design-time / headless shell without a view-model
    }

    if (await vm.LoadSkillsSurfaceAsync() is not { } surface)
    {
      await ShowOpenFailedAsync("This shell is not bound to a workspace, so it has no skills to show.");
      return;
    }

    SkillsWindow dialog = new(new SkillsViewModel(surface.Catalog, surface.Directories, surface.Registry,
        surface.Installations));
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
        Margin = new Thickness(24),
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
    _globalHook?.Dispose();
    _globalHook = null;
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
