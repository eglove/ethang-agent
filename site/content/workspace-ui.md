---
title: Workspace UI
summary: A workspace can carry its own interface: C# compiled into the desktop, handed the workspace's seams.
group: Guide
order: "07"
---

A workspace can carry its own interface: C# source the harness compiles and loads into the desktop, where it becomes an Avalonia control in the workspace's own tab. The control is built against the same assemblies the desktop runs and is handed the workspace's seams directly, so it reads and acts through what the harness's own views use - no port, no token and no HTTP client between them.

## The declaration is one file

`.ethang/ui/Main.cs` is the whole of it. A workspace with that file has a UI and one without has none - nothing is switched on, registered or configured. Every other `.cs` file under `.ethang/ui` is compiled with it, except anything under a `bin` or `obj` directory.

A UI tab appears in the workspace's tab strip as soon as `Main.cs` exists - no restart - and disappears when the file is removed. The UI defines exactly one public class implementing `IWorkspaceUiEntry`.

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

## What it is handed

`Create` receives an `IWorkspaceUiContext`: the workspace it belongs to and the same seams the desktop's own views read and act through - git, the ledger, workflows, the database, state, usage, files, agents and navigation. Everything it returns is a `Result<T>`: branch on `IsSuccess` and show `Error.Message` rather than throwing.

The [context reference](/docs/workspace-ui-context) lists every member.

## The dependencies are the desktop's own

Nothing is installed in the workspace: no project file, no package restore, no build step. The harness compiles the source with Roslyn against the assemblies the desktop already ships, so a UI imports the same versions the window is running - Avalonia, Lucide icons, CommunityToolkit.Mvvm, AvaloniaEdit, the data grid, MarkView and the harness's own domain assemblies.

Saving a file recompiles the source and swaps the control. When the compile fails, the panel shows the compiler's own message instead of the control.

## Checking the source without the desktop

`ethang-agent --ui-check <workspace>` compiles the workspace's `.ethang/ui` source with the desktop's own compiler and prints the answer: `[workspace-ui] compiles`, or the compiler's diagnostics with exit code 1. It opens no window and writes nothing.

:::Callout{tone="note"}
A workspace UI is not a browser page and not a plugin host. The source runs in the desktop process, trusted the way the workspace's own code is, and it reaches agents, workflows and files through the context's seams and nothing else.
:::
