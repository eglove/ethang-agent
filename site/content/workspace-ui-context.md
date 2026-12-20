---
title: Workspace UI context
summary: The services available to a workspace UI through IWorkspaceUiContext.
group: Reference
order: "03"
---

`IWorkspaceUiEntry.Create` receives an `IWorkspaceUiContext`. This interface defines the workspace services a UI can use; it does not need an HTTP client, port, or API token.

Most operations return `Result<T>` or a domain record. Check `IsSuccess` and read `Error.Message` on failure.

## Context members

| Member | Type and purpose |
| --- | --- |
| `WorkspaceRoot` | `string`: the absolute workspace root |
| `WorkspaceId` | `string`: the stable identity used by this workspace's durable rows |
| `Git` | `IGitRepositoryAccess`: branch, changes, history, and patches |
| `Ledger` | `IExperimentLedgerAccess`: experiment ledgers |
| `Workflows` | `IWorkflowStore`: workflow definitions, runs, and journals |
| `WorkflowRuns` | `IWorkflowGraphRunner`: start, resume, pause, cancel, and observe runs |
| `Database` | `ISelfDatabaseAccess`: read-only access to the app database |
| `State` | `IStateStore`: durable state keys and events |
| `Usage` | `IUsageQueries`: model usage and cost |
| `Files` | `IFileSystemAccess`: read line ranges and raw bytes |
| `FileWrites` | `IFileWriteAccess`: create or replace files |
| `FileEdits` | `IFileEditAccess`: apply literal replacements |
| `Agents` | `IAgentLaunchCommand`: launch a background agent and return its id |
| `AgentTurns` | `IWorkspaceUiAgentTurns`: run a background turn and return its outcome |
| `Navigation` | `IWorkspaceFileNavigation`: open a file in the desktop's Files tab |

## Files and navigation

Build absolute file paths from `WorkspaceRoot` when calling `Files`, `FileWrites`, or `FileEdits`, and branch on the returned `Result`.

`Navigation.OpenFileAsync(path, line)` accepts an absolute path or a path relative to the workspace. The optional line number is 1-based. It selects the file in the **Files** tab and reveals the requested line. Missing files and paths outside the workspace are refused.

```csharp
var opened = await context.Navigation.OpenFileAsync("CHANGELOG.md", line: 1);
if (!opened.IsSuccess)
{
    // Display opened.Error.Message in the panel.
}
```

## Agents

`Agents.StartAsync` launches a background session with no card or tab and returns immediately with its id:

```csharp
var launched = await context.Agents.StartAsync(
    new AgentLaunchRequest("Inspect the release and report any blockers.", "Release check"));
```

`AgentTurns.RunAsync` starts a background session and waits for one turn to settle:

```csharp
var outcome = await context.AgentTurns.RunAsync(
    new WorkspaceUiAgentTurn("Review the current release changes."));
```

The result contains a `WorkspaceUiAgentOutcome` with the session id, success flag, and report. Both request types accept an optional `ModelChoice`. Pass `null` or omit it to inherit the workspace's stored choice; supplied members override only the settings they name.

## Workflows

Use `Workflows` to read or create definitions and runs. Use `WorkflowRuns` to control a run and observe its events. Create the run with `Workflows.CreateRunAsync` before calling `WorkflowRuns.StartAsync(runId)`. `EventsAsync` streams the run's facts.

## Available dependencies

The compiler references the desktop's own assemblies, including:

- Avalonia controls, layout, and media
- `Lucide.Avalonia`, such as `new LucideIcon { Kind = LucideIconKind.GitBranch }`
- `CommunityToolkit.Mvvm`
- `AvaloniaEdit`
- `Avalonia.Controls.DataGrid`
- `MarkView`
- the harness assemblies that define the context and domain types
