using Avalonia.Controls;
using Avalonia.Interactivity;
using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Views;

/// <summary>The workspace's Files view: the file tree, the search results, and the selected
///     file's viewer.
///     <para>EVERY ACTION IS A SELECTION OR A READ. Each click starts a read and returns rather
///     than blocking the shell for its duration.</para></summary>
internal partial class FilesView : UserControl
{
  private FilesViewViewModel? Vm => DataContext as FilesViewViewModel;

  public FilesView() => InitializeComponent();

  /// <summary>Opens or closes a directory, or shows a file. The row's Tag carries the row
  ///     itself, so the view never parses a path out of display text.</summary>
  private void OnRowClick(object? sender, RoutedEventArgs e)
  {
    if (sender is Button { Tag: FileTreeRowViewModel row } && Vm is { } vm)
    {
      _ = vm.SelectAsync(row);
    }
  }

  /// <summary>Shows the file a search result points at, at its line when it names one.</summary>
  private void OnResultClick(object? sender, RoutedEventArgs e)
  {
    if (sender is Button { Tag: FileSearchRowViewModel row } && Vm is { } vm)
    {
      _ = vm.OpenSearchResultAsync(row);
    }
  }

  /// <summary>Copies the row's workspace-relative path, the form a link uses.</summary>
  private void OnCopyRelativePathClick(object? sender, RoutedEventArgs e)
  {
    if (RowPath(sender) is { } path && Vm is { } vm)
    {
      _ = vm.CopyRelativePathAsync(path);
    }
  }

  /// <summary>Copies the row's absolute path.</summary>
  private void OnCopyFullPathClick(object? sender, RoutedEventArgs e)
  {
    if (RowPath(sender) is { } path && Vm is { } vm)
    {
      _ = vm.CopyFullPathAsync(path);
    }
  }

  /// <summary>Opens Explorer with the row's file selected.</summary>
  private void OnOpenInExplorerClick(object? sender, RoutedEventArgs e)
  {
    if (RowPath(sender) is { } path && Vm is { } vm)
    {
      _ = vm.OpenInExplorer(path);
    }
  }

  /// <summary>Opens the row's file with the program Windows associates with its type.</summary>
  private void OnOpenWithDefaultProgramClick(object? sender, RoutedEventArgs e)
  {
    if (RowPath(sender) is { } path && Vm is { } vm)
    {
      _ = vm.OpenWithDefaultProgram(path);
    }
  }

  /// <summary>Copies the open file's workspace-relative path.</summary>
  private void OnViewerCopyRelativePathClick(object? sender, RoutedEventArgs e)
  {
    if (Vm is { Viewer.CurrentPath: { } path } vm)
    {
      _ = vm.CopyRelativePathAsync(path);
    }
  }

  /// <summary>Copies the open file's absolute path.</summary>
  private void OnViewerCopyFullPathClick(object? sender, RoutedEventArgs e)
  {
    if (Vm is { Viewer.CurrentPath: { } path } vm)
    {
      _ = vm.CopyFullPathAsync(path);
    }
  }

  /// <summary>Opens Explorer with the open file selected.</summary>
  private void OnViewerOpenInExplorerClick(object? sender, RoutedEventArgs e)
  {
    if (Vm is { Viewer.CurrentPath: { } path } vm)
    {
      _ = vm.OpenInExplorer(path);
    }
  }

  /// <summary>Opens the open file with the program Windows associates with its type.</summary>
  private void OnViewerOpenWithDefaultProgramClick(object? sender, RoutedEventArgs e)
  {
    if (Vm is { Viewer.CurrentPath: { } path } vm)
    {
      _ = vm.OpenWithDefaultProgram(path);
    }
  }

  /// <summary>The path a row's context menu was opened on: the row's own file, never a path
  ///     parsed out of display text.</summary>
  /// <param name="sender">The menu item that was clicked.</param>
  private static string? RowPath(object? sender) => sender is MenuItem item
      ? item.DataContext switch
      {
        FileTreeRowViewModel row => row.FullPath,
        FileSearchRowViewModel row => row.FullPath,
        _ => null,
      }
      : null;
}
