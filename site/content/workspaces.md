---
title: Workspaces
summary: A workspace is a directory. Nothing about it is a file.
group: Guide
order: "02"
---

A workspace is identified by its directory path and nothing else. Opening one writes nothing into it: the recent list, the workspace binding and every setting are rows in the app database.

## What lives where

| Concern | Where it lives |
| --- | --- |
| Recent workspaces, settings, conversations, state | The app database |
| Session files and skill directories for every workspace | App Settings window |
| Session files and skill directories for one workspace | Workspace settings window |
| Trusted directories | Workspace settings window |
| Authored UI | `.ethang/ui` in the workspace |

The app database is the only artifact the harness adds to your machine. No config files, no marker files, no scratch files, no caches on disk.

## The one directory the harness reads

`.ethang` is the workspace's harness-facing directory, and `ui/` is the only thing the harness reads out of it. It is authored content that belongs to the project - versioned with it and reviewed with it. A workspace with no `.ethang/ui/Main.cs` has no UI; one with it gets a UI tab.

See [Workspace UI](/docs/workspace-ui) for what that source can do.

## Trusted directories

A workspace's file tools reach its own root. Directories outside it are reachable only when you add them as trusted roots in the workspace settings window, and a root can be marked read only. A path outside the workspace and its trusted roots is refused by the mutating tools.

:::Callout{tone="note"}
Settings split by scope: what applies to every workspace lives in the app Settings window, reachable with no workspace open. What is scoped to one workspace lives in its own settings window, reachable only while that workspace is open.
:::
