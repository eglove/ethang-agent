using Avalonia.Controls;
using eThangAgent.WorkspaceUi.ACL;

// This workspace's own interface: a dashboard over what the harness knows about it.
//
// The control is built in this process against the same Avalonia the desktop runs and is
// handed the workspace's seams directly - no port, no token, no HTTP client. Everything
// below is ordinary C# against those seams.

public sealed class WorkspaceUi : IWorkspaceUiEntry
{
  public Control Create(IWorkspaceUiContext context) => new Dashboard(context);
}
