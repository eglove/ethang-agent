using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>The page a settings window opens on.</summary>
internal enum SettingsPage
{
  Model,
  Workspace,
}

/// <summary>What a settings save carries: the model snapshot when the model page was visited,
///     and the workspace save when the workspace page was visited.</summary>
internal sealed record SettingsHubResult(ModelSettingsSnapshot? Model, WorkspaceSettingsSave? Workspace);

/// <summary>View-model behind the settings window: the model page and the workspace page with
///     one shared Save that commits each page the user visited.</summary>
internal sealed partial class SettingsHubViewModel : ObservableObject
{
  public ModelSettingsViewModel? Model { get; }

  public WorkspaceSettingsViewModel? Workspace { get; }

  /// <summary>The two workspace model rows the Models page carries, or null when the host
  ///     wired none.</summary>
  public ModelChoicesViewModel? ModelChoices { get; }

  /// <summary>Builds the single-choice model search one row is picked from, or null when no
  ///     catalog is reachable - the window then opens no search dialog.</summary>
  public Func<ModelPickerViewModel?>? ModelSearch { get; }

  public bool HasModel => Model is not null;

  public bool HasWorkspace => Workspace is not null;

  [ObservableProperty]
  public partial SettingsPage SelectedPage { get; set; }

  public bool IsModelPage => SelectedPage == SettingsPage.Model;

  public bool IsWorkspacePage => SelectedPage == SettingsPage.Workspace;

  public IRelayCommand ShowModelPageCommand { get; }

  public IRelayCommand ShowWorkspacePageCommand { get; }

  public IRelayCommand SaveCommand { get; }

  /// <summary>The model page's validation problem while that page was visited, else null.</summary>
  public string? ValidationError => _modelVisited ? Model?.ValidationError : null;

  public bool CanSave => !_modelVisited || Model is null || Model.CanSave;

  public event EventHandler<SettingsHubResult>? Saved;

  private readonly Action<WorkspaceModelChoices>? _persistModelChoices;
  private bool _modelVisited;
  private bool _workspaceVisited;
  private ModelSettingsSnapshot? _lastModelSnapshot;

  public SettingsHubViewModel(ModelSettingsViewModel? model, WorkspaceSettingsViewModel? workspace, SettingsPage page,
      ModelChoicesViewModel? modelChoices = null, Action<WorkspaceModelChoices>? persistModelChoices = null,
      Func<ModelPickerViewModel?>? modelSearch = null)
  {
    ModelChoices = modelChoices;
    ModelSearch = modelSearch;
    _persistModelChoices = persistModelChoices;
    if (model is null && workspace is null)
    {
      throw new ArgumentException("At least one settings page is required.", nameof(model));
    }

    if (page == SettingsPage.Model && model is null)
    {
      throw new ArgumentException("The model page was requested without model settings.", nameof(page));
    }

    if (page == SettingsPage.Workspace && workspace is null)
    {
      throw new ArgumentException("The workspace page was requested without workspace settings.", nameof(page));
    }

    Model = model;
    Workspace = workspace;
    _modelVisited = page == SettingsPage.Model;
    _workspaceVisited = page == SettingsPage.Workspace;

    ShowModelPageCommand = new RelayCommand(() => SelectedPage = SettingsPage.Model, () => HasModel);
    ShowWorkspacePageCommand = new RelayCommand(() => SelectedPage = SettingsPage.Workspace, () => HasWorkspace);
    SaveCommand = new RelayCommand(Save, () => CanSave);

    if (Model is not null)
    {
      Model.SettingsSaved += (_, snapshot) => _lastModelSnapshot = snapshot;
      Model.PropertyChanged += (_, e) =>
      {
        if (e.PropertyName is nameof(ModelSettingsViewModel.ValidationError) or nameof(ModelSettingsViewModel.CanSave))
        {
          OnPropertyChanged(nameof(ValidationError));
          OnPropertyChanged(nameof(CanSave));
          SaveCommand.NotifyCanExecuteChanged();
        }
      };
    }

    SelectedPage = page;
  }

  partial void OnSelectedPageChanged(SettingsPage value)
  {
    if (value == SettingsPage.Model)
    {
      _modelVisited = true;
    }
    else
    {
      _workspaceVisited = true;
    }

    OnPropertyChanged(nameof(IsModelPage));
    OnPropertyChanged(nameof(IsWorkspacePage));
    OnPropertyChanged(nameof(ValidationError));
    OnPropertyChanged(nameof(CanSave));
    SaveCommand.NotifyCanExecuteChanged();
  }

  private void Save()
  {
    if (!CanSave || !TrySaveModel())
    {
      return;
    }

    PersistModelChoices();
    WorkspaceSettingsSave? workspaceSave = _workspaceVisited ? Workspace?.BuildSave() : null;
    ModelSettingsSnapshot? modelSnapshot = _modelVisited ? _lastModelSnapshot : null;
    Saved?.Invoke(this, new SettingsHubResult(modelSnapshot, workspaceSave));
  }

  /// <summary>Saves the model page when it was visited: false when its validation refused the
  ///     save, which blocks the whole window.</summary>
  private bool TrySaveModel() => !_modelVisited || Model is null || Model.TrySave(out _);

  /// <summary>Persists the two workspace model rows when the Models page was visited.</summary>
  private void PersistModelChoices()
  {
    if (_modelVisited && ModelChoices is { } choices)
    {
      _persistModelChoices?.Invoke(choices.Choices);
    }
  }
}
