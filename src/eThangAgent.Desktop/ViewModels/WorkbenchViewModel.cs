using CommunityToolkit.Mvvm.ComponentModel;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>The workbench's view identities (design D8: six icons for nine views, grouped).
///     <see cref="Workflows"/>, <see cref="Ledger"/>, <see cref="Git"/>, <see cref="GitHub"/> are
///     implemented; the rest are named here so the strip's shape is settled and a later view is
///     a case, not a redesign.
///     <para><see cref="Ledger"/> sits BESIDE <see cref="Workflows"/> (issue #318, stakeholder
///     Q18): the workflow is the design and the ledger is what was LEARNED. Two artifacts with
///     two lifetimes, so each gets its own entry rather than a section inside the other.</para>
///     </summary>
internal enum WorkbenchView
{
  Workflows,
  Ledger,
  Git,
  Files,
  GitHub,
  Database,
}

/// <summary>One icon in the workbench strip.</summary>
internal sealed partial class WorkbenchIconViewModel(WorkbenchView view, string glyph, string tooltip)
    : ObservableObject
{
  public WorkbenchView View { get; } = view;

  public string Glyph { get; } = glyph;

  public string Tooltip { get; } = tooltip;

  /// <summary>Whether this icon is the active one. Set by the shell, never by the icon.</summary>
  [ObservableProperty]
  public partial bool IsActive { get; set; }

  /// <summary>False for a view this slice has not built yet: the icon renders dimmed and
  ///     does not switch. An icon that silently does nothing is worse than one that says
  ///     it is not ready.</summary>
  public bool IsAvailable { get; init; }
}

/// <summary>The right-hand workbench (design D1/D5, issue #8): a PERMANENT column beside
///     the chat with its own icon strip, showing one view at a time.
///     <para>D5 retired the auto-open-on-subagents mechanism: the workbench does not
///     appear and disappear on content, because a pane that vanishes while you are
///     reading it is worse than one you collapse yourself. The chat keeps its full width
///     whenever the workbench is collapsed, and collapsing is the user's choice only.</para>
///     <para>Per-tab (D3): each tab owns one of these, so each tab remembers its own view.</para></summary>
internal sealed partial class WorkbenchViewModel : ObservableObject, IDisposable
{
  public WorkbenchViewModel(
      WorkflowsViewViewModel workflows,
      GitViewViewModel git,
      PullRequestPaneViewModel pullRequests,
      LedgerViewViewModel? ledgers = null)
  {
    Workflows = workflows ?? throw new ArgumentNullException(nameof(workflows));
    Git = git ?? throw new ArgumentNullException(nameof(git));
    PullRequests = pullRequests ?? throw new ArgumentNullException(nameof(pullRequests));
    Ledgers = ledgers ?? LedgerViewViewModel.CreateUnavailable();
    Icons =
    [
      new WorkbenchIconViewModel(WorkbenchView.Workflows, "\U0001F5C2", "Workflows") { IsAvailable = true },
      new WorkbenchIconViewModel(WorkbenchView.Ledger, "\U0001F9EA", "Scientific-method ledger") { IsAvailable = true },
      new WorkbenchIconViewModel(WorkbenchView.Git, "\U0001F33F", "Git status and diff") { IsAvailable = true },
      new WorkbenchIconViewModel(WorkbenchView.Files, "\U0001F4C4", "File tree (not yet built)"),
      new WorkbenchIconViewModel(WorkbenchView.GitHub, "\U0001F50D", "Pull requests and CI") { IsAvailable = true },
      new WorkbenchIconViewModel(WorkbenchView.Database, "\U0001F6E2", "App database (not yet built)"),
    ];
    Select(WorkbenchView.Workflows);
  }

  /// <summary>The workflow view (D5): the workspace's workflow definitions, the selected one's
  ///     runs, the selected run's graph, and the script the graph renders. Read-only by design -
  ///     editing happens in the script file, through the workflow tool.</summary>
  public WorkflowsViewViewModel Workflows { get; }

  /// <summary>The scientific-method ledger view (issue #318): the workspace's experiment ledgers,
  ///     each with its open-prediction count, and the records inside one. Its OWN rail entry
  ///     beside Workflows (Q18) - two artifacts, two lifetimes.
  ///     <para>Read-only (D1): the ledger is written by sessions through the experiment tool, and
  ///     the view has no writer to offer.</para></summary>
  public LedgerViewViewModel Ledgers { get; }

  /// <summary>The git status and diff view (issue #9): branch, working-tree changes, and
  ///     the selected path's diff, refreshed by a watch over the workspace root.</summary>
  public GitViewViewModel Git { get; }

  /// <summary>The GitHub view (issue #10): the repository's open pull requests, one PR's
  ///     detail, and a create form. Slower realtime than the other views by design - every
  ///     read spawns the gh CLI, so it polls on a long interval and only while visible.</summary>
  public PullRequestPaneViewModel PullRequests { get; }

  public IReadOnlyList<WorkbenchIconViewModel> Icons { get; }

  /// <summary>Whether the workbench column is showing. Defaults to open so the feature is
  ///     discoverable on first run; the user's collapse is what closes it (D5).</summary>
  [ObservableProperty]
  public partial bool IsOpen { get; set; } = true;

  /// <summary>The currently selected view.</summary>
  [ObservableProperty]
  public partial WorkbenchView SelectedView { get; private set; }

  /// <summary>True while the Workflows view is the selected one, so the view can swap content
  ///     without a converter per view.</summary>
  public bool IsWorkflowsSelected => SelectedView == WorkbenchView.Workflows;

  /// <summary>True while the ledger view is the selected one (issue #318).</summary>
  public bool IsLedgerSelected => SelectedView == WorkbenchView.Ledger;

  /// <summary>True while the git view is the selected one.</summary>
  public bool IsGitSelected => SelectedView == WorkbenchView.Git;

  /// <summary>True while the GitHub view is the selected one.</summary>
  public bool IsGitHubSelected => SelectedView == WorkbenchView.GitHub;

  /// <summary>Selects a view. Unavailable views are ignored (their icons say so).
  ///     Selecting a view starts its realtime sources; a view nobody is looking at has
  ///     no reason to watch or poll.
  ///     <para>Also opens the workbench: picking an icon while collapsed is a request to
  ///     see it.</para></summary>
  public void Select(WorkbenchView view)
  {
    WorkbenchIconViewModel? icon = Icons.FirstOrDefault(i => i.View == view);
    if (icon is null || !icon.IsAvailable)
    {
      return;
    }

    SelectedView = view;
    foreach (WorkbenchIconViewModel candidate in Icons)
    {
      candidate.IsActive = candidate.View == view;
    }

    OnPropertyChanged(nameof(IsWorkflowsSelected));
    OnPropertyChanged(nameof(IsLedgerSelected));
    OnPropertyChanged(nameof(IsGitSelected));
    OnPropertyChanged(nameof(IsGitHubSelected));
    IsOpen = true;

    // Only the SELECTED view runs its realtime source. The GitHub view spawns a subprocess
    // per tick, so leaving it started while another view is on screen would cost real work
    // for nothing - the pane stops the moment it stops being looked at.
    if (view != WorkbenchView.GitHub)
    {
      PullRequests.Stop();
    }

    if (view == WorkbenchView.Workflows)
    {
      Workflows.Start();
      _ = Workflows.RefreshAsync(CancellationToken.None);
    }

    if (view == WorkbenchView.Ledger)
    {
      Ledgers.Start();
      _ = Ledgers.RefreshAsync(CancellationToken.None);
    }

    if (view == WorkbenchView.Git)
    {
      // Start() runs the first read; the watcher then keeps it current.
      Git.Start();
    }

    if (view == WorkbenchView.GitHub)
    {
      // Start() runs the first read AND starts the slow poll; it stops when the view is
      // deselected (above), when the workbench collapses, or when the tab closes.
      PullRequests.Start();
    }
  }

  /// <summary>A collapsed workbench shows no view, so no view keeps running: the GitHub
  ///     poll is the one realtime source with a cost outside the process.</summary>
  partial void OnIsOpenChanged(bool value)
  {
    if (!value)
    {
      PullRequests.Stop();
    }
  }

  public void Dispose()
  {
    Workflows.Dispose();
    Ledgers.Dispose();
    Git.Dispose();
    PullRequests.Dispose();
  }
}
