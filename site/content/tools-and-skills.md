---
title: Tools and skills
summary: Tools let the agent act; skills give it procedures for particular kinds of work.
group: Guide
order: "04"
---

## Tools

A tool gives the model a defined way to read information or make a change. Tools cover files, commands, tests, Git, documents, images, browser and desktop control, app state, workflows, and more.

Every tool has an input contract. Invalid input returns an error to the model as a tool result, where the model can read it and correct the call. Expected tool failures do not crash the session.

Each tool declares keywords for the tasks it serves, so `Tools.Search` finds it by what you want to do rather than by its name alone. The always-on instructions carry only the compact exec contract and point at the exec-guide skill for the long-form guide; tool discovery costs a search call rather than a tool list in every prompt.

The [tool catalog](/docs/tools) groups the available tools by task. Host settings and configured services can change the exact set available to a session.

## Skills

A skill contains instructions for a kind of task. Debugging, test-driven development, property-based testing, writing, verification, and other skills give the model a procedure to follow instead of asking it to invent one for every task.

Skills can ship with the harness, apply to every workspace, or belong to one workspace. When a task matches a skill, the model reads it with `skill_view` before relying on it. You can also name a skill explicitly; a named skill loads even when it was not listed automatically. The message tells the model which skill you named and whether the conversation already holds it, so a skill named twice is not read twice.

Skills can route to one another. The plan skill presents proposed work for your approval and names the skills that carry the rest of the loop, so nothing starts until you approve the route.

Loading the plan skill also switches the session into plan mode. While plan mode is on the session is read-only: read-only actions keep working, and every action that changes files or state, runs a shell, or starts a process is refused with an error naming plan mode. The model cannot exit plan mode; you do, from the status bar's **exit plan mode** control or with `/approve`.

## Installing from a repository

Give the agent a repository address and it installs what the repository carries, at the global scope or the workspace's:

| The repository contains | What gets installed |
| --- | --- |
| `skills/<name>/SKILL.md` folders | Each folder as a skill |
| A `SKILL.md` at the root | The repository as one skill, named after it |
| `server.json` (the MCP registry descriptor) | An MCP server, launched with the package and version it names |
| `mcp.json` with an `mcpServers` map | An MCP server per entry |
| A plugin manifest (`plugin.json`, `.claude-plugin`) | Its skills and servers, on their own terms; the manifest is reported as a note |

Addresses can be `owner/repo`, `owner/repo/skill`, an `https` Git URL, or a name from the skills.sh directory. One repository can install both a skill and an MCP server.

An installed MCP server is connected once before it is stored, so a server that cannot start is reported and skipped rather than saved broken. It then appears in the **MCP Servers** dialog like any server you configured by hand.

Content is scanned before it is installed. A hard block aborts the install and is never overridable. Advisory findings are reported one line per rule and need your confirmation before the install proceeds.

## The Skills dialog

**Skills** in the rail lists every skill the workspace can use: the ones that ship with the app and the ones installed into the configured skill directories, by you or by an agent. Each row names its source and where it lives, and an installed skill can be removed from the dialog.

## Settings the agent can change

On request, the agent can read and change the session files, skill directories, and workflow directories for the global scope or the open workspace. It writes the same settings the Settings windows edit, and a change applies to the next agent you open.

Trusted directories are the exception: approving access to a directory outside the workspace is your decision, made in **Workspace settings**.

## How work gets checked

Non-trivial work follows a scientific loop: observe the current state, form a hypothesis, make a prediction, test it, analyze the result, and report the evidence. Different tasks use different parts of that loop. A bug fix needs a failing reproduction and a passing check; documentation needs claims supported by their sources.

Verification is part of the work. A claim that a fix passed needs a real build, test, or other check behind it.

A claim that must hold for every input is a property: the property-based-testing skill states it as a prediction and lets a generator search for the counterexample, in whatever test framework the project already uses.

## Prefer a mechanical check

When a validation, specification, or tool can perform a task reliably, the harness prefers it over asking the model to repeat the work by hand. Model judgment is reserved for the parts that need it.
