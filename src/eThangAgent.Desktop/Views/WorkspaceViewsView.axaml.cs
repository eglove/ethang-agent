using Avalonia.Controls;

namespace eThangAgent.Desktop.Views;

/// <summary>The workspace's views: one pane at a time, selected by the window's strip.
///     <para>THE VIEWS ARE THE WORKSPACE'S, not an agent's: the panes read the workspace's own
///     services through their view-models and exist before any agent is open.</para></summary>
internal partial class WorkspaceViewsView : UserControl
{
  public WorkspaceViewsView() => InitializeComponent();
}
