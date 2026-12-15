using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Views;

/// <summary>The settings window: the model page and the workspace page under one sidebar, with a
///     shared Save/Cancel footer. The view owns the window mechanics and the native pickers; the
///     pages and the save belong to the view-model and the shell.</summary>
internal partial class SettingsHubWindow : Window
{
  private readonly SettingsHubViewModel? _vm;

  public SettingsHubWindow() => InitializeComponent();

  public SettingsHubWindow(SettingsHubViewModel vm) : this()
  {
    ArgumentNullException.ThrowIfNull(vm);
    _vm = vm;
    DataContext = vm;
    vm.Saved += (_, result) => Close(result);

    if (vm.Workspace is { } workspace)
    {
      workspace.SessionFilePickRequested += async (_, _) => await PickFileAsync();
      workspace.SkillDirectoryPickRequested += async (_, _) => await PickSkillDirectoryAsync();
      workspace.WorkflowDirectoryPickRequested += async (_, _) => await PickWorkflowDirectoryAsync();
      workspace.TrustedDirectoryPickRequested += async (_, _) => await PickTrustedDirectoryAsync();
    }

    if (vm.Model is { } model)
    {
#pragma warning disable CA2000 // The Closed handler owns and disposes the dialog lifetime.
      CancellationTokenSource lifetime = new();
#pragma warning restore CA2000
      Opened += (_, _) => _ = model.LoadModelCatalogAsync(lifetime.Token);
      Closed += (_, _) =>
      {
        lifetime.Cancel();
        lifetime.Dispose();
      };
    }
  }

  private async Task PickFileAsync()
  {
    IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
    {
      Title = "Choose a session file for this workspace",
      AllowMultiple = false,
    });
    if (files.Count > 0)
    {
      _vm?.Workspace?.SetPickedSessionFile(files[0].Path.LocalPath);
    }
  }

  private async Task PickSkillDirectoryAsync()
  {
    IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
    {
      Title = "Choose a skill directory for this workspace",
      AllowMultiple = false,
    });
    if (folders.Count > 0)
    {
      _vm?.Workspace?.SetPickedSkillDirectory(folders[0].Path.LocalPath);
    }
  }

  private async Task PickWorkflowDirectoryAsync()
  {
    IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
    {
      Title = "Choose a workflow directory for this workspace",
      AllowMultiple = false,
    });
    if (folders.Count > 0)
    {
      _vm?.Workspace?.SetPickedWorkflowDirectory(folders[0].Path.LocalPath);
    }
  }

  private async Task PickTrustedDirectoryAsync()
  {
    IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
    {
      Title = "Choose an external directory the agent may reach from this workspace",
      AllowMultiple = false,
    });
    if (folders.Count > 0)
    {
      _vm?.Workspace?.SetPickedTrustedDirectory(folders[0].Path.LocalPath);
    }
  }

  /// <summary>Test seam: runs the same feedback method the picker handler calls, so a headless
  ///     test exercises the view's wiring without the native picker.</summary>
  internal void FeedPickedForTest(string list, string path)
  {
    if (_vm?.Workspace is not { } workspace)
    {
      return;
    }

    Action<string> apply = list switch
    {
      "session-file" => workspace.SetPickedSessionFile,
      "skill-directory" => workspace.SetPickedSkillDirectory,
      "workflow-directory" => workspace.SetPickedWorkflowDirectory,
      "trusted-directory" => workspace.SetPickedTrustedDirectory,
      _ => throw new ArgumentOutOfRangeException(nameof(list), list, "unknown list."),
    };
    apply(path);
  }

  private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
