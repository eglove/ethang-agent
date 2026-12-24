using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eThangAgent.Composition;
using eThangAgent.ModelDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>Which of the workspace's three model choices a pick applies to.</summary>
internal enum WorkspaceModelTarget
{
  Main,
  SubAgent,
  Narration,
}

/// <summary>One row of the workspace's model choices: the choice it names, the model it
///     holds, and the caption the row renders.</summary>
/// <param name="Target">The choice this row edits.</param>
/// <param name="Label">The row's caption.</param>
/// <param name="Caption">The model the row holds, or what its absence means.</param>
internal sealed record WorkspaceModelRow(WorkspaceModelTarget Target, string Label, string Caption);

/// <summary>The three model choices one workspace carries: the model a user-launched agent
///     runs on, the model a model-launched sibling runs on, and the model the change
///     narration is asked through. Null on any member is that choice unset.</summary>
/// <param name="MainModel">The model a user-launched agent runs on.</param>
/// <param name="SubAgentModel">The model a model-launched sibling runs on.</param>
/// <param name="NarrationModel">The model the change narration is asked through.</param>
internal sealed record WorkspaceModelChoices(
    ModelSelectionEntry? MainModel = null,
    ModelSelectionEntry? SubAgentModel = null,
    ModelSelectionEntry? NarrationModel = null);

/// <summary>One editable row in a session-file or skill-directory list: the absolute path and
///     its checkbox state.</summary>
internal sealed record SessionFileRow(string Path, bool Enabled)
{
  public static implicit operator SessionFileEntry(SessionFileRow row) => new(row.Path, row.Enabled);
}

/// <summary>One editable TRUSTED-DIRECTORY row: the external root, its enable checkbox, and
///     whether mutating tools may write inside it. Both checkboxes are editable in place, so an
///     approval can be narrowed to reading without removing and re-adding the root.</summary>
internal sealed record TrustedDirectoryRow(string Path, bool Enabled, bool Editable);

/// <summary>The three workspace-scoped lists a workspace settings save carries. The lists hold
///     FULL row state: an empty list is meaningful (it clears the stored preference), so the
///     shell persists exactly what the window confirmed.</summary>
/// <param name="WorkspaceRoot">The workspace the lists belong to.</param>
/// <param name="SessionFiles">Session files loaded for this workspace only.</param>
/// <param name="SkillDirectories">Skill directories scanned for this workspace only.</param>
/// <param name="WorkflowDirectories">Workflow directories scanned for this workspace only.
///     </param>
/// <param name="TrustedDirectories">External roots this workspace may reach.</param>
/// <param name="Models">The three model choices the window confirmed, or null when it carried
///     none.</param>
internal sealed record WorkspaceSettingsSave(
    string WorkspaceRoot,
    IReadOnlyList<SessionFileEntry> SessionFiles,
    IReadOnlyList<SessionFileEntry> SkillDirectories,
    IReadOnlyList<TrustedDirectoryEntry> TrustedDirectories,
    IReadOnlyList<SessionFileEntry>? WorkflowDirectories = null,
    WorkspaceModelChoices? Models = null);

/// <summary>View-model behind the workspace settings window: the three lists that belong to ONE
///     workspace - the session files it loads, the skill directories it scans, and the external
///     roots it may reach. Rows are added only through the native pickers (no free-text path
///     entry); a duplicate path is a named error, never a silent second row.
///     <para>WORKSPACE SCOPE ONLY. The lists that apply to every workspace live in the app
///     Settings window, which is reachable with no workspace open; a workspace-scoped list
///     there would have nothing to describe.</para>
///     <para>Pure state and commands; the view owns the pickers and the window's close.</para>
///     </summary>
internal sealed partial class WorkspaceSettingsViewModel : ObservableObject
{
  /// <summary>Raised when the user asks for a file picker (session file).</summary>
  public event EventHandler? SessionFilePickRequested;

  /// <summary>Raised when the user asks for a folder picker (skill directory).</summary>
  public event EventHandler? SkillDirectoryPickRequested;

  /// <summary>Raised when the user asks for a folder picker (workflow directory).</summary>
  public event EventHandler? WorkflowDirectoryPickRequested;

  /// <summary>Raised when the user asks for a folder picker (trusted directory).</summary>
  public event EventHandler? TrustedDirectoryPickRequested;

  /// <summary>Raised when the user confirms; carries the three lists. The view closes the
  ///     window with it and the shell persists it.</summary>
  public event EventHandler<WorkspaceSettingsSave>? SaveRequested;

  /// <summary>The workspace these lists belong to. Never blank: the window cannot be
  ///     constructed without one.</summary>
  public string WorkspaceRoot { get; }

  private WorkspaceModelChoices _models;

  public IRelayCommand PickSessionFileCommand { get; }

  public IRelayCommand PickSkillDirectoryCommand { get; }

  public IRelayCommand PickWorkflowDirectoryCommand { get; }

  public IRelayCommand PickTrustedDirectoryCommand { get; }

  public IRelayCommand SaveCommand { get; }

  /// <summary>The session-file rows: what loads for THIS workspace.</summary>
  public ObservableCollection<SessionFileRow> SessionFiles { get; } = [];

  /// <summary>The skill-directory rows: what the skill engine scans for THIS workspace (a
  ///     directory equal to a global one is skipped at the factory's resolution site).</summary>
  public ObservableCollection<SessionFileRow> SkillDirectories { get; } = [];

  /// <summary>The workflow-directory rows: where this workspace discovers workflow scripts
  ///     outside its own tree. A workspace entry shadows a global one on the same name.
  ///     </summary>
  public ObservableCollection<SessionFileRow> WorkflowDirectories { get; } = [];

  /// <summary>The trusted-directory rows: external roots the user approves for THIS
  ///     workspace. Workspace scope only - an approval in one workspace must never silently
  ///     widen every other workspace's reach.</summary>
  public ObservableCollection<TrustedDirectoryRow> TrustedDirectories { get; } = [];

  /// <summary>The three model choices this workspace carries.</summary>
  public ObservableCollection<WorkspaceModelRow> Models { get; } = [];

  /// <summary>The model search the three choices pick from, or null when the host wired no
  ///     catalog - the card then shows the rows and no search.</summary>
  public ModelPickerViewModel? ModelSearch { get; }

  /// <summary>The choice a pick applies to.</summary>
  [ObservableProperty]
  public partial WorkspaceModelTarget SelectedModelTarget { get; set; }

  public IRelayCommand UseSelectedModelCommand { get; }

  public IRelayCommand<WorkspaceModelTarget> SelectModelTargetCommand { get; }

  public IRelayCommand<WorkspaceModelTarget> ClearModelCommand { get; }

  /// <summary>The named problem with the last pick, or null. Rendered beside the lists so the
  ///     user sees why a pick was refused.</summary>
  [ObservableProperty]
  public partial string? FileError { get; set; }

  public WorkspaceSettingsViewModel(string workspaceRoot,
      IReadOnlyList<SessionFileEntry> workspaceSessionFiles,
      IReadOnlyList<SessionFileEntry> workspaceSkillDirectories,
      IReadOnlyList<TrustedDirectoryEntry> trustedDirectories,
      IReadOnlyList<SessionFileEntry>? workspaceWorkflowDirectories = null,
      WorkspaceModelChoices? models = null,
      ModelPickerViewModel? modelSearch = null)
  {
    _models = models ?? new WorkspaceModelChoices();
    ModelSearch = modelSearch;
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
    ArgumentNullException.ThrowIfNull(workspaceSessionFiles);
    ArgumentNullException.ThrowIfNull(workspaceSkillDirectories);
    ArgumentNullException.ThrowIfNull(trustedDirectories);

    WorkspaceRoot = workspaceRoot;
    PickSessionFileCommand = new RelayCommand(() => SessionFilePickRequested?.Invoke(this, EventArgs.Empty));
    PickSkillDirectoryCommand = new RelayCommand(() => SkillDirectoryPickRequested?.Invoke(this, EventArgs.Empty));
    PickWorkflowDirectoryCommand = new RelayCommand(() => WorkflowDirectoryPickRequested?.Invoke(this, EventArgs.Empty));
    PickTrustedDirectoryCommand = new RelayCommand(() => TrustedDirectoryPickRequested?.Invoke(this, EventArgs.Empty));
    SaveCommand = new RelayCommand(Save);
    UseSelectedModelCommand = new RelayCommand(UseSelectedModel);
    SelectModelTargetCommand = new RelayCommand<WorkspaceModelTarget>(target => SelectedModelTarget = target);
    ClearModelCommand = new RelayCommand<WorkspaceModelTarget>(ClearModel);
    RenderModelRows();
    SeedRows(workspaceSessionFiles, workspaceSkillDirectories, workspaceWorkflowDirectories,
        trustedDirectories);
  }

  /// <summary>Seeds the four editable lists from the rows the host read.</summary>
  private void SeedRows(IReadOnlyList<SessionFileEntry> workspaceSessionFiles,
      IReadOnlyList<SessionFileEntry> workspaceSkillDirectories,
      IReadOnlyList<SessionFileEntry>? workspaceWorkflowDirectories,
      IReadOnlyList<TrustedDirectoryEntry> trustedDirectories)
  {
    foreach (SessionFileEntry entry in workspaceSessionFiles)
    {
      SessionFiles.Add(new SessionFileRow(entry.Path, entry.Enabled));
    }

    foreach (SessionFileEntry entry in workspaceSkillDirectories)
    {
      SkillDirectories.Add(new SessionFileRow(entry.Path, entry.Enabled));
    }

    foreach (SessionFileEntry entry in workspaceWorkflowDirectories ?? [])
    {
      WorkflowDirectories.Add(new SessionFileRow(entry.Path, entry.Enabled));
    }

    foreach (TrustedDirectoryEntry entry in trustedDirectories)
    {
      TrustedDirectories.Add(new TrustedDirectoryRow(entry.Path, entry.Enabled, entry.Editable));
    }
  }

  /// <summary>Feeds a picked session-file path back in. A cancelled pick (null/blank) changes
  ///     nothing; a duplicate is a named error.</summary>
  public void SetPickedSessionFile(string? path) => SetPicked(path, SessionFiles, "session file");

  /// <summary>Feeds a picked skill-directory path back in.</summary>
  public void SetPickedSkillDirectory(string? path) => SetPicked(path, SkillDirectories, "skill directory");

  /// <summary>Feeds a picked workflow-directory path back in.</summary>
  public void SetPickedWorkflowDirectory(string? path) =>
      SetPicked(path, WorkflowDirectories, "workflow directory");

  /// <summary>Feeds a picked trusted-directory path back in. A new row starts ENABLED and
  ///     READ-ONLY: approving reach and approving writes are separate decisions, and the
  ///     dangerous one must be made deliberately.</summary>
  public void SetPickedTrustedDirectory(string? path) => SetPickedTrusted(path);

  [RelayCommand]
  private void RemoveSessionFile(SessionFileRow row) => _ = SessionFiles.Remove(row);

  [RelayCommand]
  private void RemoveSkillDirectory(SessionFileRow row) => _ = SkillDirectories.Remove(row);

  [RelayCommand]
  private void RemoveWorkflowDirectory(SessionFileRow row) => _ = WorkflowDirectories.Remove(row);

  [RelayCommand]
  private void RemoveTrustedDirectory(TrustedDirectoryRow row) => _ = TrustedDirectories.Remove(row);

  /// <summary>Builds the save payload from the current rows.</summary>
  internal WorkspaceSettingsSave BuildSave() => new(
      WorkspaceRoot,
      [.. SessionFiles.Select(row => new SessionFileEntry(row.Path, row.Enabled))],
      [.. SkillDirectories.Select(row => new SessionFileEntry(row.Path, row.Enabled))],
      [.. TrustedDirectories.Select(row => new TrustedDirectoryEntry(row.Path, row.Enabled, row.Editable))],
      [.. WorkflowDirectories.Select(row => new SessionFileEntry(row.Path, row.Enabled))],
      _models);

  /// <summary>Applies the search's selected row to the choice the target names.</summary>
  private void UseSelectedModel()
  {
    if (ModelSearch?.SelectedRow is not { ModelId: { } modelId } row)
    {
      return;
    }

    ModelSelectionEntry chosen = new(modelId, row.Vendor);
    _models = SelectedModelTarget switch
    {
      WorkspaceModelTarget.Main => _models with { MainModel = chosen },
      WorkspaceModelTarget.SubAgent => _models with { SubAgentModel = chosen },
      WorkspaceModelTarget.Narration => _models with { NarrationModel = chosen },
      _ => throw new InvalidOperationException(
          "Every workspace model target must state its own choice."),
    };
    RenderModelRows();
  }

  /// <summary>Clears one choice, returning it to its unset meaning.</summary>
  /// <param name="target">The choice to clear.</param>
  private void ClearModel(WorkspaceModelTarget target)
  {
    _models = target switch
    {
      WorkspaceModelTarget.Main => _models with { MainModel = null },
      WorkspaceModelTarget.SubAgent => _models with { SubAgentModel = null },
      WorkspaceModelTarget.Narration => _models with { NarrationModel = null },
      _ => throw new ArgumentOutOfRangeException(nameof(target), target,
          "Every workspace model target must state its own choice."),
    };
    RenderModelRows();
  }

  /// <summary>Rebuilds the three rows from the choices the window holds.</summary>
  private void RenderModelRows()
  {
    Models.Clear();
    Models.Add(new WorkspaceModelRow(WorkspaceModelTarget.Main, "Main Model",
        Caption(_models.MainModel, "the session's default model")));
    Models.Add(new WorkspaceModelRow(WorkspaceModelTarget.SubAgent, "Default Sub-Agent",
        Caption(_models.SubAgentModel, "the workspace's main model")));
    Models.Add(new WorkspaceModelRow(WorkspaceModelTarget.Narration, "Narration model",
        Caption(_models.NarrationModel, "the session's own model")));
  }

  /// <summary>What one row shows: the model and its vendor, or what its absence means.</summary>
  private static string Caption(ModelSelectionEntry? entry, string unset)
      => entry switch
      {
        { Vendor: { } vendor } => $"{entry.ModelId} ({vendor})",
        { } chosen => chosen.ModelId,
        null => "(none: " + unset + ")",
      };

  private void Save() => SaveRequested?.Invoke(this, BuildSave());

  /// <summary>Duplicates are refused case-insensitively on the FULL path: two rows naming one
  ///     root would persist two approvals with different permissions and the resolver would
  ///     answer with whichever came first.</summary>
  private void SetPickedTrusted(string? path)
  {
    string trimmed = path?.Trim() ?? string.Empty;
    if (trimmed.Length == 0)
    {
      return; // cancelled pick - no-op
    }

    string normalized = Path.GetFullPath(trimmed);
    if (TrustedDirectories.Any(r =>
        string.Equals(Path.GetFullPath(r.Path), normalized, StringComparison.OrdinalIgnoreCase)))
    {
      FileError = $"The trusted directory is already configured: '{trimmed}'.";
      return;
    }

    FileError = null;
    TrustedDirectories.Add(new TrustedDirectoryRow(trimmed, Enabled: true, Editable: false));
  }

  /// <summary>Validates one picked path and appends a checked row. Pickers return absolute
  ///     paths by construction, so the only named failure is a duplicate (case-insensitive,
  ///     full-path normalized) - never a silent second row.</summary>
  private void SetPicked(string? path, ObservableCollection<SessionFileRow> rows, string kind)
  {
    string trimmed = path?.Trim() ?? string.Empty;
    if (trimmed.Length == 0)
    {
      return; // cancelled pick - no-op
    }

    string normalized = Path.GetFullPath(trimmed);
    if (rows.Any(r => string.Equals(Path.GetFullPath(r.Path), normalized, StringComparison.OrdinalIgnoreCase)))
    {
      FileError = $"The {kind} is already configured: '{trimmed}'.";
      return;
    }

    FileError = null;
    rows.Add(new SessionFileRow(trimmed, Enabled: true));
  }
}
