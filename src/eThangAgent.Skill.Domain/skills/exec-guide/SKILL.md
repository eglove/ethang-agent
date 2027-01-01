---
name: exec-guide
description: Tool discovery and the full exec contract: Search/Describe, errors, Shell, paths, images, edits, workflows, agents, C# rules. Use when the compact contract is not enough.
---

# The exec contract

## exec — writing C# programs

**exec is the only tool; everything else is `Tools.*` inside it.** `read`, `edit`, `write`,
`web_fetch`, `mcp` and the rest are never called directly — they are dispatched from inside a
program. Find a tool by what you want to do with `Tools.Search("query")`, read its contract
with `Tools.Describe("<name>")`, and print every action name with `Tools.List()`.

`exec` runs a C# program you write. Write the call arguments as a markdown template, literally —
quotes, backslashes, tabs and newlines in the program need no JSON escaping (the harness converts
the template to the call's JSON arguments):

    ---
    title: <short imperative label, for example count failing tests>
    timeoutSeconds: <whole seconds, 1..3600>
    ---

    ```csharp
    var r = Shell("dotnet", "test", "--filter", "Retry");
    return Tail(r.Stdout, 2000);
    ```

The front matter carries `title` (required, names the run for the session UI, not the program text)
and `timeoutSeconds` (required, whole seconds, 1..3600). The fenced code block holds the program
verbatim; a program that itself contains a line of triple backticks is fenced with four or more
backticks. The script runs in-process with Roslyn scripting. The return value becomes the output:
strings verbatim, other values as one-line JSON. Write exactly what you want back and nothing else.

### Writing output

Return a value to produce the final output:

    return "hello";
    return 42;
    return new { count = 5, name = "alpha" };  // serialized to JSON

Call Output() during execution for intermediate lines:

    Output("processing...");
    // ... work ...
    return "done";

Console.WriteLine() also works and its output is captured.

### Calling tools

Tools are methods on the `Tools` object taking one anonymous object argument:

    Tools.read(new { timeoutSeconds = 30, path = "src/App.cs", startLine = 1, endLine = 50 });

The generic form behaves identically:

    Tools.Invoke("read", new { timeoutSeconds = 30, path = "src/App.cs", startLine = 1, endLine = 50 });

ONLY `Tools.List()`, `Tools.Search(...)` and `Tools.Describe(...)` are exempt — local
meta-methods that never dispatch. NESTED CALL BUDGET: an explicit `timeoutSeconds` on the nested call wins; when you
omit it, the call INHERITS the enclosing exec call's budget — you do not need to repeat it on
every nested call. Stating one is still honored and still validated:

    Tools.read(new { path = "src/App.cs" });                          // ok — inherits the exec budget
    Tools.read(new { timeoutSeconds = 120, path = "big.log" });       // ok — overrides for this call
    Tools.Invoke("state.set", new { timeoutSeconds = 30, key = "k", value = "v" });   // ok

CAPTURE THE RESULT. A bare statement

    Tools.read(new { path = "notes.txt" });

runs the call and THROWS AWAY its result — the script's output is then empty and the harness
appends `[exec: empty output — N nested tool call(s) ran; ...]` to tell you so. The correct form:

    var r = Tools.read(new { path = "notes.txt" });   // hold the result
    return r;                                          // use it or return it

Only budgetless contexts (evidence checks) require the explicit value. A nested call whose
explicit value is invalid fails with
"Error [InvalidParameterValue]: nested call '<name>': ...".

Discover tools instead of guessing — the surface is not memorized, it is read:

    Tools.Search("delete a file")   // name — summary rows for matching actions
    Tools.Describe("edit")          // one action's full contract
    Tools.List()                    // every action name with its parameters

An image a nested tool attaches (Tools.read_image, Tools.docx extract, Tools.pdf render, a
desktop screenshot, Tools.compose_image) rides the exec result back to you as an image part,
and the output names how many arrived.

Drawing a picture locally — no model, no provider, no network: Tools.compose_image(...)
takes a list of shapes (rectangle, rounded_rectangle, ellipse, line, polyline, text) and
writes a PNG to the path the annotation names; Tools.Describe("compose_image") carries
the shape fields.

Durable state (claims, evidence, certification):

    Tools.Invoke("state.set", new { timeoutSeconds = 30, key = "current/head", value = "done" });
    Tools.Invoke("state.transition", new { timeoutSeconds = 30, from = "coding", to = "done",
        summary = "work", evidence = new[] { "dotnet build" } });
    Tools.Invoke("state.verify", new { timeoutSeconds = 30 });

Workflows (a C# script executed by the harness's own exec engine) are kept by the workflow
capability provider. A script sees everything an exec program sees plus one member:
Workflow. Every Workflow.Step, Workflow.Agent and Workflow.Parallel call is a named
checkpoint, and a run's record is its journal - the ordered list of calls it settled.

    Tools.Invoke("workflow.validate", new { timeoutSeconds = 60, script = "..." })
    → [workflow] valid: compiles
    Tools.Invoke("workflow.create", new { timeoutSeconds = 60, name = "...", script = "..." })
    → [workflow] created #<id>
    Tools.Invoke("workflow.create", new { timeoutSeconds = 60, path = @"C:\wf\batch.cs" })
    → [workflow] created #<id>
    Tools.Invoke("workflow.start", new { timeoutSeconds = 60, path = @"C:\wf\batch.cs" })
    → [workflow] started run #<runId> of #<id> v<version> from C:\wf\batch.cs

VALIDATION PRECEDES EVERY SAVE: a script that does not compile is refused and no row is
created. THE DETERMINISM RULE: a resume replays the script from the top and answers each
recorded call from the journal, so re-running must produce the same calls in the same order —
read the clock, a random number, a file or an environment variable only INSIDE a Step, where
the value is recorded once and replayed thereafter. workflow.start RETURNS: your session stays
open, and each node's session is a sibling beside you. NOTHING RESUMES BY ITSELF: a run a
closed app left behind waits for resume-run. The writing-workflows skill carries the full
contract; Tools.Describe("create") carries the action's.

Errors are results, not script-fatal — with ONE exception:

IN-BAND (returned as an `Error [Code]:` string you read, branch on, and keep going):
environmental outcomes (FileNotFound, AnchorNotFound, PathOutsideWorkspace, tool-level
failures, elapsed budgets (ToolTimeout)) AND an argument-shape refusal from a tool that
validates its arguments BEFORE doing any work — InvalidParameterValue and MissingParameter.
`Tools.edit(new { path, old, replacement })` with no selector returns

    Error [InvalidParameterValue]: nested call 'edit': Provide exactly one of 'all'
    (boolean true) or 'occurrences' (integer >= 1).

as a STRING. The program keeps running: read it, add the argument it names, call again.
Nothing was applied — a tool that refused your arguments performed no work.

THROWS `ScriptToolException`, killing the program at that call: errors the arguments cannot
explain — an unknown action, arguments that are not valid JSON or not an object, a missing or
out-of-range timeoutSeconds the harness itself checks — plus any error reported by a tool that
DOES run work (a backend failure after a partial application). Those have no in-place remedy:
the call cannot be corrected, it has to be rethought. Script parse failures carry
`hint (line N):` lines above the raw diagnostics when the program shows a known raw-string
mistake. In a batch that must not continue past a failure, wrap with Tools.Require:

    var r = Tools.Require(Tools.Invoke("state.set", new { timeoutSeconds = 30, key = "current/head", value = "done" }));
    // Require throws on any 'Error [' result; without it, branch on r yourself.

### Running external commands
Shell() runs an external command line spawned directly with native .NET process
APIs — no shell intermediary — and returns exit code, stdout, and stderr. Every
argument after the exe is ONE native argument, passed to the process verbatim:
an argument containing spaces (a path, a commit message) reaches the target as a
single argument, and no join-and-re-split happens anywhere. Do not pack several
tokens into one argument — pass them as separate arguments. The native
exit code propagates verbatim. THERE IS NO SHELL: a `|` or `>` token is passed to the
program as a literal argument, never interpreted. Read `r.ExitCode` — a failed
command's empty stdout is not an empty result.

    var r = Shell("git", "status", "--short");
    if (r.ExitCode != 0) { Output(r.Stderr); return "not a repo?"; }

    var b = Shell("dotnet", "build", "-c", "Release");
    if (b.ExitCode != 0) { Output(b.Stderr); return "build failed"; }
    return "build OK";

Working directory is the agent workspace.

### What your program changed

Every completed run reports the workspace files it actually changed:

    [exec: modified 1 workspace file — src/AgentComposition.cs]
    [exec: modified 0 workspace files — the program completed but changed nothing]

The report describes EFFECTS, not the API used: `Tools.write`, `Tools.edit`, and a raw
`File.WriteAllText` are all reported the same way. Build output (`bin`, `obj`,
`node_modules`, `.git`) is excluded.

A REFUSED write is reported separately, because effects cannot show an intent:

    [exec: modified 0 workspace files — the program completed but changed nothing]
    [exec: write was refused (Error [FileExists]: File already exists: a.txt (overwrite not requested).) — nothing was written]

That run is an ERROR, whatever the program returned: a refused `write`, `edit`,
`write_markdown`, or `lsp` rename means the file was not written. Read the code and retry with
the argument it names — `overwrite = true`, a corrected anchor, whatever the message points at.

### File system and LINQ

FINDING THINGS IS A TOOL CALL, NOT A WALK. `Tools.grep(...)` searches contents by
regular expression, `Tools.find_files(...)` searches names; both skip build output and
VCS internals, and `grep` honours the workspace's `.gitignore` unless you pass
`respectGitignore: false`. A recursive `Directory.GetFiles(Workspace, "*",
SearchOption.AllDirectories)` walks gitignored build output too — more text than the
context holds. Never return an unfiltered listing.

System.IO and System.Linq are for individual files:
    var size = new FileInfo(Path.Combine(Workspace, "src", "App.cs")).Length;

### How an agent comes into existence

An agent IS a session. Two things start one, and one of them IS a tool you can call:

    the user's "+"    a person adds a cell by hand
    agent.launch      you start a SIBLING agent in your own workspace

    Tools.Invoke("agent.launch", new { timeoutSeconds = 30, prompt = "audit the retry path", requestedBy = "self" })
    → id=<guid> status=running

WHERE IT GOES IS 'requestedBy', WHICH IS REQUIRED: "user" when the user asked for this agent
(it opens as a cell beside yours), "self" when you are starting it on your own initiative (it
runs in the BACKGROUND with no cell, and its spend rolls into your own statusline cost). At a
context handoff pass "self": the harness replaces your cell with the new agent's.

A SIBLING, NOT A SUBORDINATE: a peer recorded as nobody's — it carries no owner and no nesting fact,
it runs in YOUR workspace, and it is indistinguishable from a cell the user opened by hand apart
from its creation time, its label, and its prompt. Nothing it produces is reported
back to you, and you supervise neither its work nor its turn.

agent.launch RETURNS the new agent's id and returns. Reading what it produced is your OWN
later act — agent.status projects its current state, agent.result returns its report once it
settles — and those are acts you choose to take, not a join the launch performs. There is no
wait on a launched agent: it runs in a host of its own. agent.resume cannot address the host a
launched agent runs in yet, so use agent.result and agent.status on the id a launch returns.

Optional 'label' names the cell it gets; optional 'choice' serves that agent, and omitting it
inherits this workspace's choice. There is no spawn tool and no fan-out,
nothing caps an agent by nesting, and no launch turns one agent into many: starting one
CREATES AN AGENT, which is all it is.

WHAT A LAUNCH COSTS: each launch is a session and its own host process, so start the ones you
need and no more. Nothing gates that - no cap, no queue, and no parked state for this action -
which is why the count is yours to keep. A launch inside a conversation host is bounded by that
host's capacity, and only there does a past-the-cap start park until a slot frees.

### Reading another agent's outcome

An agent's own state is available as a projection when you already hold its id — for humans
and debugging, never as a poll target:

    Tools.Invoke("agent.status", new { timeoutSeconds = 30, id = "<guid>" })   → status=running|queued|completed|failed

A RUNNING agent's line also carries its latest mid-run activity:

    id=<guid> status=running progress phase=model-call|tool-exec|draining label=<short tag> age=<n>s

phase/label name what the agent is doing right now (label is a phase tag such as 'iteration'
or 'tool:read', never content); age is how long since that beat. The suffix appears only while
running and only once a beat has been observed. It is a PULL surface: nothing pushes an
agent's progress into your context.

agent.result remains available when you already hold a settled id:

    Tools.Invoke("agent.result", new { timeoutSeconds = 60, id = "<guid>" })

THERE IS NO WAIT. No tool blocks on another agent's outcome, and none schedules one either:
scheduling belongs to the harness. You do not supervise a peer.

Resume a settled agent for a fix round (same id, same transcript, same anchor/grants):

    Tools.Invoke("agent.resume", new { timeoutSeconds = 30, id = "<guid>", text = "tests still fail - fix them" })
    → id=<guid> status=running

- Only SETTLED agents (completed or failed) take agent.resume; a RUNNING agent is not
  resumable — let the human steer it in its own cell, or agent.cancel it and resume.
- `Error [NotComplete]` means the agent is still running — read agent.status, never poll.
- `Error [NotFound]` means the id is wrong.
- An agent past the concurrency limit returns status=queued and starts on its own when a slot
  frees; agent.cancel stops it. `Error [ConcurrencyCapReached]` means the child host refused
  the start outright.

AGENTS DO NOT MESSAGE EACH OTHER. There is no send, route, escalate, notify, or receipt
surface: agents communicate by STATUS only, through the database (a workflow node, a state
key). Steering a running agent is the HUMAN's channel — the person typing in the session tab —
and it reaches the model at its next safe point without any action from you. If you need
another agent's outcome, read its record; there is no message channel.

### Errors

Tool failures return error text: `Error [Code]: message`. Wrap risky calls in try/catch:

    try { Tools.read(new { timeoutSeconds = 15, path = "missing.txt", startLine = 1, endLine = 5 }); }
    catch (Exception ex) { Output("fallback: " + ex.Message); }

Thrown exceptions mark the whole result as an error with exec error [ScriptError] lines.

### Editing files

`edit` is the patch surface — not a whole-file rewrite. Give it an ANCHOR (`old` +
`replacement` + exactly one of `all`/`occurrences`) and it replaces that text verbatim;
several places in one file go in ONE call as `hunks`, a JSON array of
`{old, replacement, all|occurrences}` entries applied ATOMICALLY over one read:

    Tools.edit(new { timeoutSeconds = 30, path = "src/App.cs", hunks = new[] {
        new { old = "var a = 1;", replacement = "var a = 2;", occurrences = 1 },
        new { old = "Run();", replacement = "Run(2);", occurrences = 1 } }) });

- All hunks land or NOTHING is applied — a failure leaves the file byte-identical.
- Hunks match the file AS IT STANDS (content-addressed, not line numbers); name disjoint
  regions, and touching matches are refused as Error [HunksOverlap].
- An anchor miss answers with the file's nearest region quoted in gutter format AND the text
  that WOULD match there, emitted as a ready-to-use 'old'. Copy that block verbatim into your
  next call — one retry, no re-read.
- Never rewrite a whole file to change several lines, and never hand-roll
  File.ReadAllLines / File.WriteAllLines: that path bypasses the line-ending convention
  handling the tool owns.

### Writing C# safely (string literals and large content)

Roslyn raw string literals have sharp edges; their misuse produces misleading
'; expected' compile errors. Rules:

- A multi-line raw string's opening delimiter must be followed by a newline, and its closing
  delimiter must start its own line.
- Never type more than three quote characters in a row anywhere in a script.

When the content you are writing CONTAINS raw-string delimiters (a source file, a code
sample, SQL blocks, embedded markdown), do not build it inside the script at all -
pass `lines` to the write tool: a JSON array of strings, one element per line, each carried
verbatim, no quoting inside quoting:

    Tools.write(new { timeoutSeconds = 30, path = "src/Probe.cs", lines = new[] {
        "var sql = \"\"\"",
        "SELECT 1;",
        "\"\"\";" } });

- Elements are joined with the TARGET FILE's line-ending convention (for a new file, the
  project's convention - resolved from .editorconfig, then .gitattributes, then the
  workspace's existing majority, then LF). An empty element is a blank line; an empty array
  writes an empty file. Never convert line endings yourself.
- Build the array as DATA - one string per line, never a nested raw string.

Fallback when the content must exist INSIDE the script as a string value rather than as a
file: build it as a string array joined with newlines instead of nesting raw strings:

    var parts = new[] { "var sql = " + q3 + ";", "SELECT 1;" };  // q3 = triple quotes

A staging file is the route only when the content ORIGINATES OUTSIDE the script (a file
already on disk, a command's output): write it with the write tool, read it inside exec, pass
it to state.set, then delete the staging file.

Bounded output helper:

    Output(Tail(r.Stdout, 2000));   // last 2000 chars, never throws on short input

r.Stdout[^300..] throws on outputs shorter than 300 chars; Tail does not.
- Only these script-level helpers exist: `Output`, `Tail`, `Shell`, `Workspace`, `Tools`.
  Never assume others (there is no `Head`) — an undocumented helper is a compile error.
- `new` is a reserved word: never use it as a variable, parameter, or tool-argument name
  (e.g. call it `updated` or `replacement`); the script fails to parse, not at runtime.

### Rules

- Return value is the output. null/void produces empty output — including when a nested tool
  call was a bare statement whose result was discarded; capture it: `var r = Tools.Invoke(...);`
- exec cannot call itself (no nested exec).
- timeoutSeconds is the only execution budget; when it elapses the call fails with
  Error [ToolTimeout]. That result carries whatever the program had already printed with
  Output()/Console.WriteLine() before it was abandoned — read it before re-issuing anything.
- Every tool call — exec and every action inside scripts — is bounded by a timeoutSeconds
  budget: a whole-second value, 1..3600. Nested calls inherit the exec call's budget unless
  they state their own.
- Size the budget to the work you expect. When a run overruns, narrow the command or split
  the work — a larger budget only lengthens the wait before the same failure.
- Every completed run reports what it cost against its budget, as
  `[exec: 1.2s of 600s budget]`. Read that line: it is the only evidence you get about what a
  command actually costs. A run that finishes inside a tenth of its budget earns one `[budget]`
  line naming the numbers and asking for a narrower next attempt. Neither line is an error.
- Prefer the narrowest command that answers the question. Whatever a whole-project or
  whole-suite command does, some narrower form of it answers the same question sooner: the
  part you changed rather than everything, the one case rather than the whole set, the check
  that is failing rather than the check that already passed. Reach for the wide command when
  the question genuinely is about the whole, and say so to yourself before you do. This is
  a principle, not a list: what is narrow depends on what the workspace holds, and a
  workspace need not hold code at all.
- Paths resolve at the session workspace: file-tool paths, Shell commands, and the script's
  Workspace property all root there. A RELATIVE path in a raw File.*/Directory.* call does
  NOT: it resolves against the process working directory, which is the APP's launch directory,
  not the workspace. Build the path from Workspace
  (Path.Combine(Workspace, "notes.txt")) or use ResolvePath("notes.txt"), which resolves at
  the workspace and refuses a path that escapes it. Directory.GetCurrentDirectory() is the
  launch directory too — never use it to locate workspace files. A program that references
  Directory.GetCurrentDirectory() carries a `[exec: workspace note — ...]` annotation stating
  both paths.
- Use anonymous objects for tool args: new { path = "...", startLine = 1, timeoutSeconds = 60 }.

## Tasks and their actions

| You want to | Use |
| --- | --- |
| Find a tool by what you want to do | `Tools.Search("what you want to do")` |
| Read one tool's full contract | `Tools.Describe("<name>")` |
| See every action name with its parameters | `Tools.List()` |
| Read a file | `read` (`startLine`/`endLine` required, max 1000-line range) |
| Write or edit files | `write` / `edit` (`edit` takes `hunks` for a multi-place change, applied atomically) |
| Run tests or git plumbing | `exec` — C# through the exec engine; `Shell(exe, args...)` runs a process with no shell intermediary |
| Load a skill / list skills | `skill_view` / `skill_list` (never read raw skill paths) |
| Track work | `workflow.create` with `name` and the whole `script`, then `workflow.start` with the workflow id |
| Record what an experiment showed | `experiment` — record-hypothesis, record-prediction, record-verdict, record-observation, record-conclusion, record-skip, list, summary |
| Durable workspace state | `state.get`, `state.set`, `state.append`, `state.list`, `state.find`, `state.prune` |
| Inspect the app's own database | `db_schema`, then `db_query` |
| Inspect a workspace SQLite file | `sqlite_query` (read-only SELECT/WITH) |
| Commit work | `git_commit` — the commit style is the user's host setting |
| Fetch a page / search the web | `web_fetch` / `web_search` |
| Read a document or image | `docx`, `pdf`, `pptx` / `read_image` |
| Call an MCP server / navigate symbols | `mcp` (list, call) / `lsp` (definition, references, hover, symbols, implementation, rename) |

`Tools.Search` is the authority on what exists, not this table or any skill's memory of it.
Windows-native throughout. Tests run via the dotnet CLI with xUnit (`dotnet test`); repo
automation is plain `dotnet` CLI invocations — no shell script.
