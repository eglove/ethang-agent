using CommunityToolkit.Mvvm.ComponentModel;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>The workspace tab strip's view identities, in the order the strip shows them.
///     <para>THEY REPLACE THE RAIL'S ICON STRIP. The rail was a permanent column beside the
///     chat; these are tabs across the top of the workspace, so the agent grid keeps the full
///     width it had before the rail existed and a workspace view is one click away rather than
///     a column the reader has to keep or collapse.</para>
///     <para>EVERY MEMBER IS A VIEW A READER CAN OPEN. <see cref="Files"/> and
///     <see cref="Database"/> are named because the rail named them and the strip's shape is
///     settled, but each renders its own 'not built yet' state rather than a blank pane - the
///     same rule the rail followed for an icon it could not honour.</para></summary>
internal enum WorkspaceView
{
  /// <summary>The workspace's own interface, when it authored one. It is the FIRST tab because
  ///     it is the workspace's face: a workspace that built itself a UI opens on the thing it
  ///     built, and the agents that maintain it are one click away.</summary>
  Ui,

  /// <summary>The agent grid: every agent this workspace is running, one cell each.</summary>
  Agents,

  /// <summary>The workspace's workflows, their runs, and the selected run's live log.</summary>
  Workflows,

  /// <summary>The scientific-method ledger: what the workspace has learned.</summary>
  Ledger,

  /// <summary>The working tree's branch, changes and diff.</summary>
  Git,

  /// <summary>The repository's pull requests and their checks.</summary>
  GitHub,

  /// <summary>The workspace's file tree. Not built yet.</summary>
  Files,

  /// <summary>The app's own database. Not built yet.</summary>
  Database,
}

/// <summary>One tab in the workspace's top strip.</summary>
/// <param name="view">The view the tab opens.</param>
/// <param name="title">The word the tab shows.</param>
/// <param name="tooltip">What the tab opens, on hover.</param>
internal sealed partial class WorkspaceTabStripItem(WorkspaceView view, string title, string tooltip)
    : ObservableObject
{
  /// <summary>The view the tab opens.</summary>
  public WorkspaceView View { get; } = view;

  /// <summary>The word the tab shows.</summary>
  public string Title { get; } = title;

  /// <summary>What the tab opens.</summary>
  public string Tooltip { get; } = tooltip;

  /// <summary>Whether this tab is the selected one. Set by the tab, never by the item.</summary>
  [ObservableProperty]
  public partial bool IsSelected { get; set; }
}
