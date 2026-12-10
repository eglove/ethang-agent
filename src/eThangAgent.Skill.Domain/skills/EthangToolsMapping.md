---
name: ethang-tools-mapping
description: Resolve a skill action to the real eThang Agent tool it binds to. Use when a skill names an action and you need the harness tool behind it, at the start of any conversation.
---

# eThang Agent Tool Mapping

Skills name actions; this harness binds them to real tools. **`exec` is the only tool** —
everything else is a `Tools.*` dispatch inside an exec program. There are no direct chat tools.

```text
Tools.Invoke("skill_view", new { name = "<name>" })
Tools.read(new { path = "file.txt", startLine = 1, endLine = 50 })
```

Discover the surface instead of guessing: `Tools.List()` lists every action, and
`Tools.Describe("<name>")` gives one action's contract.

| Action (as named by skills) | Binding |
| --- | --- |
| Read a file | `read` (`startLine`/`endLine` required, max 1000-line range) |
| Write / edit files | `write` / `edit` (`edit` takes `hunks` for a multi-place change, applied atomically) |
| Run commands, tests, or git plumbing | `exec` — C# scripting through the exec engine (Roslyn); never shell scripts. `Shell(exe, args...)` spawns a process with no shell intermediary |
| Load a skill / list skills | `skill_view` / `skill_list` (never read raw skill paths; the skill store IS the mechanism) |
| Track what is being worked on | `workflow.create` with `name` and the whole `script`, then `workflow.start` with the workflow id. There is no todo list: a workflow's steps and the experiment ledger are the units |
| Run a workflow | `workflow.start` with the workflow id or a script `path`. The harness compiles and executes the script from that moment, launching a sibling session for every `Workflow.Agent` call; the starting session stays open |
| Hand work to a fresh session | `agent.launch` with a prompt naming the work; the new session inherits nothing and works its own step |
| Record what the experiment showed | `experiment` — `record-hypothesis` / `record-prediction` / `record-verdict` / `record-observation` / `record-conclusion` / `record-skip` / `list` / `summary`, appended to `sci.<slug>/ledger` |
| Store or read durable workspace state | `state` tools — `state.get` / `state.set` / `state.append` (CAS ledger lines) / `state.list` / `state.find` (full-text search) / `state.prune` |
| Inspect the agent's own database (sessions, transcripts, state, skills, preferences) | `db_schema` / `db_query` (read-only SQL; run `db_schema` first) |
| Inspect any workspace SQLite file | `sqlite_query` (read-only SELECT/WITH, workspace-confined) |
| Commit work | `git_commit` (never raw shell commits); the style is the user's host setting — follow the commit-style guidance in this bootstrap, not a parameter |
| Fetch a web page | `web_fetch` |
| Read a document | `docx` / `pdf` (read, render, create, edit) |
| Read an image | `read_image` (PNG/JPEG, attached to the result as an image part) |
| Actions gated by host settings | some actions exist only when the host enables them; `Tools.List()` reports what is actually bound in this session |
| Call a configured MCP server | `mcp` (`list` / `call`) |
| Language-server symbol navigation | `lsp` (`definition` / `references` / `hover` / `document-symbols` / `workspace-symbols` / `implementation` / `call-hierarchy-incoming` / `call-hierarchy-outgoing` / `workspace-load` / `rename`) |

**Agents are sessions.** Three things start one: a person starts one with "+", a model starts a
SIBLING with `agent.launch`, and the harness starts one per session node of a started run. A launched agent
is a peer - it records no owner and no nesting, runs in the caller's own workspace, and appears as a
cell beside the caller's. There is no spawn, no fan-out, and no delegation. Each launch is a
session and its own host process, and nothing gates that — start the ones you need. `agent.launch`
returns an id and returns: reading the outcome is `agent.result` or `agent.status`, the caller's
own later act, never a join. Nothing blocks on another agent — there is no wait, and the run
record is how you know what happened. A session never watches a sibling: work that needs a fresh
context is launched, and the record is what both sides read. `agent.resume` addresses a run inside the calling host and
cannot address a launched agent's own host, so it does not work on a launch's id. `status`,
`result`, `resume`, and `cancel` read and stop a run of your own. The messaging actions that used to
let agents talk to each other are retired; agents communicate by STATUS through the database, and
human steering of a running session is the one message channel that survives. `Tools.List()` is
the authority on what exists: run it rather than trusting any list, including this one.

Windows-native throughout. Tests run via the dotnet CLI with xUnit (`dotnet test`);
repo automation is plain `dotnet` CLI invocations — no `.ps1`/`.sh`/`.cmd`/`.bat`.

The using-skills skill is ALREADY ACTIVE — do not load it again. Load other skills with skill_view when they apply. This bootstrap is injected once per session.
