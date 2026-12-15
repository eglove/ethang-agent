using Avalonia.Controls;
using Avalonia.Interactivity;
using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Views;

/// <summary>The workspace's Git view: the changes / history switch, the lists it selects, and
///     the diff pane.
///     <para>EVERY ACTION IS A SELECTION OR A READ. Nothing here stages, commits, or checks
///     anything out. Each click is a repository read, so the handlers start the read and
///     return rather than blocking the shell for its duration.</para></summary>
internal partial class GitView : UserControl
{
  private GitViewViewModel? Vm => DataContext as GitViewViewModel;

  public GitView() => InitializeComponent();

  /// <summary>Shows the working tree's changes in the left column.</summary>
  private void OnChangesClick(object? sender, RoutedEventArgs e) => Vm?.ShowChanges();

  /// <summary>Shows the repository's history in the left column.</summary>
  private void OnHistoryClick(object? sender, RoutedEventArgs e)
  {
    if (Vm is { } vm)
    {
      _ = vm.ShowHistoryAsync(CancellationToken.None);
    }
  }

  /// <summary>Shows one changed file's diff. The row's Tag carries the row itself, so the view
  ///     never parses a path out of display text.</summary>
  private void OnChangeClick(object? sender, RoutedEventArgs e)
  {
    if (sender is Button { Tag: GitChangeRowViewModel row } && Vm is { } vm)
    {
      _ = vm.SelectChangeAsync(row, CancellationToken.None);
    }
  }

  /// <summary>Shows one commit's files.</summary>
  private void OnCommitClick(object? sender, RoutedEventArgs e)
  {
    if (sender is Button { Tag: GitHistoryRowViewModel row } && Vm is { } vm)
    {
      _ = vm.SelectCommitAsync(row, CancellationToken.None);
    }
  }

  /// <summary>Appends the next page of history.</summary>
  private void OnLoadMoreClick(object? sender, RoutedEventArgs e)
  {
    if (Vm is { } vm)
    {
      _ = vm.LoadMoreHistoryAsync(CancellationToken.None);
    }
  }
}
