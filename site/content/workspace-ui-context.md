---
title: Workspace UI context
summary: Every seam a workspace UI is handed, and what each answers.
group: Reference
order: "03"
---

`Create` receives an `IWorkspaceUiContext`. It is the whole contract: a UI resolves nothing and reaches nothing the context does not name. Everything it returns is a `Result<T>` - branch on `IsSuccess` and show `Error.Message` rather than throwing.

| Member | What it answers |
| --- | --- |
| `WorkspaceRoot` | The absolute workspace root |
| `WorkspaceId` | The stable identity every durable row of this workspace keys on |
| `Git` | `IGitRepositoryAccess` - branch, changes, history, patches |
| `Ledger` | `IExperimentLedgerAccess` - the scientific-method ledgers |
| `Workflows` | `IWorkflowStore` - workflow definitions, runs and journals |
| `WorkflowRuns` | `IWorkflowGraphRunner` - start, resume, pause and cancel a run, and stream its facts |
| `Database` | `ISelfDatabaseAccess` - the app's own database, read-only |
| `State` | `IStateStore` - the workspace's durable state keys and events |
| `Usage` | `IUsageQueries` - model usage and cost |
| `Files` | `IFileSystemAccess` - read a file's lines or raw bytes |
| `FileWrites` | `IFileWriteAccess` - create or replace a file |
| `FileEdits` | `IFileEditAccess` - literal replacement inside a file |
| `Agents` | `IAgentLaunchCommand` - launch a background agent in this workspace and get its id |
| `AgentTurns` | `IWorkspaceUiAgentTurns` - run one turn in a background agent and get its report back |
| `Navigation` | `IWorkspaceFileNavigation` - open a workspace file in the desktop's Files tab |

## Files and navigation

`Files`, `FileWrites` and `FileEdits` are the file ACL the harness's own tools use: pass an absolute path built from `WorkspaceRoot` and branch on the `Result`. `Navigation.OpenFileAsync(path, line)` opens a file in the desktop's Files tab - the same act a markdown link performs - selecting it and revealing the line when one is named. A path outside the workspace, or one that is not there, is refused.

## Agents

`Agents.StartAsync(new AgentLaunchRequest(prompt, label, choice))` starts a background session - no card, no tab - and answers with its id. `AgentTurns.RunAsync(new WorkspaceUiAgentTurn(prompt, label, choice))` runs one turn and answers when it settles, with the report the turn produced.

`choice` is a `ModelChoice` - the ordered model list with its vendors, the routing variant, the retention tier, reasoning effort and the sampling knobs - or null to inherit the workspace's stored choice in full. A choice that names only some members overrides those and keeps the rest. A UI never needs the HTTP API: the workspace it belongs to is open in this process, and the API refuses a workspace this process already holds.

## Workflows

`WorkflowRuns` starts, resumes, pauses and cancels a run, and `EventsAsync` streams the facts it produces. Create the run through `Workflows.CreateRunAsync` first, then `WorkflowRuns.StartAsync(runId)`.

## Dependencies

The harness compiles the source with Roslyn against the assemblies the desktop already ships, so a UI imports the same versions the window is running:

- `Avalonia` and its controls, layout and media namespaces
- `Lucide.Avalonia` - the icon set, `new LucideIcon { Kind = LucideIconKind.GitBranch }`
- `CommunityToolkit.Mvvm`, `AvaloniaEdit`, `Avalonia.Controls.DataGrid`, `MarkView`
- The harness's own domain assemblies - the seams the context names
