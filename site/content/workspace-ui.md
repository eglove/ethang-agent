---
title: Workspace UI
summary: Add a project-specific Avalonia panel to the desktop with C# source in the workspace.
group: Guide
order: "07"
---

A workspace can define its own tab in the desktop. You write Avalonia C# under `.ethang/ui`; the harness compiles it against the desktop's assemblies and gives it the same workspace services the built-in views use.

Use a workspace UI for a project-specific panel, such as a release checklist, a document review view, or a status display over durable state.

## Create the entry point

Create `.ethang/ui/Main.cs` with exactly one public class that implements `IWorkspaceUiEntry`:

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

The harness compiles `Main.cs` and every other `.cs` file under `.ethang/ui`, excluding `bin` and `obj`. One public type must implement `IWorkspaceUiEntry`; none or more than one is refused.

The **UI** tab is always in the strip. Until `Main.cs` exists it shows a placeholder page; creating the file puts your control there without a restart, and removing it brings the placeholder back. Saving a change recompiles and replaces the control. Compiler errors appear in the panel.

## Read and act through the context

`Create` receives an `IWorkspaceUiContext`. It exposes the workspace root and identity plus services for Git, files, durable state, experiments, workflows, agents, usage, the app database, and file navigation.

Operations that can fail return `Result<T>` or a domain record. Check `IsSuccess` and display `Error.Message` when an operation fails.

The [context reference](/docs/workspace-ui-context) lists every member and shows the file, agent, and workflow calls.

![The release panel in the cut-release demo, showing the main branch, two changed files, the next tag, six completed steps, and a Cut release button](/images/use-cases/release-panel.png)

*This panel comes from the demo's own `.ethang/ui` source and is rendered by the desktop's headless UI.*

## Use the desktop's dependencies

The workspace needs no project file, package restore, or separate build step. The harness uses Roslyn and assemblies already shipped with the desktop, including:

- Avalonia controls, layout, and media
- Lucide icons
- CommunityToolkit.Mvvm
- AvaloniaEdit and the data grid
- MarkView
- the harness's domain and context assemblies

Your UI uses the same dependency versions as the running desktop.

## Check without opening a window

```text
ethang-agent --ui-check C:\path\to\workspace
```

The command prints `[workspace-ui] compiles` on success. On failure, it prints the compiler diagnostics and exits with code `1`. It does not open a window or write workspace files.

:::Callout{tone="warning"}
A workspace UI runs as trusted C# inside the desktop process. It is not a browser page or a sandboxed plugin. Add UI source only to projects you trust.
:::
