---
title: Sessions and agents
summary: A conversation runs one turn at a time; background agents run beside you.
group: Guide
order: "03"
---

An agent is a session. Every session runs in its own conversation host process, which is why a long turn never blocks the window and why closing a workspace tears down every agent it started.

## A turn

A session runs one turn at a time. A turn is one request to the model plus the tool calls it makes until it settles with an answer or an error. While a turn is running, the transcript streams what the model does: text deltas, reasoning, tool calls and their results, usage, and progress.

A dropped connection does not stop the turn. The answer is persisted as it runs, so it can be read back later.

## Background agents

A background agent is a session with no tab and no card. It runs in the same workspace, beside your conversation, and reports when it settles. Nothing gates how many you start; each launch is a session and its own host process, so the count is yours to keep.

Agents do not supervise other agents and do not message each other. If you need another agent's outcome, you read its record. Scheduling belongs to the harness, driven by the records the work itself produces.

## Steering

Typing into a running session is the one channel that reaches the model mid-turn: it arrives at the model's next safe point. Stopping a turn is the interrupt action; the session stays open and the next turn starts fresh.

## The model choice

A session is wired to one provider. The model choice is the ordered model list with its vendors, the routing variant, the retention tier, reasoning effort and the sampling knobs. A choice that names only some members overrides those and keeps the rest; a session with no choice inherits the workspace's stored choice in full.

:::Callout{tone="tip"}
Switching providers is a different experience by design. The domain model speaks in provider-neutral concepts and each provider's ACL implements them.
:::
