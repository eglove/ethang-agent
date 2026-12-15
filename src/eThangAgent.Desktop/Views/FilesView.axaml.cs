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
}
