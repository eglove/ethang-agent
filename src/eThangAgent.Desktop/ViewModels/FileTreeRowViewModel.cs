using CommunityToolkit.Mvvm.ComponentModel;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>One entry of a directory listing: its path, its name, whether it is a directory,
///     and whether a directory holds anything to open.</summary>
internal sealed record FileTreeEntry(string FullPath, string Name, bool IsDirectory, bool HasChildren);

/// <summary>One row of the Files view's tree: a directory or a file at a depth in the tree.
///     <para>THE TREE IS A FLAT LIST. Rows carry their own depth and the view indents by it,
///     so expanding a directory is an insert and collapsing it is a remove — no nested
///     collection to keep in sync, and the whole visible tree is one collection.</para></summary>
internal sealed partial class FileTreeRowViewModel : ObservableObject
{
  /// <summary>How far one level of the tree indents, in device-independent pixels.</summary>
  internal const double IndentPerLevel = 14;

  /// <summary>Programmer-error guard: the path and the name are non-empty and the depth is not
  ///     negative.</summary>
  /// <param name="fullPath">The entry's absolute path.</param>
  /// <param name="name">The entry's own name, without its directory.</param>
  /// <param name="isDirectory">Whether the entry is a directory.</param>
  /// <param name="depth">How deep in the tree the row sits; the root's children are depth 0.</param>
  /// <param name="hasChildren">Whether a directory holds anything; false for a file.</param>
  public FileTreeRowViewModel(string fullPath, string name, bool isDirectory, int depth, bool hasChildren)
  {
    ArgumentException.ThrowIfNullOrEmpty(fullPath);
    ArgumentException.ThrowIfNullOrEmpty(name);
    ArgumentOutOfRangeException.ThrowIfNegative(depth);
    FullPath = fullPath;
    Name = name;
    IsDirectory = isDirectory;
    Depth = depth;
    HasChildren = hasChildren;
  }

  /// <summary>The entry's absolute path.</summary>
  public string FullPath { get; }

  /// <summary>The entry's own name, without its directory.</summary>
  public string Name { get; }

  /// <summary>Whether the entry is a directory.</summary>
  public bool IsDirectory { get; }

  /// <summary>How deep in the tree the row sits; the root's children are depth 0.</summary>
  public int Depth { get; }

  /// <summary>Whether a directory holds anything; false for a file.</summary>
  public bool HasChildren { get; }

  /// <summary>The width the row is indented by, in device-independent pixels.</summary>
  public double IndentWidth => Depth * IndentPerLevel;

  /// <summary>True while the directory is open, so its children are in the list.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(Glyph))]
  public partial bool IsExpanded { get; set; }

  /// <summary>True while this row is the selected one.</summary>
  [ObservableProperty]
  public partial bool IsSelected { get; set; }

  /// <summary>The twisty a directory carries: open or closed. A file carries none, and so does
  ///     a directory with nothing in it.</summary>
  public string Glyph => (IsDirectory, HasChildren, IsExpanded) switch
  {
    (true, true, true) => "\u25BE",
    (true, true, false) => "\u25B8",
    _ => string.Empty,
  };
}
