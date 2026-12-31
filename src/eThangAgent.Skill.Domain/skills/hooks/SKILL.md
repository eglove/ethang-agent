---
name: hooks
description: Write a workspace hook under .ethang/hooks: a C# script that runs at a turn hook point with the harness scripting surface and posts messages to the conversation. Use when the user asks for a hook or wants a script to run at the end of a turn.
---

# Hooks

A hook is a C# script under `.ethang/hooks/<hook-name>.cs` whose file stem names the hook point it serves. The harness compiles and runs it against the same exec engine a workflow uses, so the script sees the same harness API: `Tools.*`, `Shell`, `Output`, `Workspace`, `PathResolver`, `Temp`, plus a `Hook` object for posting messages to the conversation.

## Hook points

| Hook | When it runs |
| --- | --- |
| `end-turn` | After a root turn settles, success or failure. The script can read the turn's outcome and post a user or system message to keep the session going. |
| `start-turn` | Before a root turn's first model call. The script can post a system message the turn reads. |
| `turn-failed` | When a root turn fails. The script can post a message to retry or continue. |

A script whose file stem does not match a known hook point is reported as a notice rather than silently ignored, so a typo is visible.

## The Hook API

Every hook script has a `Hook` object available as a top-level identifier:

| Member | What it does |
| --- | --- |
| `Hook.User(text)` | Posts `text` as a user message to the conversation. At `end-turn`, this keeps the session going: another turn runs with that message as input. |
| `Hook.System(text)` | Posts `text` as a system message to the conversation. |
| `Hook.Turn` | Read-only facts about the turn: `Outcome` (`starting` before the first model call, `success` or `failure` after the turn settles), `Iteration` (model calls the turn made), `MessageCount` (messages in the conversation). |

## Example: keep the session going

This hook runs at the end of every successful turn and asks the model to report on what changed:

```csharp
// .ethang/hooks/end-turn.cs
if (Hook.Turn.Outcome == "success")
    Hook.User("Summarize what changed this turn and suggest next steps.");
```

## Guards

- Hook-initiated turns are capped at 10 per user turn. A hook that always posts a user message cannot loop forever.
- A hook that throws or fails to compile does not fail the turn: the error is surfaced as a notice and the session settles normally.
- Hooks run on the root conversation only, not on child agents.
- Hooks are workspace-authored code in `.ethang/hooks/`, trusted on the same basis as `.ethang/ui/` and workflow scripts.

## Related

The `workspace-ui` skill covers workspace interfaces, and the `writing-workflows` skill covers multi-step workflow scripts.
