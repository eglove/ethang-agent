---
title: CLI and HTTP API
summary: Start the local service and drive agent sessions over HTTP.
group: Guide
order: "08"
---

The desktop and the HTTP service run the same agent against the same workspace and database. Use the desktop for interactive work and the service when another local program needs to open or drive a session.

## Start the service

```text
ethang-agent --api
```

This prints the service executable's full path and the commands for your installation. The service is a separate executable, not a mode of the desktop. It binds only `127.0.0.1` and uses port `8787` unless an option or stored preference selects another port.

After starting the executable, read its `listening ...` line for the actual address. With the default port, you can read the OpenAPI document and model list with:

```text
curl http://127.0.0.1:8787/openapi/v1.json
curl http://127.0.0.1:8787/v1/models
```

The generated OpenAPI document is the authoritative schema for routes, requests, and responses. `GET /v1/health` also reports the database, provider, credential status, and OpenAPI path.

## Session endpoints

| Method | Path | Purpose |
| --- | --- | --- |
| GET | `/v1/health` | Read service and provider status |
| GET | `/v1/models` | List models available for new sessions |
| POST | `/v1/sessions` | Open a session with `{"workspace":"<absolute dir>","model":"<id>"}` |
| GET | `/v1/sessions` | List sessions open on this server |
| GET | `/v1/sessions/{id}` | Read one open session |
| POST | `/v1/sessions/{id}/model` | Set the next turn's model with `{"modelId":"<id>"}` |
| POST | `/v1/sessions/{id}/messages` | Run one streamed turn with `{"text":"..."}` |
| GET | `/v1/sessions/{id}/messages` | Read the persisted transcript, oldest first |
| POST | `/v1/sessions/{id}/interrupt` | Interrupt the running turn |
| DELETE | `/v1/sessions/{id}` | Close the session |

## Read a streamed turn

A session runs one turn at a time. If a turn is already running, another `POST` to its messages endpoint returns `409 TurnInFlight`.

The messages endpoint streams `text/event-stream`. Each `data:` line contains one JSON frame:

```json
{"kind":"...","payload":...}
```

Frame kinds are `delta`, `reasoning`, `notice`, `tool`, `context`, `usage`, `progress`, `rewind`, and `model-dropped`. The final frame is `settled`, whose payload is the answer, or `error`, whose payload contains `code` and `message`.

:::Callout{tone="tip"}
Disconnecting the HTTP client does not stop the turn. The transcript is persisted as the turn runs, so you can retrieve it later from `GET /v1/sessions/{id}/messages`.
:::

## Authenticate requests

A server started with `--token`, or one with a stored token, requires this header on every request, including the OpenAPI document:

```text
Authorization: Bearer <token>
```

Without a configured token, any process on the local machine can call the service. The listener is not exposed to other machines.

For launcher commands, service options, and exit codes, see the [CLI reference](/docs/cli).
