---
title: Workspaces
summary: Project files stay in the directory; app records and settings stay in the database.
group: Guide
order: "02"
---

A workspace is a directory on your machine. Opening it gives the agent access to that project without creating configuration or state files in the directory.

## Files and app records

| Concern | Location |
| --- | --- |
| Project source, documents, and other authored files | The workspace directory |
| Recent workspaces, conversations, durable state, and settings | The app database |
| Session files and skill directories shared by every workspace | App **Settings** |
| Session files, skill directories, and trusted directories for one workspace | **Workspace settings** |
| Workflow directories | **App Settings** or **Workspace settings**, by scope |
| A workspace-defined interface | `.ethang/ui` in the workspace |

The app database holds the harness's own records. The workspace holds your project's content. The exception is `.ethang/ui`, which is source you author and version with the project.

![The Files view of the cut-release demo, with the project tree on the left and the selected C# workflow open on the right](/images/use-cases/workspace-anatomy.png)

*The Files view in the cut-release demo. The selected workflow is ordinary project source.*

## The optional `.ethang/ui` directory

The harness reads only `ui/` under `.ethang`. If `.ethang/ui/Main.cs` exists, the workspace gets a **UI** tab. If it does not exist, opening the workspace does not create it.

See [Workspace UI](/docs/workspace-ui) for the entry-point contract and a minimal example.

## Trusted directories

File tools can reach the workspace root. To reach another directory, add it as a trusted root in **Workspace settings**. A read-only root allows reads and rejects writes. Paths outside the workspace and its trusted roots are refused.

Global settings are available from the launcher. Workspace settings are available only while that workspace is open. The agent can change session files, skill directories, and workflow directories on request; a change applies to the next agent you open. Trusted directories stay yours to approve.

## Windows and processes

One window belongs to one workspace for its whole life. Launching the app for a directory that is already open focuses the existing window instead of opening a second writer for the same history. Different directories run in independent processes.

Closing a workspace stops its agents and background loops, then returns to the launcher. The close-workspace button asks for confirmation first: nothing stops until you choose **Close workspace**, and **Cancel** or Escape leaves the workspace as it was.
