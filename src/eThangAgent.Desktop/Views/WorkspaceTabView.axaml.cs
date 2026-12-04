using Avalonia.Controls;
using Avalonia.Interactivity;
using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Views;

/// <summary>A workspace tab: a strip of workspace views across the top, and the selected one
///     filling the tab beneath it.
///     <para>THE STRIP REPLACED THE RAIL. The rail was a permanent column beside the agent grid
///     with its own icon strip and a collapse control; the strip gives the grid the full width
///     back and puts every workspace view one click away.</para>
///     <para>The agent grid's geometry comes from <see cref="AgentGridLayout"/> - a pure
///     function - and is applied on every layout pass, so the view never re-derives it and the
///     arithmetic is testable without a window.</para>
///     <para>Each cell hosts an unchanged <see cref="AgentView"/>, so every agent renders
///     live (D3) and carries its own chat input (D4) with no per-cell special casing.</para></summary>
internal partial class WorkspaceTabView : UserControl
{
  private AgentTabViewModel? Vm => DataContext as AgentTabViewModel;

  public WorkspaceTabView() => InitializeComponent();

  /// <summary>Selects the workspace view one tab names. The view-model starts that view's
  ///     realtime source and stops the one that was showing, so a pane nobody is looking at
  ///     costs nothing.</summary>
  private void OnWorkspaceTabClick(object? sender, RoutedEventArgs e)
  {
    if (sender is Button { Tag: WorkspaceView view } && Vm is { } vm)
    {
      vm.Workbench.Select(view);
    }
  }

  /// <summary>Git view change-row click (issue #9): renders that path's diff. The row's Tag
  ///     carries the path a diff can be asked for (a rename's NEW path), so the view never has
  ///     to parse porcelain text.
  ///     <para>Fire-and-forget by design: the read is a git invocation, and blocking the click
  ///     handler on it would freeze the shell for the query's duration.</para></summary>
  private void OnGitChangeClick(object? sender, RoutedEventArgs e)
  {
    if (sender is Button { Tag: string path } && Vm is { } vm)
    {
      _ = vm.Workbench.Git.SelectAsync(path, CancellationToken.None);
    }
  }

  /// <summary>GitHub view PR-row click (issue #10): loads that PR's body into the detail
  ///     area. The row's Tag carries the NUMBER, so the view never parses the display line.
  ///     <para>Fire-and-forget by design: the read is a gh subprocess, and blocking the click
  ///     handler on it would freeze the shell for the call's duration.</para></summary>
  private void OnPullRequestClick(object? sender, RoutedEventArgs e)
  {
    if (sender is Button { Tag: int number } && Vm is { } vm)
    {
      _ = vm.Workbench.PullRequests.SelectAsync(number, CancellationToken.None);
    }
  }

  /// <summary>Opens the create form seeded with the branches already on screen: the
  ///     checked-out branch as HEAD and its base as BASE, so the ordinary case is a title and
  ///     a click. Both come from the statusline's own branch facts rather than a new read.</summary>
  private void OnNewPullRequestClick(object? sender, RoutedEventArgs e)
  {
    if (Vm is not { } vm)
    {
      return;
    }

    vm.Workbench.PullRequests.BeginCreate(vm.ViewModel.Status.Branch, vm.Workbench.Git.SuggestedBaseBranch);
  }

  /// <summary>Sends the create request. Fire-and-forget for the same reason as the PR row:
  ///     the CLI runs a network call, and the form's error slot is what reports a refusal.</summary>
  private void OnSubmitPullRequestClick(object? sender, RoutedEventArgs e)
  {
    if (Vm is { } vm)
    {
      _ = vm.Workbench.PullRequests.SubmitCreateAsync(CancellationToken.None);
    }
  }

  /// <summary>Closes the create form without sending anything.</summary>
  private void OnCancelPullRequestClick(object? sender, RoutedEventArgs e) =>
      Vm?.Workbench.PullRequests.CancelCreate();

  /// <summary>Opens one ledger's records (issue #318 D2): the view has no other action, because
  ///     the ledger is written by sessions through the experiment tool and this pane is read-only
  ///     (D1).
  ///     <para>Fire-and-forget by design, like the ledger view's own read: the read goes to the
  ///     database, and blocking the click handler on it would freeze the shell for its duration.
  ///     The view-model records its own refusal in <c>LoadError</c>, so there is no outcome here
  ///     for a caller to act on.</para></summary>
  private void OnLedgerOpenClick(object? sender, RoutedEventArgs e)
  {
    if (sender is Button { Tag: LedgerCardViewModel card } && Vm is { } vm)
    {
      _ = vm.Workbench.Ledgers.SelectAsync(card, CancellationToken.None);
    }
  }

  /// <summary>Closes one agent card through the grid's close seam: the shell stops the agent
  ///     and releases its host, then removes the card. A grid hosted with no shell renders no
  ///     close control, so an absent seam is a no-op rather than a half-close.</summary>
  private void OnDismissCellClick(object? sender, RoutedEventArgs e)
  {
    if (sender is Button { Tag: AgentCellViewModel cell } && Vm?.CloseCellRequested is { } request)
    {
      _ = request(cell);
    }
  }
}
