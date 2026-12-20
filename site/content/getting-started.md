---
title: Getting started
summary: Install the harness, open a workspace and run the first turn.
group: Guide
order: "01"
---

eThang Agent is a desktop application for Windows that runs AI agent sessions against a directory on your machine. You decide what should be true; the harness, the model and the tools figure out how to make it true.

## Install

The package is a portable archive, not an installer. winget extracts it under `%LOCALAPPDATA%\Microsoft\WinGet\Packages` and puts that folder on your `PATH`, so `ethang-agent` resolves to the launcher sitting beside the desktop and the hosts it starts. Nothing requires elevation.

## Open the app

Running `ethang-agent` with no arguments opens the workspace launcher: a list of recently opened directories, newest first, an open-folder action and a Settings entry. Configure a provider key in Settings before any workspace exists.

```text
ethang-agent
```

Naming a directory skips the launcher and opens that workspace directly. The path may be absolute, relative to the current directory, or start with `~/` for your user profile. A path that is not a directory is refused rather than opened.

```text
ethang-agent C:\Users\you\projects\my-project
```

## Ask for something

A workspace opens with a tab strip of agents. Type what should be true in the composer and press Enter: the session runs a turn, calls tools, and reports back in the transcript. Everything the session does - tool calls, results, errors - appears as it happens.

:::Callout{tone="tip"}
The model receives tool errors as tool results, so it can correct itself. A failed call is information, not a crash.
:::

## Open a second workspace

A window is one workspace and a workspace is one process. Launching the app for a directory another process already has open raises that window and exits, so two windows can never write one workspace's history. Two directories run as two independent processes.

Closing a workspace returns to the launcher without ending the process. Closing the launcher with no workspace open is what ends it.

## Next steps

- [Workspaces](/docs/workspaces): what belongs to a workspace and what belongs to the app.
- [Use cases](/docs/use-cases): the jobs the harness fits, with example workflows and panels.
- [Sessions and agents](/docs/sessions): conversations, background agents and how to steer them.
- [CLI commands](/docs/cli): every switch the launcher accepts.
