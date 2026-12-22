using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>One row in the skills dialog: what the harness can see, where it came from, and
///     whether it can be removed. A built-in skill ships with the app and cannot be.
///     <para>FOLDER IS THE SKILL'S OWN DIRECTORY for a file skill and null for a built-in, so
///     the row's removability and the removal itself are the same fact.</para></summary>
internal sealed record SkillRow(string Name, string Description, string Source, string Location,
    string? Folder, string? InstalledFrom = null)
{
  public bool CanUninstall => Folder is not null;

  public string Detail => InstalledFrom is null
      ? $"{Source} - {Location}"
      : $"{Source} - {Location} - installed from {InstalledFrom}";
}

/// <summary>The skills dialog: every skill the harness can see - the built-ins that ship with
///     the app and the file skills in the configured directories, global and workspace - with
///     where each one lives and a removal for the ones the user or the model installed.
///     <para>THE LIST IS READ FROM THE SAME CATALOG THE MODEL READS, so a skill the dialog
///     does not show is a skill the model does not have either.</para></summary>
internal sealed partial class SkillsViewModel : ObservableObject
{
  private readonly ISkillCatalog _catalog;
  private readonly IReadOnlyList<SkillDirectory> _directories;
  private readonly ISkillRegistryAccess _registry;
  private readonly ISkillInstallationStore? _installations;

  public ObservableCollection<SkillRow> Skills { get; } = [];

  [ObservableProperty]
  public partial SkillRow? Selected { get; set; }

  [ObservableProperty]
  public partial string? LoadError { get; set; }

  [ObservableProperty]
  public partial string? ActionError { get; set; }

  [ObservableProperty]
  public partial bool IsLoading { get; set; }

  public IAsyncRelayCommand LoadCommand { get; }

  public IAsyncRelayCommand UninstallCommand { get; }

  public string SummaryText => Skills.Count switch
  {
    0 => "No skills available",
    1 => "1 skill",
    _ => $"{Skills.Count} skills",
  };

  public SkillsViewModel(ISkillCatalog catalog, IReadOnlyList<SkillDirectory> directories,
      ISkillRegistryAccess registry, ISkillInstallationStore? installations = null)
  {
    _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    _directories = directories ?? throw new ArgumentNullException(nameof(directories));
    _registry = registry ?? throw new ArgumentNullException(nameof(registry));
    _installations = installations;
    LoadCommand = new AsyncRelayCommand(LoadAsync);
    UninstallCommand = new AsyncRelayCommand(UninstallAsync, () => Selected is { CanUninstall: true });
  }

  partial void OnSelectedChanged(SkillRow? value)
  {
    ActionError = null;
    UninstallCommand.NotifyCanExecuteChanged();
  }

  /// <summary>Reads the catalog and rebuilds the list. A catalog failure is reported in the
  ///     dialog rather than thrown: the window stays open and the message says why.</summary>
  public async Task LoadAsync()
  {
    IsLoading = true;
    LoadError = null;
    try
    {
      Result<IReadOnlyList<SkillDefinition>> listed = await _catalog.ListAsync();
      if (!listed.IsSuccess)
      {
        LoadError = listed.Error.Message;
        return;
      }

      Dictionary<string, string> sources = await InstallationSourcesAsync();
      Skills.Clear();
      foreach (SkillDefinition skill in listed.Value.OrderBy(s => s.Name, StringComparer.Ordinal))
      {
        Skills.Add(new SkillRow(skill.Name, skill.Description, SourceLabel(skill.Source),
            LocationOf(skill), skill.Source == SkillSource.File ? skill.Origin : null,
            sources.TryGetValue(skill.Name, out string? from) ? from : null));
      }

      OnPropertyChanged(nameof(SummaryText));
      UninstallCommand.NotifyCanExecuteChanged();
    }
    finally
    {
      IsLoading = false;
    }
  }

  /// <summary>Removes the selected file skill's folder and reloads the list.</summary>
  public async Task UninstallAsync()
  {
    if (Selected is not { CanUninstall: true } row || row.Folder is null)
    {
      return;
    }

    ActionError = null;
    Result<string> removed = await _registry.RemoveAsync(row.Folder);
    if (!removed.IsSuccess)
    {
      ActionError = $"Could not remove {row.Name}: {removed.Error.Message}";
      return;
    }

    await LoadAsync();
  }

  /// <summary>The recorded source address per skill name. A store that is absent or fails is
  ///     no provenance to show, never a reason to fail the list.</summary>
  private async Task<Dictionary<string, string>> InstallationSourcesAsync()
  {
    Dictionary<string, string> sources = [];
    if (_installations is null)
    {
      return sources;
    }

    Result<IReadOnlyList<SkillInstallation>> records = await _installations.ListAsync(null);
    if (!records.IsSuccess)
    {
      return sources;
    }

    foreach (SkillInstallation record in records.Value.Where(i => i.Kind == "skill"))
    {
      sources[record.Name] = record.SourceAddress;
    }

    return sources;
  }

  private static string SourceLabel(SkillSource source) =>
      source == SkillSource.BuiltIn ? "built-in" : "installed";

  private static string ScopeLabel(SkillDirectoryScope scope) =>
      scope == SkillDirectoryScope.Global ? "global" : "workspace";

  /// <summary>Where the skill lives: the configured directory and its scope for a file skill
  ///     (falling back to the skill's own folder when it sits outside every configured
  ///     directory), and the app itself for a built-in.</summary>
  private string LocationOf(SkillDefinition skill)
  {
    if (skill.Source == SkillSource.BuiltIn)
    {
      return "shipped with the app";
    }

    string folder = skill.Origin ?? string.Empty;
    SkillDirectory? owner = _directories.FirstOrDefault(d =>
        folder.StartsWith(d.Path, StringComparison.OrdinalIgnoreCase));
    return owner is null ? folder : $"{ScopeLabel(owner.Scope)} directory: {owner.Path}";
  }
}
