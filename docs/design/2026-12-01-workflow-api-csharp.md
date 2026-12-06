# Workflow API in C#: Build-Out Plan

**Status:** complete. Every box is checked.

Replaces `docs/design/2026-12-01-workflow-engine-build-out.md`. That plan assumed a workflow
had to be data — a YAML document parsed into a graph. This plan assumes a workflow is a
**program**, written in C#, executed by the harness's own exec engine.

The reason for the change is simple and was available from the start: the model already writes
this language every turn. There is no vocabulary to teach, no parser to build, no expression
language to get subtly wrong, and no executor per node kind. Most of the previous plan existed
only to reconstruct a programming language badly.

---

## What this replaces

Today a workflow is a YAML document stored in the app database, parsed by
`Microsoft.Agents.AI.Workflows.Declarative`, and executed on Microsoft's graph engine.

Everything in that sentence goes away: the declarative package, the YAML validator, the graph
runner, the node-kind vocabulary, the `workflow.*` capability provider's document handling, and
the Workflows pane's graph of declared nodes.

What survives is the part that was never Microsoft's: the workflow store, the run lifecycle, the
per-run advance gate, the settlement watcher, the event stream, and the recovery of runs left
open by a closed app.

## What already exists and is reused

Verified by reading the code, not assumed:

- `IExecEngine` / `CSharpScriptExecEngine` — Roslyn scripting with a per-run **collectible**
  `AssemblyLoadContext`, so a submission's assembly unloads when the run settles. The leak
  contract in that file (46–81 MB live heap per call without it) is the reason a new engine is
  not written; this one is reused.
- `ScriptGlobals` — the host object scripts see: `Workspace`, `Tools`, `Shell`, `Output`,
  `State`, `PathResolver`. Workflow scripts get the same surface plus `Workflow`.
- `Shell(exe, args...)` — native process spawn, no shell, verbatim arguments, process-tree
  guard, drain-on-cancel.
- `agent.launch` / `agent.status` / `agent.result` — sibling sessions.
- `IWorkflowStore`, `WorkflowRun`, `WorkflowNodeState` — durable runs and node records.
- `IAgentEvents` — the fact stream that wakes the UI.
- `WorkflowRunner.AdvanceAsync` — the idempotent per-run advance gate.
- `AgentSettlementWatcher` — knows when a launched session has settled.
- `IWorkflowSessionRunner` — launches one session for a node and answers its report once its turn ends.

---

## 1. The Workflow API

The surface a workflow script calls. Every public call is a checkpoint boundary.

- [x] `Workflow.Step<T>(string id, Func<Task<T>> body)` — runs a body, records its value,
      returns the recorded value on replay.
- [x] `Workflow.Step(string id, Func<Task> body)` — the void form.
- [x] `Workflow.Agent(string id, string prompt, string? label = null, string? model = null)` —
      launches a session through the existing launch path, waits for its turn to end, returns its
      report. Nothing judges the node afterwards; a session that failed fails the call.
- [x] `Workflow.Parallel<T>(IEnumerable<T> items, Func<T, int, Task<R>> body, int maxConcurrency)` —
      concurrent iteration with deterministic result order. **Fails the run on the first item that
      fails**, after the in-flight items settle. The `Task.WhenAll` analogue.
- [x] `Workflow.ParallelSettled<T>(IEnumerable<T> items, Func<T, int, Task<R>> body, int maxConcurrency)` —
      concurrent iteration where an item's failure is captured rather than propagated. Every item
      runs to completion or failure; the result is one outcome per input, in input order, each
      carrying either a value or its error. The `Task.WhenAllSettled` analogue.
- [x] The two differ only in what a failure does. Both guarantee input-order results and both
      honour `maxConcurrency`; a script picks per fan-out, exactly as JavaScript does.
- [x] `Workflow.Value<T>(string id)` — reads a value recorded by an earlier step, for use in a
      later step's body.
- [x] `Workflow.Log(string message)` — a progress line that reaches the run's record and the UI.
- [x] `Workflow.Fail(string reason)` — fails the run with a named reason.
- [x] Every call takes an explicit `id`; an id used twice in one script is a validation error.
- [x] The API is the *only* way a workflow reaches the harness. `Shell` and `Tools` remain
      available because `ScriptGlobals` provides them, and their output is what a `Step` body
      typically contains.

## 2. Replay and resume

The hard part, and the reason this needs a real design rather than a loop.

- [x] A run records an ordered journal: `(stepId, kind, state, value, startedAt, endedAt)`.
- [x] On resume the script is re-executed from the top.
- [x] A `Step`/`Agent` whose id is already recorded as succeeded returns its recorded value
      **without running its body**.
- [x] The first call whose id is not recorded executes for real, and the run continues from there.
- [x] A call recorded as failed is re-executed (the repair-then-resume contract).
- [x] Values are stored as JSON; a value that cannot round-trip is a named error at record time,
      not a silent loss at resume.
      **Measured constraint (increment 1).** System.Text.Json retains any type handed to it for the
      process lifetime, on every path: `Serialize` with a per-call options instance, `Serialize`
      with the default singleton, and `Deserialize` with a per-call instance all keep a collectible
      assembly alive past twenty forced collections. A fresh options instance does not help and is
      worse than the singleton, because each instance is a new cache key. So a recorded value is
      **projected into default-context types before it is written**, and a replay reads back the
      projected shape (dictionary, list, primitive) rather than the script's own type. Handing a
      script-declared type to the serializer would pin one submission per step, which is the
      2026-10-19 leak with a different trigger. `SerializerRetentionProbe` in
      `tests/eThangAgent.Roslyn.ACL.Tests` holds all four measurements.
- [x] The journal is written as each call settles, not at the end, so a process kill loses at
      most one step.
- [x] A `ParallelSettled` item's failure is recorded as that item's outcome, not as a failed
      step: the fan-out succeeds and carries the errors as data, so a resume does not re-run the
      items that already settled.
- [x] A `Parallel` failure records the failing item and leaves the others' outcomes recorded, so a
      resume after repair re-runs only the item that failed and the ones that never started.
- [x] Determinism rule, stated in the skill and enforced where it can be: **no wall-clock,
      randomness, or environment read before the last checkpoint** unless it is inside a `Step`.
- [x] A replay that reaches a call id the journal does not have runs it, whether or not the
      journal records a failure before it: the journal says what happened, not what the script
      must contain.
- [x] A run resumes whatever status it holds. The fingerprint identifies what ran; it does not
      gate a resume, and neither does a run's status.

## 3. Run model

Reuse the existing store; the shape of a run changes from nodes-in-a-graph to steps-in-a-journal.

- [x] `WorkflowRun` carries the script path (or definition id), the content fingerprint, and the
      journal.
- [x] `WorkflowNodeState` becomes `WorkflowStepState`: id, kind, status, detail, timestamps.
- [x] Statuses: `Pending`, `Running`, `Paused`, `Completed`, `Failed`, `Cancelled` — unchanged.
- [x] `Completed` and `Cancelled` end a run; `Failed` does not, because its journal records what
      settled before it stopped and resuming continues from there.
- [x] A step's detail carries what it produced (a truncated preview for long values).
- [x] The run's own record carries the script's exit value.
- [x] Migration for existing rows: a run recorded under the old shape is readable and resumable;
      its journal answers the calls it recorded and the rest run.

## 4. Execution

- [x] `WorkflowScriptRunner` implements `IWorkflowGraphRunner` (the seam and its name stay; the
      implementation changes).
- [x] Compile the script once per run through `CSharpScriptExecEngine`'s existing path, with the
      collectible `AssemblyLoadContext`.
- [x] Compile errors are a validation failure naming line and column, before the run starts.
- [x] A workflow script's globals include `Workflow`; the exec tool's globals do not.
- [x] The run's cancellation token reaches `Workflow.Agent` so cancelling a run cancels its
      in-flight sessions.
- [x] Pause: cooperative, checked between calls, never mid-call.
- [x] A `Step` body's exception fails the step and the run, carrying the exception's message.
- [x] Facts published as they happen: step started, step succeeded, step failed, run settled.
- [x] The native-interop gate and the workspace-path rules that `exec` already enforces apply
      unchanged to workflow scripts.

## 5. Trust model

A workflow script is code, and code from a global directory is code someone else wrote.

- [x] A workflow directory inside the workspace: script runs with the workspace's normal rights.
- [x] A workflow directory outside the workspace: script runs with the same rights, because
      `exec` already grants them — but the *directory* must be a configured, user-approved
      workflow directory, not an arbitrary path.
- [x] A script may not be started from a path that is neither the workspace nor a configured
      workflow directory. Named refusal.
- [x] The script's content fingerprint is recorded on the run, so what ran is identifiable after
      the file changes.
- [x] A script that has changed since its last run is shown as changed in the catalog.
- [x] Documented plainly in the skill: running a workflow runs its code.

## 6. Workflow directories

Same discovery contract as skills.

- [x] Global workflow directories preference (app Settings window).
- [x] Workspace workflow directories preference (workspace settings window).
- [x] Stored as preference rows, not files.
- [x] Scan on open and on change, event-driven, no polling.
- [x] Script header carries `name` and `description` (a comment block or an attribute) and both
      are announced in the listing the model reads.
- [x] Workflows appear in `@` completion, marked by origin.
- [x] Workspace shadows global on the same name.
- [x] A script that does not compile is reported in the listing with its first error, not
      silently omitted.
- [x] `workflow.start` accepts a path as well as a definition id.

## 7. Surfaces

- [x] The Workflows pane lists scripts (path, name, origin, last run) and database definitions.
- [x] The graph view draws **steps as they are recorded**, not nodes declared ahead of time.
- [x] A step shows its id, kind, status, duration, and a preview of its value.
- [x] A running script shows the step it is in.
- [x] A run waiting on an agent shows which session it is waiting for.
- [x] `workflow.show`, `index`, `run-status`, `start`, `pause`, `resume-run`, `cancel-run`,
      `review`, `remove` all work against scripts.
- [x] `workflow.validate` compiles the script and returns its errors; it saves nothing.

## 8. The capability provider

- [x] `create` accepts a script path or inline source; the YAML parameter is removed.
- [x] `edit-document` becomes `edit-script`.
- [x] `validate` compiles instead of parsing YAML.
- [x] Output contracts rewritten for the new shapes.
- [x] `show` renders the journal, not a node list.

## 9. Skills

- [x] `writing-workflows` rewritten from scratch for the C# API.
- [x] It teaches the API surface and nothing else — no vocabulary table, because there is none.
- [x] It teaches the determinism rule, in plain terms: **do not read the world outside a
      `Step`.** A workflow's progress is remembered by re-running the script from the top and
      skipping calls already recorded. That only works if re-running produces the same calls in
      the same order. So anything that can change between two runs — the clock, a random number,
      a file on disk, an environment variable — must be read *inside* a `Step`, where its result
      is recorded once and replayed thereafter. A script that reads the clock directly gets a
      different value on resume, and its calls no longer line up with what was recorded.
- [x] It teaches when to use `Step` (deterministic) versus `Agent` (judgment).
- [x] It teaches `Parallel` and the deterministic-order guarantee.
- [x] It carries worked examples of the two supported shapes: a sequential pipeline and a
      concurrent fan-out with a gather. Both are plain code, not library functions.
- [x] It states that handoff, group chat and magentic are out of scope, so a reader does not
      look for them.
- [x] It states the repeatability contract: a step re-runs from scratch after a failure.
- [x] It carries one complete worked example.
- [x] `reviewing-workflows` updated.
- [x] A section on repairing a failed run from chat, then resuming.

## 10. Removal

**Removal is not a phase at the end. It is a switch flipped at the close of each increment,**
because the constitution requires every change to leave the build green and the tree clean, and
"build everything new, then delete everything old" leaves two engines live for weeks.

The seam already exists for this: `IWorkflowGraphRunner` is resolved through a carrier, so the
composition root can point at either implementation and each increment ends with one of them
live and the other deleted.

- [x] **Increment A, after the replay engine works:** switch the composition root to
      `WorkflowScriptRunner`, then delete `DeclarativeWorkflowGraphRunner`,
      `SessionResponseAgentProvider` and `ValidationOnlyAgentProvider` in the same change.
- [x] **Increment B, after scripts validate:** delete `DeclarativeWorkflowYamlValidator` and
      `WorkflowDocument`, and remove `Microsoft.Agents.ObjectModel` usage.
- [x] **Increment C, after the capability provider speaks scripts:** remove the
      `Microsoft.Agents.AI.Workflows.Declarative` package reference.
- [x] **Increment D, after the pane draws journals:** delete every test that pins declarative
      behaviour.
- [x] Delete `WorkflowMcpToolHandler` if the MCP path moves into the API.
- [x] Delete the four smoke-test definitions and their runs (see below).
- [x] Confirm the build is green and `git status --porcelain` is empty.

**Nothing user-visible breaks before its replacement works.** The Workflows pane keeps drawing
declarative graphs until journals render; the `workflow.*` tools keep accepting YAML until
scripts are proven; the skill keeps teaching the old vocabulary until the new one is real. Each
is a switch flipped at the end of its own increment.

## 11. Tests

- [x] A sequential script of three `Agent` calls runs them in order and passes each report to
      the next.
- [x] A `Parallel` fan-out over a computed list gathers every result in input order.
- [x] `Parallel` fails the run when one item fails, and the failure names the item.
- [x] `ParallelSettled` completes when one item fails, and that item's outcome carries the error
      while the others carry values.
- [x] `ParallelSettled` with every item failing still completes, with every outcome an error.
- [x] A resumed `ParallelSettled` re-runs only the items with no recorded outcome.

- [x] `Step` returns its body's value.
- [x] `Step` on replay returns the recorded value and does not run the body.
- [x] A failed step re-runs on resume.
- [x] `Agent` launches exactly one session per id.
- [x] `Agent` on replay does not launch a second session.
- [x] `Parallel` preserves input order in its results regardless of completion order.
- [x] `Parallel` honours `maxConcurrency`.
- [x] Cancelling a run cancels its in-flight sessions.
- [x] Pause is observed between calls, never mid-call.
- [x] A script that does not compile is refused before any run row is created.
- [x] A duplicate step id is refused at validation.
- [x] The journal survives a process kill and resumes at the right step.
- [x] A changed script resumes: the calls the journal records replay and the new ones run.
- [x] Directory discovery: global, workspace, shadowing, uncompilable file, change detection.
- [x] Doctrine tests still pass.

## 12. Acceptance

- [x] A workflow script in a configured directory runs end to end from `workflow.start` with a
      path: deterministic `Step`s around `Shell` calls, sequential `Agent`s, a `Parallel` over a
      computed list, and a branch.
- [x] The same script is editable by the user and by the model.
- [x] A script that does not compile is refused, and the message names line and column.
- [x] A run killed mid-flight resumes at the right step without repeating completed work.
- [x] A pipeline shaped like `job-resume-batch` is written as a script and runs: fetch, filter and
      chunk as `Step`s, scoring and resume writing as `Agent`s, a `Parallel` over computed
      ranges, a review `Agent`, and a final land `Step`. Not the real pipeline — the same *kind*
      of work.
- [x] The whole thing fits in roughly 150 lines and reads top to bottom.

---

## Sizing

| Section | Estimate |
| --- | --- |
| 1. Workflow API | 2 days |
| 2. Replay and resume | 3 days |
| 3. Run model | 1.5 days |
| 4. Execution | 2 days |
| 5. Trust model | 1 day |
| 6. Workflow directories | 2 days |
| 7. Surfaces | 2 days |
| 8. Capability provider | 1 day |
| 9. Skills | 1 day |
| 10. Removal (four switches, woven into the increments above) | 0.5 day |
| 11. Tests | woven through, plus 2 days |
| 12. Acceptance | 1.5 days |
| **Total** | **~19.5 days** |

Against ~32 for the YAML parser plan. The saving is not the API — it is that sections 1–4 and 9
of that plan (expression layer, parser, thirty executors, vocabulary) do not exist here.

## Risks

- **Replay correctness is the whole risk.** Everything else is wiring. A replay that re-runs a
  completed `Agent` spends money and duplicates work; a replay that skips an unrecorded step
  silently loses work. Section 2 is first for that reason.
- **Determinism is a contract the author must keep.** Resume works by re-running the script and
  skipping recorded calls, so anything read from outside a `Step` can differ on the second run
  and shift the sequence of calls out of alignment with the journal. This cannot be enforced
  mechanically; it can only be stated in the skill, and caught when a resume misaligns. It is
  the one rule a script author has to understand rather than obey.
- **Trust widens.** A workflow file is code that runs again later, possibly written by a
  different session. That is a real change from a data document and the reason section 5 exists.
- **The graph view degrades.** A declared graph can be drawn before it runs; a journal can only
  be drawn after. That is a genuine loss, accepted for everything else gained.
- **Roslyn scripting has a known leak history.** The existing engine solved it with a collectible
  ALC; a new code path that bypasses that engine would reintroduce it. Reuse is mandatory, not
  stylistic.

## Decisions settled

- A workflow is a C# script, not a data document.
- Every harness call is an explicit, named checkpoint.
- Resume is replay, not state rehydration.
- `Shell` and `Tools` stay available; the API adds orchestration, it does not replace the
  primitives.
- The harness may await a session, because the harness is the orchestrator. An agent inside its
  own turn still may not.
- The `IWorkflowGraphRunner` seam stays; only its implementation changes.
- **A fan-out chooses what a failure does.** `Parallel` fails the run; `ParallelSettled`
  captures the failure as that item's outcome. The script decides, as it would in JavaScript.
- **Two orchestration shapes are supported: sequential and concurrent.** Sequential is plain
  sequencing of `Workflow.Agent` calls; concurrent is `Workflow.Parallel`. Handoff, group chat
  and magentic are deliberately out of scope: each is control flow a script writes in ten to
  fifteen lines, and shipping them as library functions would hide the flow and multiply the
  variants. They are not vocabulary to learn.
- Database-backed definitions are **retired, not migrated.** The only definitions that exist are
  four smoke tests (`smoke-live`, ids 3-6, runs 4-7), and they are deleted. A script is a file; a
  stored definition is the shape being removed.
- **A script declares its name and description in a leading comment block**, which is the least
  magical of the options and needs no parser.
- **A workflow may not call another workflow.** Composition is the indirection that makes a
  document unreadable, and a script that needs another script's work runs it as a step.

### Decisions increment 1 settled

- **The script-facing API is synchronous.** `Workflow.Step` blocks and returns its value; the
  harness awaits what the script asked for. A script author writes top-to-bottom code rather than
  async plumbing, and the `Func<Task<T>>` overload the plan names exists so an awaiting body can
  be written without a `.Result` inside it. The engine still schedules the submission off the
  caller's synchronization context, so blocking there cannot deadlock a pump.
- **A replayed value crosses the seam wrapped.** A live value is the object the body produced; a
  recorded value is JSON, because the serializer must never be handed a script-declared type. Both
  would otherwise arrive as `object?`, and a caller could not tell a recorded string from a live
  one - so a replay answers with `RecordedValue` and the surface deserializes it into the type the
  script asked for. A value that cannot be read back as that type is a named failure, never a
  silent default.
- **The journal is a table, not a column.** `workflow_steps` (schema V52) holds one row per
  settled call keyed by `(run_id, step_id)`, so concurrent fan-out items write their own rows
  instead of contending on one run row, and a process kill loses at most the call in flight.
- **A fan-out's per-item outcomes ride its journal row.** The row's value is the item list, so a
  resume re-runs only the items with no recorded outcome. This is what makes the plan's promise
  true rather than aspirational: the engine reads the journal, never an in-memory map, because a
  resume builds a new engine.
- **A journal write that fails does not fail the call.** The call already did its work; losing the
  record means a resume repeats it, which is surfaced on the run's facts rather than thrown over
  a step that succeeded.
- **`System.Threading.Tasks` is among the script imports.** The API's own fan-out signature names
  `Task`, so a script that could not name it could not call the API.

### Decisions increment 2 settled

- **The definition's stored text is the script.** Until workflow directories exist (section 6) a
  script has to live somewhere, and the definition row is the only place a run can name. So
  `WorkflowDefinition.Yaml` became `WorkflowDefinition.Script` and the column kept its name: the
  row holds C# source, and the schema is renamed when the row itself is retired, not before.
- **The capability provider speaks scripts in this increment, not in section 8's.** Increment A
  switches the runner, and a runner that compiles C# cannot execute a YAML document - so leaving
  the provider on `yaml` would have made every `workflow.start` fail at the moment of the switch.
  `create`, `edit-script` and `validate` therefore take `script`, and `show` and `run-status`
  render the journal. Sections 5, 6 and 7 stay where they were.
- **The pane degrades, and that is the plan's own accepted loss.** The graph view draws
  `WorkflowShape` from the document, and a C# script has no shape to declare. It therefore renders
  no nodes for a script until section 7 draws the journal. The pane still lists workflows, their
  runs and their statuses, and `workflow.show` and `run-status` still render every recorded step -
  so nothing is lost that a reader cannot get from the tools.
- **A run's fingerprint is recorded by the runner, not the caller.** The provider creates the run
  before a script has been read; the runner reads the script, fingerprints it and writes it onto
  the run as it marks it Running. It records what ran; it does not gate a resume, because a script
  edited since its run started is resumed by running the calls the journal never saw.
- **Nothing about a run's record makes it unresumable.** A run with no fingerprint is the old
  shape and resumes like any other, and a run that failed, that was cancelled, or that completed
  and whose script grew a further step resumes the same way: the journal answers the calls it
  records and the rest run. The only refusal left is a run something is already driving, because
  two drivers would execute one script twice.
- **Pause is a gate the replay engine consults before each call, not a cancelled token.** A
  cancelled token would abort the call in flight; the gate blocks the script at its next call
  boundary, which is the contract. `resume-run` releases the gate on a run this process is still
  driving and replays a run it is not.
- **The run's declared concurrency still bounds its in-flight sessions.** `WorkflowConcurrencyGate`
  survives the provider that used to own it: the replay engine acquires a slot around every
  `Workflow.Agent` launch, so a script's fan-out is bounded by the definition's limit exactly as a
  document's fan-out was.
- **`WorkflowRun.ExitValue` is the script's output as exec reports it** - every line it printed
  plus the value it returned. The engine answers one string, and splitting the printed lines from
  the return value would be a guess about a boundary the engine does not mark.
- **The declarative tool-node path goes with the runner.** `WorkflowMcpToolHandler`,
  `WorkflowSessionNodeExecutor`, `WorkflowGraphEventMapper`, `IWorkflowToolInvoker` and its adapter
  existed only to serve the deleted runner and its provider. A script reaches MCP through
  `Tools.Invoke("mcp", ...)`, which is the surface it already has.


### Decisions increment 3 settled

- **The shape type does not survive as the journal's rendering type.** `WorkflowShape`,
  `WorkflowNode`, `WorkflowValidationReport` and `WorkflowValidationError` had exactly one
  consumer left once the pane read journals: `DeclarativeWorkflowYamlValidator`. The graph view
  model now reads `WorkflowJournal` directly, so there is one rendering type instead of two and
  no adapter between them. `WorkflowNodeState` stays: it is the store's node-state read model and
  the store still writes it.
- **A workflow directory is a preference row, and the locator reads the list per call.** A
  captured list would make a settings change need a restart, which is the polling-free contract
  section 6 asks for. `ResolvedWorkflowDirectories` is a container singleton the locator reads
  through a delegate, so replacing the registration changes what the next scan sees.
- **The scan is a FileSystemWatcher plus a sweep, not a poll.** The sweep exists for what the
  kernel fails to report - a buffer overflow, an atomic-save rename - which is the same shape
  `SkillDirectoryWatcher` already uses, and it is named in the polling doctrine's allowlist for
  that reason.
- **A definition created from a path is a record of that file's runs.** `WorkflowDefinition`
  gained `ScriptPath` (schema V54, nullable, no backfill), and the runner reads the file at start
  and resume rather than replaying the stored copy. `workflow.create` and `workflow.start` both
  accept a path; `start` resolves or creates the definition, so a user can point at a script and
  run it without a separate create.
- **Exactly one of `path` or `script` is required on create.** Sending both is refused rather
  than silently preferring one: a caller that sent both meant something by one of them, and
  guessing which is how a definition ends up describing a file it does not run.
- **A host with no workspace trusts no path.** A path is allowed because it sits in the
  workspace or a directory the user approved; a host that knows neither refuses rather than
  assuming. That is `WorkflowScriptLocator.Refusal`.
- **The catalog keys 'never run' off the fingerprint, not the last run's status.** A fingerprint
  is the one thing a run always records about the script it executed, so it is the discriminator
  `ChangedSinceLastRun` already uses. Keying off status made a script whose run recorded a
  fingerprint but no status read as never run.
- **The later directory shadows the earlier one.** The scan walks global first and workspace
  last, so the entry that replaces is the one the user configured most locally. The first
  implementation kept the first winner, which meant a workspace script did not shadow a global
  one; the discovery test caught it.

### Decisions increment 4 settled

- **The checkpoint store is dead, and it goes with the package it implemented.**
  `SqliteWorkflowCheckpointStore` implemented `ICheckpointStore<JsonElement>` - the graph
  runtime's own port - and nothing in `src` ever constructed it; its only callers were five
  tests. Resume reads the journal (`workflow_steps`), so a checkpoint is a second answer to a
  question that already has one. The class, the `workflow_checkpoints` table, and
  `workflow_runs.checkpoint_id` are all removed together (schema **V55**), because each held
  the same fact in a different place.
- **`Microsoft.Agents.AI.Workflows` leaves `Storage.ACL` too, not only `Workflow.ACL`.** The
  checkpoint store was its only consumer there. `Workflow.ACL` loses all four of its package
  references: `WorkflowDocument` and the declarative validator were the only consumers of
  `Microsoft.Agents.AI.Workflows.Declarative`, `Microsoft.Agents.AI.Workflows`,
  `Microsoft.Agents.AI.Abstractions` and `YamlDotNet`, and Increment B deleted both.
- **The smoke-test rows are removed by a migration, not a one-off.** The constitution says the
  database is the only artifact, so a script that reached into the user's app database would be
  exactly the thing it forbids. V55 is conditional at every step - it runs against every
  historical shape - and matches the rows by name AND by `yaml LIKE 'kind: Workflow%'`, because
  a later definition legitimately named `smoke-live` would be a script and must survive.
- **The declarative tests were converted, not merely deleted.** Fourteen cases pinned the
  vocabulary (`kind: Workflow`, `beginDialog`, a node count, `yaml` as a parameter name) while
  asserting behaviour that still exists: validate saves nothing, a refused create leaves no row,
  an edit increments the version, a refused edit leaves the version alone. Deleting them would
  have removed real coverage with the vocabulary, so each was rewritten against a real script and
  the `Yaml` fixtures became `Source` constants. What was genuinely declarative - the four smoke
  definitions, the checkpoint store, the document shape - is gone.
- **The `exec` guide and two live skills still taught the deleted vocabulary, and that is
  Increment D's real subject.** `ExecGuide` (the model's own prompt surface) taught `yaml = "..."`,
  `kind: Workflow`, `beginDialog` and `[workflow] valid: 3 node(s)`; `EthangToolsMapping` and
  `experiment-driven-development` taught the same. A model reading any of them would write a
  document the provider refuses. All three now teach the script, and `ExecGuideTests` refuses
  `beginDialog` and `yaml` in the workflow section by name so the drift cannot return.
- **A production defect surfaced while converting the last declarative test.**
  `WorkflowServices` registered `ScriptWorkflowValidator` over the container's `IExecEngine`,
  whose globals are the exec tool's and carry no `Workflow` member - so `workflow.validate`
  refused every real workflow script with "The name 'Workflow' does not exist". The validator's
  own doc comment claimed the opposite. It now widens the engine with
  `WithGlobals(..., typeof(WorkflowScriptGlobals))`, the same call the runner already makes, and
  the handed-over-start test is the case that caught it.

### Decisions increment 4 settled (acceptance)

- **The acceptance scripts are shipped files, not test fixtures.** They live in
  `docs/design/workflow-scripts/` and the acceptance test copies them into a configured
  directory before starting them by path. A script written inline in the test would pass while
  the shipped one rotted, and the criterion is about a script a person and a model both edit.
- **The acceptance test fakes the sessions and keeps everything else real.** The subject is that
  the four shapes compose and the run reaches its end; spending four model turns to prove that
  would make the case slow and flaky without making it stronger. The real engine, the real
  validator, the real store, the real runner and the real capability provider are all in the
  path, so a script that stopped compiling or a provider that stopped accepting a path fails
  here.
- **The smoke script reads `Workspace`, not `Shell("git", "rev-parse", "--show-toplevel")`.**
  The first version asked git for the repository root and wrote there, which in a test is the
  product repository rather than the run's workspace. `Workspace` is a constant for the run, so
  reading it directly is not the determinism rule's subject - that rule is about values that
  change between two runs.
- **`WorkflowScriptAcceptanceTests` carries `Category=Process`.** It spawns git and compiles
  scripts, and `DoctrineTests.ProcessTier` rejects an untagged test that spawns as firmly as it
  rejects a tagged one that does not.

### Decisions increment 3 must settle first

- **Section 8 and section 6 come before section 7.** The pane reads through the capability provider
  and the catalog it lists is the provider's, so a pane that lists scripts needs the provider to
  accept a path and the directory scan to produce one. Order: 6 (directories) and 8 (provider)
  first, then 7 (surfaces), then Increment B at the close.
- **The pane draws the journal today, and section 7's remaining items are cosmetic on top of it.**
  `WorkflowsViewViewModel.ShapeOf(run)` builds the shape from `run.Journal.Steps` and
  `StatesOf(run)` supplies the states, so the graph already grows as a run advances. What is
  missing is the per-step duration, the value preview, and the 'waiting on session X' line.
## Open decisions

- **Whether `Workflow.Agent`'s report is text only, or may be structured.** Text is what a
  session produces; structured output would need the session to write a file and the step to
  read it. Dropping the routing patterns removed the only case that *forced* this — a routing
  decision had to be machine-readable. It stays open as a convenience, not a blocker.
