---
title: Getting started
summary: Install eThang Agent, connect a model provider, and start your first session.
group: Guide
order: "01"
---

eThang Agent is a Windows desktop app that runs AI agent sessions in a folder you choose. You describe the result you want. The agent works with the project's files and tools, then reports what it did and verified.

## Install

```text
winget install --id eThang.agent
```

winget installs a portable archive under `%LOCALAPPDATA%\Microsoft\WinGet\Packages` and adds `ethang-agent` to your `PATH`. No elevation is required.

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

Closing a workspace returns its process to the launcher. Closing the launcher when no workspace is open exits the app.

## Next steps

- [Workspaces](/docs/workspaces): files, settings, trusted directories, and app storage.
- [Sessions and agents](/docs/sessions): turns, steering, background work, and model choices.
- [Use cases](/docs/use-cases): working demos for releases, test triage, and document answers.
- [CLI commands](/docs/cli): launcher options and exit codes.
