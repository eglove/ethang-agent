---
title: Tool catalog
summary: The model's available actions, grouped by task.
group: Reference
order: "02"
---

Tools validate their inputs and return expected failures as tool results. The exact set can vary with host settings and configured services. The model finds a tool by what it wants to do: `Tools.Search("what you want to do")` runs a full-text search over every tool's name, keywords, summary, description and parameters and returns ranked matches; `Tools.Describe("<name>")` gives one tool's full contract; `Tools.List()` prints every action name with its parameters.

## Execution and files

| Tool | Purpose |
| --- | --- |
| `exec` | Run C# in the agent workspace, invoke tools, and start external commands |
| `read` | Read a range of lines from a text file |
| `write` | Create or overwrite a workspace file |
| `write_markdown` | Normalize Markdown or write it to a workspace file |
| `edit` | Replace exact text; apply multiple hunks atomically |
| `find_files` | Find workspace files by name pattern |
| `grep` | Search workspace text files for lines matching a regular expression; honours the workspace's `.gitignore` unless told not to |
| `read_image` | Read a PNG or JPEG and attach it to the result |
| `compose_image` | Draw a PNG from validated shapes and text |
| `image_transform` | Resize, crop, rotate, convert, or inspect one image |

## Documents

| Tool | Purpose |
| --- | --- |
| `docx` | Read, create, edit, and inspect Word documents |
| `pdf` | Read, render, create, and manipulate PDFs |
| `pptx` | Read, create, edit, and inspect PowerPoint presentations |

## Web, desktop, and language services

| Tool | Purpose |
| --- | --- |
| `web_fetch` | Fetch an HTTP(S) resource as readable text |
| `web_search` | Search the web for ranked results (title, URL, snippet) through free engines — DuckDuckGo, then Bing, then Brave — failing over automatically when one refuses |
| `http_request` | Send an HTTP(S) request with an explicit method, headers, and body |
| `mcp` | List, call, add, update, and remove MCP servers |
| `lsp` | Navigate language-server symbols, references, implementations, and renames |
| `computer` | Observe and control the desktop when the host enables it. A background watcher records what changes in an observed window between looks, and an observe result carries a "changed since your last look" section; the `changes` action reads that log without a full observe. A window whose accessibility tree never moves - a game, a video, a canvas - is compared by its pixels instead, and a change there reads as a pixel line with no element rows. Each recorded change is put into one sentence by the session's own model (or the workspace's narration model), shown as a `what changed:` line beside the element rows. When the model is asked and writes no sentence, the line says so and names why - for example `what changed: (no sentence: the model answered with reasoning only and wrote no sentence)`. State-changing actions return the post-action state by default (`return_state` defaults to `compact`). |

## Git

| Tool | Purpose |
| --- | --- |
| `git_status` | Show branch and working-tree status |
| `git_history` | Read commits, one commit's files and patch, or file blame |
| `working_diff` | Show staged, unstaged, or combined changes |
| `git_commit` | Commit the index with a validated message |
| `worktree` | List, create, or remove worktrees |

## Skills

| Tool | Purpose |
| --- | --- |
| `skill_list` | List available skills |
| `skill_view` | Load a skill by name |
| `skill_search` | Search the community skill directory |
| `skill_registry` | Install a repository's skills and MCP servers, update, or uninstall |
| `skill_invoke` | Invoke a catalog skill on the user's behalf |
| `skill_lint` | Check a skill description against trigger rules |
| `settings` | Read and change session files, skill directories, and workflow directories |

## Agents

| Tool | Purpose |
| --- | --- |
| `agent.launch` | Start an agent: a cell beside you, a background agent, or the successor that replaces you at a context handoff |
| `agent.status` | Read an agent's current state and recent activity |
| `agent.result` | Read a settled agent's final report |
| `agent.resume` | Resume a settled agent with another message |
| `agent.cancel` | Stop any agent in the workspace by id — a cell, a background agent, or a child you started |

## Workflows

| Tool | Purpose |
| --- | --- |
| `workflow.create` | Compile and save a workflow from a script or path |
| `workflow.validate` | Compile a script without saving it |
| `workflow.edit-script` | Compile and replace a workflow's script |
| `workflow.start` | Start a run from a workflow id or script path |
| `workflow.pause` | Pause at the next step boundary |
| `workflow.resume-run` | Replay a run against its journal and execute unfinished calls |
| `workflow.cancel-run` | Cancel a run and its in-flight sessions |
| `workflow.run-status` | Read a run's journal |
| `workflow.review` | Record review scores, findings, and a verdict |
| `workflow.show` | Read a workflow, its runs, and its script |
| `workflow.index` | List workflows, optionally filtered by latest run status |
| `workflow.scripts` | List scripts in configured workflow directories |
| `workflow.remove` | Remove a workflow and its recorded runs |

## Durable state and experiments

| Tool | Purpose |
| --- | --- |
| `state.get` / `state.set` / `state.delete` | Read, write, or delete a durable state key |
| `state.append` | Append one line atomically |
| `state.list` / `state.find` | List keys or search state |
| `state.history` | Replay the state timeline |
| `state.prune` | Delete keys under a namespace prefix |
| `state.transition` | Attach a claim and its evidence to a state transition |
| `state.verify` | Run attached evidence fail-closed and certify the result |
| `experiment` | Record hypotheses, predictions, verdicts, observations, conclusions, and skips |

## Inspection and context

| Tool | Purpose |
| --- | --- |
| `db_schema` / `db_query` | Inspect the app database with read-only SQL |
| `sqlite_query` | Query a workspace SQLite file read-only |
| `data_query` | Query, validate, or pretty-print a JSON or YAML file |
| `context_edit` | List, remove, shorten, or trim the current conversation's context |
| `command_output` | Read output from a user-run `!` command |
| `openrouter_management` | Manage OpenRouter provisioning keys |
| `cycle_check` | Detect dependency cycles in a supplied construction graph |

A tool result that repeats content the conversation already holds — a re-read of an unchanged file, for example — is trimmed automatically: the earlier copy becomes the same one-line marker `context_edit` uses, naming the call and how to re-fetch it, while the fresh copy stays.

## Outbound gate

A session that has read untrusted content (a fetched page, an MCP result, a community skill) and private data (the app database, an arbitrary SQLite file, the screen, a file outside the workspace) may not make an outbound call: `web_fetch`, `web_search`, `http_request`, `mcp`, and `exec` are refused with `Error [TrifectaGate]` and the refusal says so. The combination is the vulnerability, so it is refused rather than prompted around.

To grant the outbound channel for the session, quote the URL you want reached in a message — `@"https://example.com"`. The grant lasts for the session; a new session starts without it.
