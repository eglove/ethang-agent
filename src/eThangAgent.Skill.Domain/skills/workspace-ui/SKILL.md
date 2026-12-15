---
name: workspace-ui
description: Build a custom workspace interface under .ethang/ui: C# compiled against the desktop's own Avalonia assemblies and handed the workspace's seams directly. Use when the user asks for a workspace UI, a custom panel, a dashboard, or a view over the project's own data.
---
# Workspace UI

A workspace can carry its own interface: C# source the harness compiles and loads into the
desktop, where it becomes an Avalonia control in the workspace's own tab. The control is built
against the same assemblies the desktop runs and is handed the workspace's seams directly, so
it reads what the harness's own views read with no port, no token and no HTTP client between
them.

## The declaration is one file

`.ethang/ui/Main.cs` is the whole of it. A workspace with that file has a UI and one without has
none - nothing is switched on, registered, or configured. Every other `.cs` file under
`.ethang/ui` is compiled with it.

- `.ethang` is the workspace's harness-facing directory: authored content, versioned with the
  project and reviewed with it. The harness reads `ui/` out of it and nothing else, and opening
  a workspace writes nothing into it.
- A UI tab appears in the workspace's tab strip as soon as `Main.cs` exists - no restart - and
  disappears when the file is removed.
- The UI defines exactly one public class implementing `IWorkspaceUiEntry`. The harness creates
  it and asks it for the control the tab shows.

## What the UI is handed

`Create` receives an `IWorkspaceUiContext`: the workspace it belongs to and the same seams the
desktop's own views read through.

| Member | What it answers |
| --- | --- |
| `WorkspaceRoot` | The absolute workspace root. |
| `WorkspaceId` | The stable identity every durable row of this workspace keys on. |
| `Git` | `IGitRepositoryAccess` - branch, changes, history, patches. |
| `Ledger` | `IExperimentLedgerAccess` - the scientific-method ledgers. |
| `Workflows` | `IWorkflowStore` - workflow definitions and their runs. |
| `Database` | `ISelfDatabaseAccess` - the app's own database, read-only. |
| `State` | `IStateStore` - the workspace's durable state keys and events. |
| `Usage` | `IUsageQueries` - model usage and cost. |

The context is the whole contract: a UI resolves nothing and reaches nothing the context does
not name. Everything it returns is a `Result<T>` - branch on `IsSuccess` and show `Error.Message`
rather than throwing.

## The dependencies are the desktop's own

Nothing is installed in the workspace: no project file, no package restore, no build step. The
harness compiles the source with Roslyn against the assemblies the desktop already ships, so a
UI imports the same versions the window is running:

- `Avalonia` and its controls, layout and media namespaces.
- `Lucide.Avalonia` - the icon set, `new LucideIcon { Kind = LucideIconKind.GitBranch }`.
- `CommunityToolkit.Mvvm`, `AvaloniaEdit`, `Avalonia.Controls.DataGrid`, `MarkView`.
- The harness's own domain assemblies - the seams the context names.

Saving a file recompiles the source and swaps the control; the panel's reload asks for the same
rebuild explicitly.

## A minimal UI

`.ethang/ui/Main.cs`:

```csharp
using Avalonia.Controls;
using eThangAgent.WorkspaceUi.ACL;

public sealed class WorkspaceUi : IWorkspaceUiEntry
{
  public Control Create(IWorkspaceUiContext context) => new TextBlock
  {
    Text = context.WorkspaceRoot,
    Margin = new Avalonia.Thickness(16),
  };
}
```

## When the compile fails

The panel shows the compiler's own message instead of the control: a broken UI is still a UI
tab, so the error is what the author reads. Fix the source and the panel recompiles - saving the
file is the trigger, and the panel's reload asks for a rebuild explicitly.

## What a UI is not

- It is not a browser page: nothing is served over HTTP and the same UI does not open in a
  browser.
- It is not a plugin host: the source runs in the desktop process, so it is trusted the way the
  workspace's own code is.
- It is not a writer: the seams it is handed are read-mostly, and a change to the workspace
  belongs to a session, where the harness's tools and gates apply.
