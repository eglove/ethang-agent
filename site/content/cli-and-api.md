---
title: CLI and HTTP API
summary: The launcher opens workspaces; the API lets another agent drive a session.
group: Guide
order: "08"
---

## The launcher

`ethang-agent` is the command. With no argument it opens the desktop on its workspace launcher; with a directory it opens that workspace directly. The launcher is a console executable, so what it prints reaches the terminal it was run from, and it writes nothing to disk.

```text
ethang-agent
ethang-agent C:\path\to\workspace
ethang-agent --api
ethang-agent --ui-check C:\path\to\workspace
```text

The full list, with exit codes, is in the [CLI reference](/docs/cli).

## The HTTP API

`ethang-agent --api` prints how another agent starts the HTTP service and reads its OpenAPI document, naming the executable that sits beside the launcher. The service binds `127.0.0.1` only, so it is reachable from this machine and nowhere else.

The OpenAPI document is generated from the mapped endpoints, so it is the authoritative description of every route, request and response. `GET /v1/health` names that path too, and reports whether a provider credential is configured.

## The surface

| Method | Path | What it does |
| --- | --- | --- |
| GET | `/v1/health` | The database served, and whether a credential is configured |
| GET | `/v1/models` | The model ids a session can be opened on |
| POST | `/v1/sessions` | Open a session on a workspace and model |
| GET | `/v1/sessions` | The sessions this server has open |
| GET | `/v1/sessions/{id}` | One open session |
| POST | `/v1/sessions/{id}/model` | The model the next turn runs on |
| POST | `/v1/sessions/{id}/messages` | One turn, streamed |
| GET | `/v1/sessions/{id}/messages` | The persisted transcript, oldest first |
| POST | `/v1/sessions/{id}/interrupt` | Stop the turn that is running |
| DELETE | `/v1/sessions/{id}` | Close the session |

## Reading a turn

A session runs one turn at a time: a second POST to its messages endpoint while a turn is running answers `409 TurnInFlight`. That endpoint streams `text/event-stream`, and every `data:` line is one JSON frame of the shape `{"kind":...,"payload":...}`.

The kinds are `delta`, `reasoning`, `notice`, `tool`, `context`, `usage`, `progress`, `rewind` and `model-dropped`. The last frame is `settled` (the payload is the answer) or `error` (the payload is `{"code":"...","message":"..."}`).

:::Callout{tone="tip"}
A dropped connection does not stop the turn: the answer is persisted as it runs, so read it back from `GET /v1/sessions/{id}/messages`.
:::

## Authentication

A server started with `--token`, or one that has a stored token, requires `Authorization: Bearer <token>` on every request, the OpenAPI document included. A server with no token configured accepts any local caller.
