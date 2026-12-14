using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>The workspace's view selector: the top tab strip and the one view it shows.
///     <para>IT WAS A RAIL AND IS NOW A STRIP. The rail was a permanent column beside the agent
///     grid with its own icon strip; the strip puts the same views across the top of the
///     workspace and gives the grid the full width back, so a view is one click away instead of
///     a column the reader has to keep open or collapse.</para>
///     <para>ONE VIEW AT A TIME, AND ONLY THE SELECTED ONE RUNS ITS REALTIME SOURCE. A view
///     nobody is looking at has no reason to watch or poll, and the GitHub view spawns a
///     subprocess per tick - so selecting a view starts its source and deselecting stops it.
///     </para>
///     <para>Per-tab: each workspace tab owns one of these, so each remembers its own view.
///     </para></summary>
internal sealed partial class WorkbenchViewModel : ObservableObject, IDisposable
{
  public WorkbenchViewModel(
      WorkflowsViewViewModel workflows,
      GitViewViewModel git,
      PullRequestPaneViewModel pullRequests,
      LedgerViewViewModel? ledgers = null,
      WorkspaceUiViewModel? ui = null)
  {
    Workflows = workflows ?? throw new ArgumentNullException(nameof(workflows));
    Git = git ?? throw new ArgumentNullException(nameof(git));
    PullRequests = pullRequests ?? throw new ArgumentNullException(nameof(pullRequests));
    Ledgers = ledgers ?? LedgerViewViewModel.CreateUnavailable();
    Ui = ui;
    Tabs =
    [
      new WorkspaceTabStripItem(WorkspaceView.Agents, "Agents", "The agents running in this workspace"),
      new WorkspaceTabStripItem(WorkspaceView.Workflows, "Workflows", "Workflows, their runs, and the selected run's log"),
      new WorkspaceTabStripItem(WorkspaceView.Ledger, "Ledger", "The scientific-method ledger: what this workspace has learned"),
      new WorkspaceTabStripItem(WorkspaceView.Git, "Git", "Branch, working-tree changes, and the selected path's diff"),
      new WorkspaceTabStripItem(WorkspaceView.GitHub, "GitHub", "Open pull requests and their checks"),
      new WorkspaceTabStripItem(WorkspaceView.Files, "Files", "The workspace's file tree (not yet built)"),
      new WorkspaceTabStripItem(WorkspaceView.Database, "Database", "The app's own database (not yet built)"),
    ];

    // THE WORKSPACE'S OWN UI COMES FIRST, and only when the workspace authored one: a tab that
    // exists for every workspace would offer a page that cannot load. The tab is added and
    // removed as the entry file comes and goes, so a UI written while the window is open gets
    // its tab without the window being reopened.
    if (ui is { HasUi: true })
    {
      Tabs.Insert(0, UiTab());
    }

    ui?.PropertyChanged += OnUiChanged;

    Select(WorkspaceView.Agents);
  }

  /// <summary>The workflow view: the workspace's workflow definitions, the selected one's runs,
  ///     the selected run's graph and log, and the script the graph renders. Read-only by design -
  ///     editing happens in the script file, through the workflow tool.</summary>
  public WorkflowsViewViewModel Workflows { get; }

  /// <summary>The scientific-method ledger view: the workspace's experiment ledgers, each with
  ///     its open-prediction count, and the records inside one.
  ///     <para>Read-only: the ledger is written by sessions through the experiment tool, and the
  ///     view has no writer to offer.</para></summary>
  public LedgerViewViewModel Ledgers { get; }

  /// <summary>The git status and diff view: branch, working-tree changes, and the selected
  ///     path's diff, refreshed by a watch over the workspace root.</summary>
  public GitViewViewModel Git { get; }

  /// <summary>The GitHub view: the repository's open pull requests, one PR's detail, and a
  ///     create form. Slower realtime than the other views by design - every read spawns the gh
  ///     CLI, so it polls on a long interval and only while visible.</summary>
  public PullRequestPaneViewModel PullRequests { get; }

  /// <summary>This workspace's own UI, or null when it authored none.</summary>
  public WorkspaceUiViewModel? Ui { get; }

  /// <summary>Every tab the strip shows, in the order it shows them. Observable, because
  ///     the workspace's own UI tab appears and disappears with the entry file.</summary>
  public ObservableCollection<WorkspaceTabStripItem> Tabs { get; }

  /// <summary>The currently selected view.</summary>
  [ObservableProperty]
  public partial WorkspaceView SelectedView { get; private set; }

  /// <summary>True while the workspace's own UI is the selected view.</summary>
  public bool IsUiSelected => SelectedView == WorkspaceView.Ui;

  /// <summary>True while the agent grid is the selected view, which is the default: a
  ///     workspace opens on the agents it is running.</summary>
  public bool IsAgentsSelected => SelectedView == WorkspaceView.Agents;

  /// <summary>True while the Workflows view is the selected one, so the view can swap content
  ///     without a converter per view.</summary>
  public bool IsWorkflowsSelected => SelectedView == WorkspaceView.Workflows;

  /// <summary>True while the ledger view is the selected one.</summary>
  public bool IsLedgerSelected => SelectedView == WorkspaceView.Ledger;

  /// <summary>True while the git view is the selected one.</summary>
  public bool IsGitSelected => SelectedView == WorkspaceView.Git;

  /// <summary>True while the GitHub view is the selected one.</summary>
  public bool IsGitHubSelected => SelectedView == WorkspaceView.GitHub;

  /// <summary>True while a view this slice has not built is the selected one, so the strip
  ///     renders one honest sentence instead of a blank pane.</summary>
  public bool IsUnbuiltSelected => SelectedView is WorkspaceView.Files or WorkspaceView.Database;

  /// <summary>The sentence an unbuilt view shows: which view it is, and that it is not built.
  ///     <para>AN EMPTY PANE READS AS A FAILURE. A tab that exists and does nothing has to say
  ///     so, or a reader concludes the workspace is broken rather than the feature absent.
  ///     </para></summary>
  public string UnbuiltMessage =>
      Unbuilt.TryGetValue(SelectedView, out string? message) ? message : string.Empty;

  /// <summary>The sentence each unbuilt view shows.</summary>
  private static readonly Dictionary<WorkspaceView, string> Unbuilt = new()
  {
    [WorkspaceView.Files] = "The file tree is not built yet.",
    [WorkspaceView.Database] = "The database view is not built yet.",
  };

  /// <summary>Selects a view. Selecting a view starts its realtime source; a view nobody is
  ///     looking at has no reason to watch or poll.</summary>
  /// <param name="view">The view to show.</param>
  public void Select(WorkspaceView view)
  {
    SelectedView = view;
    foreach (WorkspaceTabStripItem tab in Tabs)
    {
      tab.IsSelected = tab.View == view;
    }

    OnPropertyChanged(nameof(IsUiSelected));
    OnPropertyChanged(nameof(IsAgentsSelected));
    OnPropertyChanged(nameof(IsWorkflowsSelected));
    OnPropertyChanged(nameof(IsLedgerSelected));
    OnPropertyChanged(nameof(IsGitSelected));
    OnPropertyChanged(nameof(IsGitHubSelected));
    OnPropertyChanged(nameof(IsUnbuiltSelected));
    OnPropertyChanged(nameof(UnbuiltMessage));

    // THE UI STARTS ON FIRST SELECTION AND NEVER AGAIN. Opening it costs a browser engine, a
    // compiler and a listener, so a workspace whose UI nobody opened pays for none of them.
    if (view == WorkspaceView.Ui && Ui is { HasUi: true })
    {
      _ = Ui.ActivateAsync();
    }

    // Only the SELECTED view runs its realtime source. The GitHub view spawns a subprocess
    // per tick, so leaving it started while another view is on screen would cost real work
    // for nothing - the pane stops the moment it stops being looked at.
    if (view != WorkspaceView.GitHub)
    {
      PullRequests.Stop();
    }

    if (view == WorkspaceView.Workflows)
    {
      Workflows.Start();
      _ = Workflows.RefreshAsync(CancellationToken.None);
    }

    if (view == WorkspaceView.Ledger)
    {
      Ledgers.Start();
      _ = Ledgers.RefreshAsync(CancellationToken.None);
    }

    if (view == WorkspaceView.Git)
    {
      // Start() runs the first read; the watcher then keeps it current.
      Git.Start();
    }

    if (view == WorkspaceView.GitHub)
    {
      // Start() runs the first read AND starts the slow poll; it stops when the view is
      // deselected or when the tab closes.
      PullRequests.Start();
    }
  }

  /// <summary>The UI the workspace authors, as a tab in the strip.</summary>
  /// <returns>The tab.</returns>
  private static WorkspaceTabStripItem UiTab() =>
      new(WorkspaceView.Ui, "UI", "This workspace's own interface, served by the harness");

  /// <summary>Follows the workspace's UI as it appears and disappears.</summary>
  private void OnUiChanged(object? sender, PropertyChangedEventArgs e)
  {
    if (e.PropertyName != nameof(WorkspaceUiViewModel.HasUi))
    {
      return;
    }

    SyncUiTab();
  }

  /// <summary>Adds the UI tab when the workspace authors a UI and removes it when it stops
  ///     authoring one. A tab that was showing a UI that went away falls back to the agents,
  ///     because the view it named no longer exists.</summary>
  private void SyncUiTab()
  {
    WorkspaceTabStripItem? tab = Tabs.FirstOrDefault(item => item.View == WorkspaceView.Ui);
    bool authored = Ui is { HasUi: true };
    if (authored && tab is null)
    {
      Tabs.Insert(0, UiTab());
    }
    else if (!authored && tab is not null)
    {
      _ = Tabs.Remove(tab);
      if (SelectedView == WorkspaceView.Ui)
      {
        Select(WorkspaceView.Agents);
      }
    }
  }

  public void Dispose()
  {
    Ui?.PropertyChanged -= OnUiChanged;

    Workflows.Dispose();
    Ledgers.Dispose();
    Git.Dispose();
    PullRequests.Dispose();
  }
}
