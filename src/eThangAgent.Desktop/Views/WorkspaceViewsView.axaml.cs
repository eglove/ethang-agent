using Avalonia.Controls;
using Avalonia.Interactivity;
using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Views;

/// <summary>The workspace's views: one pane at a time, selected by the window's strip.
///     <para>THE VIEWS ARE THE WORKSPACE'S, not an agent's: the panes read the workspace's own
///     services through their view-models and exist before any agent is open.</para></summary>
internal partial class WorkspaceViewsView : UserControl
{
  private WorkbenchViewModel? Vm => DataContext as WorkbenchViewModel;

  public WorkspaceViewsView() => InitializeComponent();

  /// <summary>GitHub view PR-row click (issue #10): loads that PR's body into the detail
  ///     area. The row's Tag carries the NUMBER, so the view never parses the display line.
  ///     <para>Fire-and-forget by design: the read is a gh subprocess, and blocking the click
  ///     handler on it would freeze the shell for the call's duration.</para></summary>
  private void OnPullRequestClick(object? sender, RoutedEventArgs e)
  {
    if (sender is Button { Tag: int number } && Vm is { } vm)
    {
      _ = vm.PullRequests.SelectAsync(number, CancellationToken.None);
    }
  }

  /// <summary>Opens the create form seeded with the branches already on screen: the
  ///     checked-out branch as HEAD and its base as BASE, so the ordinary case is a title and
  ///     a click. Both come from the git view's own read rather than a second query.</summary>
  private void OnNewPullRequestClick(object? sender, RoutedEventArgs e)
  {
    if (Vm is not { } vm)
    {
      return;
    }

    vm.PullRequests.BeginCreate(vm.Git.Branch, vm.Git.SuggestedBaseBranch);
  }

  /// <summary>Sends the create request. Fire-and-forget for the same reason as the PR row:
  ///     the CLI runs a network call, and the form's error slot is what reports a refusal.</summary>
  private void OnSubmitPullRequestClick(object? sender, RoutedEventArgs e)
  {
    if (Vm is { } vm)
    {
      _ = vm.PullRequests.SubmitCreateAsync(CancellationToken.None);
    }
  }

  /// <summary>Closes the create form without sending anything.</summary>
  private void OnCancelPullRequestClick(object? sender, RoutedEventArgs e) =>
      Vm?.PullRequests.CancelCreate();

}
