using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>One changed file as a row of the change list: its status glyph, its path, and its
///     line totals.
///     <para><see cref="Scope"/> names the side of the index a working-tree row's patch is read
///     against, and <see cref="CommitSha"/> names the commit a history row belongs to. Exactly
///     one of them is set, and which one decides how the diff is asked for.</para></summary>
internal sealed partial class GitChangeRowViewModel : ObservableObject
{
  public GitChangeRowViewModel(GitWorkingFile file, GitPatchScope? scope, string? commitSha = null)
  {
    ArgumentNullException.ThrowIfNull(file);
    Path = file.Path;
    OldPath = file.OldPath;
    State = file.State;
    Additions = file.Additions;
    Deletions = file.Deletions;
    Scope = scope;
    CommitSha = commitSha;
  }

  /// <summary>The path the change is at now.</summary>
  public string Path { get; }

  /// <summary>The path the file had before a rename or a copy; null otherwise.</summary>
  public string? OldPath { get; }

  /// <summary>What happened to the file.</summary>
  public GitFileState State { get; }

  /// <summary>Lines the change adds.</summary>
  public int Additions { get; }

  /// <summary>Lines the change removes.</summary>
  public int Deletions { get; }

  /// <summary>The side of the index the patch is read against; null for a commit's file.</summary>
  public GitPatchScope? Scope { get; }

  /// <summary>The commit the file belongs to; null for a working-tree change.</summary>
  public string? CommitSha { get; }

  /// <summary>True while this row is the one the diff pane is showing.</summary>
  [ObservableProperty]
  public partial bool IsSelected { get; set; }

  /// <summary>The one-letter status glyph.</summary>
  public string Glyph => State switch
  {
    GitFileState.Modified => "M",
    GitFileState.Added => "A",
    GitFileState.Deleted => "D",
    GitFileState.Renamed => "R",
    GitFileState.Copied => "C",
    GitFileState.Untracked => "U",
    GitFileState.Conflicted => "!",
    GitFileState.TypeChanged => "T",
    _ => "M",
  };

  /// <summary>The path as the row shows it: a rename names both ends.</summary>
  public string DisplayPath => OldPath is { Length: > 0 } old ? $"{old} \u2192 {Path}" : Path;

  /// <summary>The line totals, '+N \u2212M', or empty when the file has neither.</summary>
  public string Counts => GitDiffViewModel.Counts(Additions, Deletions);

  /// <summary>True while the row has line totals to show.</summary>
  public bool HasCounts => Additions > 0 || Deletions > 0;

  /// <summary>The same row marked selected or not, so a refresh can keep the selection.
  ///     <para>A new row is built for every refresh rather than mutating the old one: the
  ///     status, the totals, and the state are all facts about one read of the repository, and
  ///     a row that mixed two reads would describe a repository that never existed.</para></summary>
  /// <param name="selected">Whether the row is the selected one.</param>
  public GitChangeRowViewModel WithSelected(bool selected)
  {
    IsSelected = selected;
    return this;
  }

  /// <summary>Formats the row's line totals for tests and display.</summary>
  /// <param name="additions">Lines added.</param>
  /// <param name="deletions">Lines removed.</param>
  internal static string FormatCounts(int additions, int deletions)
      => string.Create(CultureInfo.InvariantCulture, $"+{additions} \u2212{deletions}");
}
