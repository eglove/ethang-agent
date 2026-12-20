---
title: Tool catalog
summary: What the model can do, grouped by area.
group: Reference
order: "02"
---

Every capability is a tool with a strict contract. A tool error comes back to the model as a tool result, so the model reads it and corrects itself.

## Execution and files

| Tool | What it does |
| --- | --- |
| `exec` | Run a C# program in the workspace: call tools, run commands, read and write files |
| `read` | Read lines from a text file |
| `write` | Create or overwrite a workspace file |
| `edit` | Replace exact text in a file; several hunks apply atomically |
| `find_files` | Search the workspace for files by name pattern |
| `read_image` | Read an image file and attach it to the result |
| `compose_image` | Draw an image from shapes and save it as a PNG |

## Documents

| Tool | What it does |
| --- | --- |
| `docx` | Read, edit, create and inspect `.docx` documents |
| `pdf` | Read, render, create and manipulate PDF documents |
| `pptx` | Read, edit, create and inspect `.pptx` presentations |

## Web, protocol and language servers

| Tool | What it does |
| --- | --- |
| `web_fetch` | Fetch a web page or resource over HTTP(S) and return readable text |
| `mcp` | List and call tools on configured MCP servers |
| `lsp` | Language-server symbol navigation: definition, references, hover, rename |
| `computer` | Control the desktop: observe, click, type, paste |

## Git

| Tool | What it does |
| --- | --- |
| `git_status` | Show branch and working-tree status |
| `working_diff` | Show the staged, unstaged or full working-tree diff |
| `git_commit` | Commit the index with a validated message |
| `worktree` | List, create or remove a worktree |

## Skills

| Tool | What it does |
| --- | --- |
| `skill_list` | List the available skills |
| `skill_view` | Load a skill's full content by name |
| `skill_search` | Search the community skills directory |
| `skill_registry` | Install, update or uninstall a community skill |
| `skill_invoke` | Invoke a named catalog skill on the user's behalf |
| `skill_lint` | Check a skill's description against the trigger rules |

## Agents

| Tool | What it does |
| --- | --- |
| `agent.launch` | Start a sibling agent in the same workspace |
| `agent.status` | Project an agent's current state |
| `agent.result` | Fetch the final report of a settled agent |
| `agent.resume` | Resume a settled agent with a new message |
| `agent.cancel` | Interrupt a running agent |

## Workflows

| Tool | What it does |
| --- | --- |
| `workflow.create` | Create a workflow from a script, compiling it first |
| `workflow.validate` | Compile a script and report what is wrong |
| `workflow.edit-script` | Replace a workflow's script, compiling it first |
| `workflow.start` | Create a run and hand it to the harness |
| `workflow.resume-run` | Resume a run by replaying its script against its journal |
| `workflow.pause` / `workflow.cancel-run` | Pause or cancel a run |
| `workflow.run-status` | Render one run's journal |
| `workflow.review` | Record a review verdict with scores and findings |
| `workflow.show` / `workflow.index` / `workflow.scripts` | Read definitions, runs and scripts |

## Durable state and experiments

| Tool | What it does |
| --- | --- |
| `state.get` / `state.set` / `state.delete` | Read and write a durable state key |
| `state.append` | Append one line to a state value atomically |
| `state.list` / `state.find` / `state.history` | List, search and replay state |
| `state.transition` | Attach a claim with evidence |
| `state.verify` | Run attached evidence fail-closed and certify |
| `experiment` | Record hypotheses, predictions, verdicts, observations, conclusions and skips |

## Inspection and context

| Tool | What it does |
| --- | --- |
| `db_schema` / `db_query` | Inspect the app's own database, read-only |
| `sqlite_query` | Run a read-only query against a workspace SQLite file |
| `context_edit` | List, remove, shorten or trim this conversation's own context |
| `command_output` | Read the stored output of a user command |
| `openrouter_management` | Manage OpenRouter provisioning keys |
| `cycle_check` | Detect dependency cycles in a construction graph |
