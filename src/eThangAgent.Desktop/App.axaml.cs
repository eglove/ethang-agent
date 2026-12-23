using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using eThangAgent.Composition;
using eThangAgent.Desktop.Markdown;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using Markdig;
using MarkView.Avalonia;
using TextMateSharp.Grammars;

namespace eThangAgent.Desktop;

internal class App : Application
{
#pragma warning disable S1144, CA1823, IDE0052 // by-design: the initializer IS the registration
  // App-lifetime subscription, registered once at type init and never disposed
  // by design: this handler IS the single link-routing gate for every
  // MarkdownViewer the app ever creates (transcript blocks, future surfaces).
  private static readonly IDisposable LinkHandlerSubscription =
      MarkdownViewer.LinkClickedEvent.AddClassHandler<MarkdownViewer>((viewer, e) =>
      {
        if (MarkdownLinkRouter.TryRoute(viewer, e.Url))
        {
          e.Handled = true;
        }
      });
#pragma warning restore S1144, CA1823, IDE0052

  // The process's window sequence: the launcher, then one workspace's main window. It owns the
  // bootstrap, so a second instance would open the app database twice.
  private WorkspaceHost? _host;

  // The workspace the launch named, or null when it named none.
  private readonly string? _launchWorkspace;

  // What the launch had to report, or null when it had nothing to say. It is shown on the
  // launcher when the launch ends there.
  private readonly string? _launchNotice;

  /// <summary>The application a launch that named no workspace builds: it starts on the
  ///     launcher.</summary>
  public App() : this(null, null)
  {
  }

  /// <param name="launchWorkspace">The workspace the launch named, or null to start on the
  ///     launcher.</param>
  /// <param name="launchNotice">What the launch had to report, or null when it had nothing
  ///     to say.</param>
  internal App(string? launchWorkspace, string? launchNotice = null)
  {
    _launchWorkspace = launchWorkspace;
    _launchNotice = launchNotice;
  }

  public override void Initialize() => AvaloniaXamlLoader.Load(this);

  public override void OnFrameworkInitializationCompleted()
  {
    // Transcript markdown rendering is MarkView-backed: defaults are set once so
    // every MarkdownViewer (transcript blocks and future surfaces) inherits the
    // same pipeline and highlighting. Registered outside the desktop-lifetime
    // gate so the headless test app exercises the identical wiring.
    MarkdownViewerDefaults.Pipeline = new MarkdownPipelineBuilder()
        .UseSupportedExtensions()
        .Build();
    MarkdownViewerDefaults.Extensions.AddTextMateHighlighting(ThemeName.DarkPlus, ThemeName.LightPlus);

    if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
    {
      // No window exists until bootstrap finishes; transient helper windows closing
      // must not trip Avalonia's default "shutdown when the last window closes"
      // behavior mid-startup.
      DesktopHost.DeferShutdownDuringStartup(desktop);
      // The process releases its claim on the open workspace's name as it shuts down, so the
      // next launch for that directory is not signalled into a process that is going away.
      desktop.ShutdownRequested += (_, _) => _host?.Dispose();

      // Startup is two phases: config load + key recovery + session-factory construction on a
      // background thread (no Avalonia controls), then the windows on the UI thread. No API key
      // is required until an agent runs. Infrastructure failures surface as an error dialog and
      // a non-zero exit, and no window is shown after a failed bootstrap.
      _ = Task.Run(async () =>
      {
        try
        {
          DesktopBootstrap boot = await DesktopHost.PrepareAsync();

          // The window sequence: the workspace the launch named, or the launcher when it named
          // none or the workspace could not be opened.
          async Task ShowAsync()
          {
            WorkspaceHost host = new(desktop, boot);
            host.SettingsRequested += async (_, _) => await ShowSettingsAsync(host).ConfigureAwait(true);
            _host = host;
            if (_launchWorkspace is { } root
                && await host.OpenWorkspaceAsync(new WorkspaceHandoff(root)).ConfigureAwait(true))
            {
              return;
            }

            host.ShowLauncher(_launchNotice);
          }

          await Dispatcher.UIThread.InvokeAsync(ShowAsync);
        }
        // Named decision (CA1031): startup is a fault boundary — ANY failure must
        // surface in the error dialog, never kill the process silently.
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex)
        {
          // Never exit silently: surface ANY bootstrap failure in a visible dialog.
          await Console.Error.WriteLineAsync(ex.ToString());
          await DesktopHost.ShowErrorAndExitAsync(desktop,
                    "eThang Agent failed to start: " + ex.Message);
        }
#pragma warning restore CA1031
      });
    }

    base.OnFrameworkInitializationCompleted();
  }

  /// <summary>Shows the app Settings window from the launcher, before any workspace exists: the
  ///     prefill comes from the bootstrap and a confirmed save lands through the same
  ///     <see cref="SettingsPersistence"/> the shell's save uses.</summary>
  /// <param name="host">The host whose bootstrap the save is applied to.</param>
  private static async Task ShowSettingsAsync(WorkspaceHost host)
  {
    ArgumentNullException.ThrowIfNull(host);
    DesktopBootstrap boot = host.Bootstrap;
    if (host.Launcher is not { } owner)
    {
      return;
    }

    SettingsWindow dialog = new(DesktopHost.SettingsValuesFrom(boot,
        address => ApplyLocalServerAddressAsync(host, address)));
    SettingsUpdate? update = await dialog.ShowDialog<SettingsUpdate?>(owner).ConfigureAwait(true);
    if (update is null)
    {
      return; // user cancelled — no-op
    }

    PersistedSettings persisted = await new SettingsPersistence(
        boot.Preferences, boot.ApiKeys)
        .ApplyAsync(update, boot.PreferredProviderId).ConfigureAwait(true);

    // The next workspace's agents read the credentials from the bootstrap's settings, so the save
    // is applied here as well as persisted: a credential entered with no workspace open is in
    // force the moment a workspace opens.
    AgentSettings applied = boot.Settings.WithApiKeys(persisted.OpenRouterKey)
        .WithManagementKey(persisted.ManagementKey)
        .WithCloudflareCredentialSaved(persisted.CloudflareAccountId, persisted.CloudflareApiToken,
            persisted.CloudflareGatewayId)
        .WithLocalServerAddress(persisted.LocalServerBaseUrl);
    host.Bootstrap = boot with
    {
      Settings = applied,
      Sessions = boot.Sessions.WithSettings(applied),
      CommitStyle = update.CommitStyle,
    };
  }

  /// <summary>Points the next workspace's agents at an address the harness's own llama.cpp server
  ///     answers on, or clears it when the server stopped. Persists the address so the next
  ///     launch reads it back.</summary>
  /// <param name="host">The host whose bootstrap the address lands on.</param>
  /// <param name="address">The address, or null when the server stopped.</param>
  private static async Task ApplyLocalServerAddressAsync(WorkspaceHost host, string? address)
  {
    DesktopBootstrap boot = host.Bootstrap;
    await SettingsPersistence.PersistLocalServerAddressAsync(boot.Preferences, address)
        .ConfigureAwait(true);
    AgentSettings applied = boot.Settings.WithLocalServerAddress(address);
    host.Bootstrap = boot with
    {
      Settings = applied,
      Sessions = boot.Sessions.WithSettings(applied),
    };
  }
}
