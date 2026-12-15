using Avalonia.Controls;

namespace eThangAgent.Desktop.Views;

/// <summary>The workspace's own UI, hosted as a tab.
///     <para>THE CONTROL IS THE WORKSPACE'S OWN. The view-model compiles the workspace's
///     source and hands back the Avalonia control it built, so this view has no code of its
///     own beyond placing it.</para></summary>
internal sealed partial class WorkspaceUiView : UserControl
{
  /// <summary>Creates the view.</summary>
  public WorkspaceUiView() => InitializeComponent();
}
