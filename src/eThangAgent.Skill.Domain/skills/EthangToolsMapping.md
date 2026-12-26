---
name: ethang-tools-mapping
description: Resolve a skill action to the real eThang Agent tool it binds to. Use when a skill names an action and you need the harness tool behind it, at the start of any conversation.
---

# eThang Agent Tool Mapping

Skills name actions; this harness binds them to real tools. **`exec` is the only tool** —
everything else is a `Tools.*` dispatch inside an exec program. `Tools.List()` lists every
action; `Tools.Describe("<name>")` gives one action's contract.

| Action (as named by skills) | Binding |
| --- | --- |
| Read a file | `read` (`startLine`/`endLine` required, max 1000-line range) |
| Write / edit files | `write` / `edit` (`edit` takes `hunks` for a multi-place change, applied atomically) |
| Run commands, tests, or git plumbing | `exec` — C# scripting through the exec engine (Roslyn); never shell scripts. `Shell(exe, args...)` spawns a process with no shell intermediary |
| Load a skill / list skills | `skill_view` / `skill_list` (never read raw skill paths) |
| Track what is being worked on | `workflow.create` with `name` and the whole `script`, then `workflow.start` with the workflow id. There is no todo list: a workflow's steps and the experiment ledger are the units |
| Run a workflow | `workflow.start` with the workflow id or a script `path`; the harness compiles and runs it, launching a sibling session for every `Workflow.Agent` call |
| Hand work to a fresh session | `agent.launch` with a prompt naming the work; the new session inherits nothing |
| Record what the experiment showed | `experiment` — `record-hypothesis` / `record-prediction` / `record-verdict` / `record-observation` / `record-conclusion` / `record-skip` / `list` / `summary`, appended to `sci.<slug>/ledger` |
| Store or read durable workspace state | `state` — `state.get` / `state.set` / `state.append` / `state.list` / `state.find` / `state.prune` |
| Inspect the agent's own database | `db_schema` / `db_query` (read-only SQL; run `db_schema` first) |
| Inspect any workspace SQLite file | `sqlite_query` (read-only SELECT/WITH, workspace-confined) |
| Commit work | `git_commit` (never raw shell commits); the style is the user's host setting |
| Fetch a web page | `web_fetch` |
| Search the web | `web_search` (free engines — DuckDuckGo, then Bing, then Brave — with automatic failover) |
| Read a document | `docx` / `pdf` (read, render, create, edit) |
| Read an image | `read_image` (PNG/JPEG, attached to the result as an image part) |
| Call a configured MCP server | `mcp` (`list` / `call`) |
| Language-server symbol navigation | `lsp` (`definition` / `references` / `hover` / `document-symbols` / `workspace-symbols` / `implementation` / `call-hierarchy-incoming` / `call-hierarchy-outgoing` / `workspace-load` / `rename`) |

**Agents are sessions.** A launch starts a SIBLING: no owner, no nesting, its own host
process, running in your workspace. It returns an id and returns — reading the outcome is
`agent.result` or `agent.status`, your own later act. There is no spawn, no fan-out, no wait,
and no agent-to-agent messaging: agents communicate by STATUS through the database, and human
steering is the one message channel that survives. `Tools.List()` is the authority on what
exists: run it rather than trusting any list, including this one.

Windows-native throughout. Tests run via the dotnet CLI with xUnit (`dotnet test`); repo
automation is plain `dotnet` CLI invocations — no `.ps1`/`.sh`/`.cmd`/`.bat`.
