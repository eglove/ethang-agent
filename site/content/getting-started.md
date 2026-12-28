---
title: Getting started
summary: Connect a model provider, open a workspace, and start your first session.
group: Guide
order: "01"
---

eThang Agent is a Windows desktop app that runs AI agent sessions in a folder you choose. You describe the result you want. The agent works with the project's files and tools, then reports what it did and verified.

## Install

Run this in PowerShell:

```powershell
irm https://raw.githubusercontent.com/eThang-Org/ethang-agent/master/install.ps1 | iex
```

The script downloads the latest release, verifies its SHA-256 checksum, installs it to `%LOCALAPPDATA%\Programs\eThangAgent`, adds that directory to your user PATH, and creates a Start Menu shortcut. Running it again updates an older install in place and does nothing when you already have the latest version. Close eThang Agent before updating it; the script refuses while it is running.

To install a named version instead of the latest:

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/eThang-Org/ethang-agent/master/install.ps1))) -Version 0.2.0
```

## Connect a model provider

Run `ethang-agent` with no arguments to open the workspace launcher. Open **Settings** and configure your OpenRouter API key. You can do this before opening a workspace.

The launcher also lists recently opened directories and has an open-folder action.

## Open a project

Pass a directory to open it directly:

```text
ethang-agent C:\Users\you\projects\my-project
```

The path can be absolute, relative to the current directory, or start with `~/` for your user profile. The launcher refuses a path that is not a directory.

## Start a session

Type your request in the composer and press Enter. A useful first request names the outcome and how you want it checked. For example:

> Review this project's setup instructions against the code. Fix any mismatches, run the relevant checks, and tell me what you verified.

The transcript shows the response as it arrives, along with tool calls, results, errors, and progress. The session runs one turn at a time.

:::Callout{tone="tip"}
A failed tool call does not end the turn. The error returns to the model as a tool result, so it can correct the call or choose another approach.
:::

## Open another project

Each workspace has its own window and process. Opening a directory that is already open focuses its existing window. Opening a different directory starts a separate process.

Closing a workspace asks for confirmation, then returns its process to the launcher. Closing the launcher when no workspace is open exits the app.

## Next steps

- [Workspaces](/docs/workspaces): files, settings, trusted directories, and app storage.
- [Sessions and agents](/docs/sessions): turns, steering, background work, and model choices.
- [Use cases](/docs/use-cases): working demos for releases, test triage, and document answers.
- [CLI commands](/docs/cli): launcher options and exit codes.
