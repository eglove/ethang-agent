using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>The diff pane: the patch lines the editor renders, the document text built from
///     them, and the sentence that stands in for the editor when there is nothing to show.
///     <para>ONE ENTRY PER DOCUMENT LINE. <see cref="Lines"/> and <see cref="Text"/> are
///     written together so the gutter, the background renderer, and the editor always agree
///     about which line is which.</para></summary>
/// <param name="openFile">Opens a file by its workspace-relative path, or null when this host
///     offers none.</param>
internal sealed partial class GitDiffViewModel(Func<string, Task>? openFile = null)
    : ObservableObject
{
  /// <summary>The patch lines, one per document line, in the order the editor shows them.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(HasLines))]
  [NotifyPropertyChangedFor(nameof(ShowsHint))]
  public partial IReadOnlyList<GitPatchLine> Lines { get; private set; } = [];

  /// <summary>The document text: the code of every line, one per line, with no diff prefix.
  ///     The sign and the line numbers live in the gutter so the grammar sees the code it
  ///     expects.</summary>
  [ObservableProperty]
  public partial string Text { get; private set; } = "";

  /// <summary>The heading over the diff: the file's path, or a hint when nothing is selected.</summary>
  [ObservableProperty]
  public partial string Heading { get; private set; } = "DIFF";

  /// <summary>The workspace-relative path of the file the diff shows, or null when the heading
  ///     names no file: a hint, a commit subject, or nothing at all.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(CanOpenFile))]
  public partial string? FilePath { get; private set; }

  /// <summary>True when the heading names a file that can be opened in the Files tab.</summary>
  public bool CanOpenFile => FilePath is { Length: > 0 };

  /// <summary>The line totals, '+12 \u22123', or empty when there are none.</summary>
  [ObservableProperty]
  public partial string Summary { get; private set; } = "";

  /// <summary>Non-null when the patch could not be read.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ShowsHint))]
  public partial string? Error { get; private set; }

  /// <summary>Non-null when there is no text to show: a binary file, a truncated patch, or a
  ///     file that no longer differs.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ShowsHint))]
  public partial string? Notice { get; private set; }

  /// <summary>The file extension the syntax grammar is chosen by, without the dot. Null when
  ///     the file has none.
  ///     <para>It is a property rather than something the view derives from the heading: the
  ///     view would have to parse a path it was handed as display text.</para></summary>
  [ObservableProperty]
  public partial string? LanguageExtension { get; private set; }

  /// <summary>True while the editor has lines to render.</summary>
  public bool HasLines => Lines.Count > 0;

  /// <summary>True when the pane has nothing to say beyond naming what to do: no lines, no
  ///     failure, and no notice.</summary>
  public bool ShowsHint => !HasLines && Notice is null && Error is null;

  /// <summary>Clears the pane back to its empty state under a heading.</summary>
  /// <param name="heading">The heading to show.</param>
  public void Clear(string heading)
  {
    Heading = heading;
    FilePath = null;
    Summary = string.Empty;
    Error = null;
    Notice = null;
    LanguageExtension = null;
    Lines = [];
    Text = string.Empty;
  }

  /// <summary>Renders one file's patch.</summary>
  /// <param name="patch">The patch to show.</param>
  public void Show(GitFilePatch patch)
  {
    ArgumentNullException.ThrowIfNull(patch);
    Heading = patch.Path;
    FilePath = patch.Path;
    Summary = Counts(patch.Additions, patch.Deletions);
    Error = null;
    LanguageExtension = ExtensionOf(patch.Path);
    Lines = patch.Lines;
    Text = string.Join('\n', patch.Lines.Select(line => line.Text));
    Notice = NoticeFor(patch);
  }

  /// <summary>Renders a patch that could not be read.</summary>
  /// <param name="path">The path that was asked for.</param>
  /// <param name="message">Why the read failed.</param>
  public void Fail(string path, string message)
  {
    Heading = path;
    FilePath = path;
    Summary = string.Empty;
    Error = $"diff unavailable: {message}";
    Notice = null;
    LanguageExtension = null;
    Lines = [];
    Text = string.Empty;
  }

  /// <summary>Opens the file the heading names in the Files tab, and does nothing when the
  ///     heading names no file or this host wired no opener.</summary>
  [RelayCommand]
  private Task OpenFileAsync() =>
      openFile is { } open && FilePath is { Length: > 0 } path ? open(path) : Task.CompletedTask;

  /// <summary>The sentence a patch needs when it has no lines to render, or null when the
  ///     editor shows the patch itself.</summary>
  private static string? NoticeFor(GitFilePatch patch) => patch switch
  {
    { IsBinary: true } => "Binary file \u2014 there is no text to show.",
    { IsTruncated: true } => "This diff is longer than the view shows; only its first lines are rendered.",
    { Lines.Count: 0 } => "No differences to show.",
    _ => null,
  };

  /// <summary>The line totals as '+N \u2212M', or empty when the file has neither.</summary>
  internal static string Counts(int additions, int deletions)
      => additions == 0 && deletions == 0
          ? string.Empty
          : string.Create(CultureInfo.InvariantCulture, $"+{additions} \u2212{deletions}");

  /// <summary>The file's extension without the dot, or null when it has none.</summary>
  internal static string? ExtensionOf(string path)
  {
    string extension = Path.GetExtension(path);
    return extension.Length > 1 ? extension[1..] : null;
  }
}
