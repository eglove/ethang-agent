---
title: Sessions and agents
summary: Run one turn at a time, steer active work, and read other agents' results.
group: Guide
order: "03"
---

An agent is a session: a conversation, a model choice, and a running context in a workspace. Each session has its own conversation host process, so a long turn does not block the desktop.

## Run a turn

A turn starts with your message and continues through model responses and tool calls until it produces an answer or an error. The transcript streams text, reasoning, tool activity, usage, and progress as they arrive.

A session runs one turn at a time. When the turn settles, you can send another message in the same conversation.

## When the model repeats itself

The harness watches the model's reasoning as it streams. When a substantial passage repeats several times in a row, the harness cancels that request, withdraws the repeated reasoning from the transcript, and tells the model to stop re-checking and take the next concrete step. If the model keeps looping after two nudges, the turn ends with an error and the conversation stays open.

A provider that delivers its reasoning as one body rather than streaming it is checked when the response arrives, and the same nudge applies before the turn continues.

## Steer or interrupt

You can type while a turn is running. Your message enters the conversation at the agent's next safe point, such as an iteration boundary, rather than interrupting a tool call halfway through its protocol exchange.

The interrupt action stops the current turn. The session remains open, and its transcript remains available.

## Plan mode

Loading the plan skill switches the session into plan mode. The session becomes read-only: read-only tools keep working, and every action that changes files or state, runs a shell, or starts a process is refused with an error naming plan mode. The status bar shows `plan · read-only` beside an **exit plan mode** control, and `/approve` performs the same action from the input.

Exiting plan mode is your action alone — the model has no way to turn it off — and it submits the approval message that starts the implementation. A correction you type leaves plan mode on, so the agent revises the plan instead of acting on it.

## Add another agent

The **+** control adds another session in the workspace. A model can also launch an agent with `agent.launch`, and the launch states where the new agent goes.

- **Beside you** (`requestedBy: "user"`): you asked for the agent, so it opens as a cell next to yours and you can see and steer it.
- **In the background** (`requestedBy: "self"`): the model started the agent on its own initiative. It gets no cell, and its spend rolls into the statusline cost of the agent that started it — while the work runs and after the session is reopened. It still shows in the rail's progress indicator and in **Running agents**, where you can open it in a cell, move it back to the background, or stop it.
- **In your place**: at a context ceiling the agent hands its work to a successor, which takes over the cell the handoff came from. The old conversation stays on record in **Sessions**.

A launched agent starts with the prompt it was given and inherits nothing from the caller's conversation. Each launch creates another session and host process. Use separate agents for independent work that benefits from a separate context.

A workspace UI can also start a background agent with no cell or tab. See [Workspace UI context](/docs/workspace-ui-context) for that API.

## Watch and stop running agents

The ring at the bottom of the left rail turns while anything in the workspace is working — a cell's turn, a background agent, or a workflow run. Click it to open **Running agents**, which lists every live agent with its label, model, and current phase.

Each row offers three actions:

- **Open in cell** shows a background agent's progress in a cell of its tab. The agent keeps running; only where you see it changes.
- **Move to background** closes a cell without stopping its agent. The session keeps running and stays listed in **Running agents**.
- **Stop** force-stops the agent's current turn. The session stays open with its transcript.

A model can stop any agent in the workspace by id with `agent.cancel`, including a background agent it launched.

## Read another agent's outcome

A launch returns the new agent's id without waiting for its work to finish. `agent.status` reports its current state and recent activity. `agent.result` returns its report after it settles. A settled agent can receive another message through `agent.resume`.

Agents do not message or supervise one another. They communicate through records such as workflow results and durable state. The harness schedules workflow sessions; an individual agent does not decide what runs next.

## Choose a model

A session inherits the workspace's stored model choice. A choice can include an ordered model list and vendors, its mode (Priority or Round Robin), routing variant, retention tier, reasoning effort, and sampling settings. If you override only some settings, the others remain inherited.

Each session uses one provider. Provider configuration lives in **Settings**; model changes apply to the next turn.
