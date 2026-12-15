using Avalonia.Controls;

namespace eThangAgent.WorkspaceUi.ACL;

/// <summary>The one type a workspace UI defines: the harness creates it and asks for the
///     control its tab shows.
///     <para>EXACTLY ONE PUBLIC TYPE IN THE UI'S SOURCE IMPLEMENTS THIS. A source that
///     defines none or several is refused, so what the tab shows is never a guess.</para>
///     </summary>
public interface IWorkspaceUiEntry
{
  /// <summary>Builds the control the tab shows.</summary>
  /// <param name="context">The workspace's seams, resolved by the host.</param>
  /// <returns>The control to place in the window.</returns>
  Control Create(IWorkspaceUiContext context);
}
