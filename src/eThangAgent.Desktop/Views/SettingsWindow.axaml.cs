using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Views;

/// <summary>The app-wide settings window: a sidebar of seven pages - API Keys (the sign-in
///     state, the key field while nothing is configured, and the masked management key), Skills
///     (registry default target plus the global session-file, skill-directory and
///     workflow-directory lists), Language servers (this machine's install state, with install /
///     update / remove), Tools (which command-line tools agents are told about), Agents
///     (sub-agent and watchdog knobs), Advanced (provider base URL) and Git (commit style) - with
///     a shared validation-error + Save/Cancel footer outside the pages.
///     <para>No workspace-scoped list is here: this window is reachable with no workspace open,
///     and the workspace-scoped lists and the trusted directories live in
///     <see cref="SettingsHubWindow"/>.</para>
///     <para>Confirming closes the window with the validated <see cref="SettingsUpdate"/>;
///     cancelling closes it with null. The view owns window mechanics - validation, machine
///     reads, the file pickers and state live in the view-model.</para></summary>
internal partial class SettingsWindow : Window
{
  private readonly SettingsViewModel? _vm;

  public SettingsWindow() => InitializeComponent();

  public SettingsWindow(SettingsValues values) : this()
  {
    ArgumentNullException.ThrowIfNull(values);
    _vm = new SettingsViewModel(values);
    DataContext = _vm;
    _vm.SaveRequested += (_, update) => Close(update);
    _vm.GlobalFilePickRequested += async (_, _) => await PickGlobalFileAsync();
    _vm.GlobalSkillDirectoryPickRequested += async (_, _) => await PickGlobalSkillDirectoryAsync();
    _vm.GlobalWorkflowDirectoryPickRequested += async (_, _) => await PickGlobalWorkflowDirectoryAsync();
    Opened += (_, _) => _ = _vm.LoadPagesAsync();
  }

  /// <summary>Shows the native open-file picker for a global session file and feeds the
  ///     picked path back in. A cancelled pick changes nothing.</summary>
  private async Task PickGlobalFileAsync()
  {
    IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
    {
      Title = "Choose a session file loaded for every workspace",
      AllowMultiple = false,
    });
    if (files.Count > 0)
    {
      _vm?.SetPickedGlobalFile(files[0].Path.LocalPath);
    }
  }

  /// <summary>Shows the native folder picker for a global skill directory and feeds the
  ///     picked path back in. A cancelled pick changes nothing.</summary>
  private async Task PickGlobalSkillDirectoryAsync()
  {
    IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
    {
      Title = "Choose a skill directory scanned for every workspace",
      AllowMultiple = false,
    });
    if (folders.Count > 0)
    {
      _vm?.SetPickedGlobalSkillDirectory(folders[0].Path.LocalPath);
    }
  }

  /// <summary>Shows the native folder picker for a global workflow directory and feeds the
  ///     picked path back in. A cancelled pick changes nothing.</summary>
  private async Task PickGlobalWorkflowDirectoryAsync()
  {
    IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
    {
      Title = "Choose a workflow directory scanned for every workspace",
      AllowMultiple = false,
    });
    if (folders.Count > 0)
    {
      _vm?.SetPickedGlobalWorkflowDirectory(folders[0].Path.LocalPath);
    }
  }

  private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
