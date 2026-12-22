---
name: workspace-ui
description: Build a custom workspace interface under .ethang/ui: C# compiled against the desktop's own Avalonia assemblies and handed the workspace's seams directly. Use when the user asks for a workspace UI, a custom panel, a dashboard, or a view over the project's own data.
---
# Workspace UI

A workspace can carry its own interface: C# source the harness compiles and loads into the
desktop, where it becomes an Avalonia control in the workspace's own tab. The control is built
against the same assemblies the desktop runs and is handed the workspace's seams directly, so
it reads and acts through what the harness's own views use with no port, no token and no HTTP
client between them.

## The declaration is one file

`.ethang/ui/Main.cs` is the whole of it. A workspace with that file has a UI and one without has
none - nothing is switched on, registered, or configured. Every other `.cs` file under
`.ethang/ui` is compiled with it, except anything under a `bin` or `obj` directory: build
output is not the UI's source.

- `.ethang` is the workspace's harness-facing directory: authored content, versioned with the
  project and reviewed with it. The harness reads `ui/` out of it and nothing else, and opening
  a workspace writes nothing into it.
- The workspace's tab strip always carries a UI tab, first in the strip. With no `Main.cs`
  it shows a placeholder page; creating the file puts the control there at once - no restart -
  and removing it brings the placeholder back.
- The UI defines exactly one public class implementing `IWorkspaceUiEntry`. The harness creates
  it and asks it for the control the tab shows.

## What the UI is handed

`Create` receives an `IWorkspaceUiContext`: the workspace it belongs to and the same seams the
desktop's own views read and act through.

| Member | What it answers |
| --- | --- |
| `WorkspaceRoot` | The absolute workspace root. |
| `WorkspaceId` | The stable identity every durable row of this workspace keys on. |
| `Git` | `IGitRepositoryAccess` - branch, changes, history, patches. |
| `Ledger` | `IExperimentLedgerAccess` - the scientific-method ledgers. |
| `Workflows` | `IWorkflowStore` - workflow definitions, runs and journals. |
| `WorkflowRuns` | `IWorkflowGraphRunner` - start, resume, pause and cancel a run, and stream its facts. |
| `Database` | `ISelfDatabaseAccess` - the app's own database, read-only. |
| `State` | `IStateStore` - the workspace's durable state keys and events. |
| `Usage` | `IUsageQueries` - model usage and cost. |
| `Files` | `IFileSystemAccess` - read a file's lines or raw bytes. |
| `FileWrites` | `IFileWriteAccess` - create or replace a file. |
| `FileEdits` | `IFileEditAccess` - literal replacement inside a file. |
| `Agents` | `IAgentLaunchCommand` - launch a background agent in this workspace and get its id. |
| `AgentTurns` | `IWorkspaceUiAgentTurns` - run one turn in a background agent and get its report back. |
| `Navigation` | `IWorkspaceFileNavigation` - open a workspace file in the desktop's Files tab. |

The context is the whole contract: a UI resolves nothing and reaches nothing the context does
not name. Everything it returns is a `Result<T>` - branch on `IsSuccess` and show `Error.Message`
rather than throwing.

## The UI acts with the workspace's own authority

The source runs in the desktop process, trusted the way the workspace's own code is. It may
write the workspace's files, launch background agents and drive workflow runs - all through the
seams above, which are the harness's own objects in the desktop's own process.

- **Files.** `Files`, `FileWrites` and `FileEdits` are the file ACL the harness's own tools use:
  pass an absolute path built from `WorkspaceRoot` and branch on the `Result`.
  `Navigation.OpenFileAsync(path, line)` opens a file in the desktop's Files tab - the same act
  a markdown link performs - selecting it and revealing the line when one is named. A path
  outside the workspace, or one that is not there, is refused.
- **Agents.** `Agents.StartAsync(new AgentLaunchRequest(prompt, label, choice))` starts a
  background session - no card, no tab - and answers with its id. `AgentTurns.RunAsync(new
  WorkspaceUiAgentTurn(prompt, label, choice))` runs one turn and answers when it settles, with
  the report the turn produced. `choice` is a `ModelChoice` - the ordered model list with its
  vendors, the routing variant, the retention tier, reasoning effort, and the sampling knobs -
  or null to inherit the workspace's stored choice in full; a choice that names only some
  members overrides those and keeps the rest. A UI never needs the HTTP API: the workspace it
  belongs to is open in this process, and the API refuses a workspace this process already
  holds.
- **Workflows.** `WorkflowRuns` starts, resumes, pauses and cancels a run, and `EventsAsync`
  streams the facts it produces. Create the run through `Workflows.CreateRunAsync` first, then
  `WorkflowRuns.StartAsync(runId)`.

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

## Checking the source without the desktop

`ethang-agent --ui-check <workspace>` compiles the workspace's `.ethang/ui` source with the
desktop's own compiler and prints the answer: `[workspace-ui] compiles`, or the compiler's
diagnostics with exit code 1. It opens no window and writes nothing.

## When the compile fails

The panel shows the compiler's own message instead of the control: a broken UI is still a UI
tab, so the error is what the author reads. Fix the source and the panel recompiles - saving the
file is the trigger, and the panel's reload asks for a rebuild explicitly.

## What a UI is not

- It is not a browser page: nothing is served over HTTP and the same UI does not open in a
  browser.
- It is not a plugin host: the source runs in the desktop process, so it is trusted the way the
  workspace's own code is.
- It is not a second harness: a UI reaches agents, workflows and files through the context's
  seams and nothing else, so what it may do is decided in one place.
