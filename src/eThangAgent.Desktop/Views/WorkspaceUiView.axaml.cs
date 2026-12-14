using Avalonia.Controls;

namespace eThangAgent.Desktop.Views;

/// <summary>The workspace's own UI, hosted as a tab.
///     <para>THE CONTROL IS A BROWSER, NOT A BRIDGE. Everything the page can do it does over
///     HTTP against the harness's own origin, so this view has no code of its own beyond the
///     markup that places it.</para></summary>
internal sealed partial class WorkspaceUiView : UserControl
{
  /// <summary>Creates the view.</summary>
  public WorkspaceUiView() => InitializeComponent();
}
