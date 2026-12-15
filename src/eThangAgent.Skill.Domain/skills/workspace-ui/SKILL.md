---
name: workspace-ui
description: Build a custom workspace page under .ethang/ui: TypeScript served from the harness's own origin as a client of the local API. Use when the user asks for a workspace UI, a custom panel, a dashboard, or a view over the project's own data.
---

# Workspace UI

A workspace can carry its own interface: a TypeScript page the harness compiles and
serves from its own loopback origin. The page is an ordinary HTTP client of the harness,
so the same page opens unchanged in a browser.

## The declaration is one file

`.ethang/ui/main.ts` is the whole of it. A workspace with that file has a UI and one
without has none - nothing is switched on, registered, or configured. Everything else
the page needs is reached by an import from `main.ts`.

- `.ethang` is the workspace's harness-facing directory: authored content, versioned
  with the project and reviewed with it. The harness reads `ui/` out of it and nothing
  else, and opening a workspace writes nothing into it.
- A UI tab appears in the workspace's tab strip as soon as `main.ts` exists - no restart
  - and disappears when the file is removed.
- The page mounts into the `<div id="app">` the shell provides.
- Styles: import a stylesheet from `main.ts` (`import "./style.css"`) and the harness
  serves the compiled CSS beside the module.
- The UI carries its own `.ethang/ui/tsconfig.json` beside `main.ts`, so a workspace
  needs no TypeScript project of its own. The harness's bundler does not read it; it is
  what editors and linters use to check the page.

## What the page is handed

The shell writes one global before the module loads:

```js
window.ethang = { api: "/v1", token: "<per-run token>" }
```

- `api` is the base path of the agent surface, relative to the page's own origin. Never
  hardcode a port: the harness picks one per run.
- `token` is the credential for this run. Send it as `Authorization: Bearer <token>` on
  every `/v1` call. The `/ui/*` routes read it from `?token=` instead, because a browser
  navigation cannot set a header - the shell's own asset URLs already carry it.

## Routes the page can call

| Route | What it answers |
| --- | --- |
| `GET /ui/tree?path=` | `{ entries: [{ path, name, isDirectory }] }` for one directory; `path` is relative to the workspace root and empty means the root. |
| `GET /ui/file?path=` | `{ text }` for one text file of the workspace. |
| `POST /ui/rebuild` | `{ ok, message }` - compiles the source again. |
| `GET /v1/health` | `{ status, database, provider, credential, openApi }`. |
| `GET /v1/models` | `{ models: [...] }` - the models a session can be opened on. |
| `POST /v1/sessions` | Opens a session: `{ workspace, model, vendor?, provider? }` answers `{ id, workspace, provider, model }`. |
| `GET /v1/sessions` | `{ sessions: [...] }` - the sessions this server has open. |
| `POST /v1/sessions/{id}/messages` | Runs one turn: `{ text }`, streamed back as server-sent events. |
| `GET /v1/sessions/{id}/messages` | `{ messages: [{ role, content, timestamp, isSummary }] }`, oldest first. |
| `POST /v1/sessions/{id}/interrupt` | Stops the running turn, answering `{ turnId }`. |
| `DELETE /v1/sessions/{id}` | Closes the session and releases its workspace claim. |

Every failure is `{ code, message }`: branch on `code`, show `message`.

A turn stream sends one JSON object per frame. The SSE event name is the host's event
kind - `delta`, `reasoning`, `notice`, `tool`, `progress`, `session-request`, `context` -
and the data is the payload. The stream ends with `settled` or `error`. A disconnected
client does not stop the turn: the transcript is persisted as it runs, so a refresh
loses the stream and not the answer. `GET /openapi/v1.json` describes the whole surface.

## The toolchain ships with the harness

Nothing is installed in the workspace: no `package.json`, no `node_modules`, no build
step to run. The harness bundles the source with esbuild
(`--bundle --platform=browser --format=esm --target=es2022`) and resolves bare imports
against the framework tree it carries:

- `effect` - the standard library (Schema, Effect, `effect/http`, `effect/reactivity`).
- `@effect/ui` and `@effect/ui/html` - the component and query framework.
- `lucide` - the icon set.

A workspace that adds an install has stepped outside this: the bundler ignores it, and
an import it cannot resolve fails the compile.

## A minimal page

`.ethang/ui/tsconfig.json`:

```json
{
  "compilerOptions": {
    "target": "ES2022",
    "module": "ESNext",
    "moduleResolution": "Bundler",
    "strict": true,
    "noEmit": true,
    "skipLibCheck": true
  },
  "include": ["**/*.ts"]
}
```

`.ethang/ui/main.ts`:

```ts
import "./style.css"

type Entry = { path: string; name: string; isDirectory: boolean }
type Listing = { entries: Entry[] }

const context = (globalThis as unknown as { ethang?: { api: string; token: string | null } }).ethang
const token = context?.token ?? null
const credential = token === null ? "" : `token=${encodeURIComponent(token)}`

const app = document.getElementById("app")

async function load(path: string): Promise<void> {
  const response = await fetch(`/ui/tree?${credential}&path=${encodeURIComponent(path)}`)
  const listing: Listing = await response.json()
  app!.textContent = listing.entries.map(entry => entry.name).join("\n")
}

void load("")
```

A richer page uses the framework instead of hand-written DOM: `effect` for Schema and
Effects, `@effect/ui` for components and queries, `effect/http` for the client. The
vendored packages carry their own `.d.ts` files, which are the reference for what each
one exports.

## When the compile fails

The panel shows the compiler's own message instead of the page: a broken UI is still a
UI tab, so the error is what the author reads. Fix the source and the panel recompiles -
saving the file is the trigger, and the panel's reload asks for a rebuild explicitly.
