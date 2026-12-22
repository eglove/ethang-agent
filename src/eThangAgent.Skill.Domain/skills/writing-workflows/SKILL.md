---
name: writing-workflows
description: Write a workflow as a C# script whose every harness call is a named checkpoint, kept as a file in a workflow directory. Use when requirements are settled and the work needs an executable sequence of steps and sessions.
---

# Writing Workflows

This is the prediction leg of the scientific loop: a step's acceptance criteria are the
predictions, and each criterion names the check that would falsify it. The workflow is the
experiment design.

Write comprehensive implementation workflows. Assume the session that takes a step has zero
context for our codebase and questionable taste: it knows the files to touch, the names and
shapes it hands on, the exact values, and what must be observably true — and nothing else about
our problem domain.

Assume it is a skilled developer, but knows almost nothing about our toolset.

**Announce at start:** "I'm using the writing-workflows skill to create the implementation workflow."

**Context:** If working in an isolated worktree, it should have been created via the
`using-git-worktrees` skill at execution time.

## A workflow is a script

A workflow is C#, executed by the harness's own exec engine. It sees everything an `exec`
program sees — `Workspace`, `Tools`, `Shell`, `Output`, `State`, `PathResolver` — plus one
object: `Workflow`.

**A workflow is a file.** Put the script in the workspace or in a workflow directory the user
configured, and start it with `workflow.start` and its `path` — that creates the definition on
the first start and reuses it thereafter, so editing the file is editing the workflow. A path
outside the workspace and outside every configured directory is refused by name.

**Or save inline** with `workflow.create` — `name` and the whole `script` (announce the workflow
id). A definition created from text is its own copy and has no file.

Call `workflow.validate` while the script is still being written: it compiles the script, saves
nothing, and returns the same report a create would, naming line and column for every fault.
`workflow.scripts` lists what the configured directories hold, with each script's origin and
what its last run did.

**Running a workflow runs its code.** A script is not a document a runtime interprets; it is
program text the harness compiles and executes with the workspace's normal rights. Write one you
would be willing to run yourself.

## The API

Every call takes an explicit `id`. The id is the call's identity in the run's journal, so an id
used twice is refused: an id names one call.

```csharp
// Runs a body, records its value, and answers the recorded value on a replay.
var report = Workflow.Step("fetch", () => Shell("git", "log", "-1", "--format=%s").Stdout);

// The same checkpoint, for a body that awaits.
var page = Workflow.Step("read", async () => await File.ReadAllTextAsync(path));

// Launches a harness session and answers its report once it settles.
var review = Workflow.Agent("review", "Review the diff and say what is wrong with it.");

// Concurrent iteration, results in INPUT order, failing the run on the first item that fails.
var scores = Workflow.Parallel<int, string>("score", [1, 2, 3],
    (item, index) => Task.FromResult(Score(item)), maxConcurrency: 2);

// Concurrent iteration where an item's failure is that item's outcome, not the run's.
var outcomes = Workflow.ParallelSettled<string, string>("write", paths,
    (path, index) => Task.FromResult(Write(path)), maxConcurrency: 4);

// Reads a value an earlier step recorded, for use in a later step's body.
var earlier = Workflow.Value<string>("fetch");

// A progress line that reaches the run's record and the UI.
Workflow.Log("fetched " + report.Length + " characters");

// Fails the run with a named reason.
Workflow.Fail("the diff is empty; there is nothing to review");
```

`Step`, `Agent`, `Parallel` and `ParallelSettled` are the four checkpoints. `Value`, `Log` and
`Fail` are not: `Value` reads a record that already exists, `Log` is a progress line with nothing
to replay, and `Fail` never returns.

## The one rule you must understand: do not read the world outside a `Step`

A workflow's progress is remembered by **re-running the script from the top and skipping the
calls already recorded**. That only works if re-running produces the same calls in the same
order.

So anything that can change between two runs — the clock, a random number, a file on disk, an
environment variable, a shell command's output — must be read **inside** a `Step`, where its
result is recorded once and replayed thereafter. A script that reads the clock directly gets a
different value on resume, and its calls no longer line up with what was recorded.

```csharp
// WRONG: the branch may differ on resume, so the calls after it differ too.
if (DateTimeOffset.UtcNow.Hour < 12) { Workflow.Step("morning", () => 1); }

// RIGHT: the decision is recorded once, so a resume takes the same branch.
var morning = Workflow.Step("is-morning", () => DateTimeOffset.UtcNow.Hour < 12);
if (morning) { Workflow.Step("morning", () => 1); }
```

This cannot be enforced mechanically. It is the one rule a script author has to understand
rather than obey.

## `Step` or `Agent`

| | What it is for |
| --- | --- |
| `Workflow.Step` | Deterministic work: a shell command, a file read, a computation, a `Tools` call. Same input, same output. |
| `Workflow.Agent` | Judgment: anything you would otherwise have to think about. It launches a harness session with a prompt and waits for its report. An optional fourth argument names the model choice that serves the session: a model id, or a `ModelChoice` with the ordered model list, routing variant, retention tier, effort, and sampling knobs. Omit it to inherit the workspace's stored choice in full. |

A step's body may call `Shell` and `Tools` — that is usually what it contains. An agent call is
the expensive one: it spends a session's whole turn, so give it work worth a turn and hand it the
context it needs in the prompt.

## `Parallel` or `ParallelSettled`

They differ only in what a failure does, and the script picks per fan-out:

- **`Parallel`** fails the run on the first item that fails, after the in-flight items settle.
  Use it when a failed item makes the rest pointless.
- **`ParallelSettled`** captures each item's failure as that item's outcome and completes. Every
  item runs to completion or failure, and you get one outcome per input, in input order. Use it
  when you intend to report which items failed rather than abandon the batch.

Both guarantee results in **input order** regardless of completion order, and both honour
`maxConcurrency`. The workflow's own declared limit also bounds how many sessions may be in
flight at once.

## When a step re-runs

A step that succeeded does not run again on a resume. A step that **failed** does: repair the
cause, then resume, and the script re-executes from the top with every successful step answered
from the journal. That is the repair-then-resume contract, and it is why a step's body must be
safe to run twice — leave the workspace in a state a fresh attempt can build on.

## A step is a slice of context

A step exists to bound what one session must hold: the files it touches, the names it hands on,
the behavior it must produce, and the traps already ruled out. It is not a set of orders. The
red-green-refactor cycle, the test list, and the design decisions belong to the session doing the
work — it can read the code, run the tests, and revise; you cannot.

So a step states what must be observably true and hands over the context that makes it
achievable. Everything else is the session's to decide.

## What a step's prompt carries

- **Examples** — a concrete input and its expected result, one per interesting case, including
  the awkward ones: empty, boundary, failure.
- **Behaviors** — named, ordered statements of what the system must do.
- **Acceptance criteria** — what a check would observe when the behavior is true. A criterion
  that quantifies over inputs ("for every input, ...") is a property - the `property-based-testing`
  skill carries it.
- **Architecture** — exact file paths, and the names and shapes of anything one step hands to
  another.
- **Exact values** — version floors, dependency limits, naming and copy rules, verbatim.
- **Traps you already ruled out**, so the session does not spend its budget rediscovering them.

## What a step's prompt forbids

- **Test code and implementation code in any form**, including a complete snippet offered as an
  illustration. A snippet is not a hint: it is a design decision taken out of the hands of the
  session that can run the tests and see the code.
- **Vague acceptance criteria.** "Works correctly" is not a criterion; "`dotnet test --filter
  Foo` exits 0" is.

## The script header

**Every workflow script starts with this comment block**, which is what the catalog and the model
read. The first comment line is the script's name and the `Goal:` line is its description, so a
script with no header is listed under its file name and one with a header is listed under the
name it declares. A script that does not compile is still listed, carrying its first error.

```csharp
// [Feature Name] Implementation Workflow
//
// Goal: [One sentence describing what this builds]
// Architecture: [2-3 sentences about approach]
// Tech Stack: [Key technologies/libraries]
// Spec: [state key of the spec this workflow implements — the workflow argues from the spec,
//        so the spec travels with it]
//
// Global Constraints: [the spec's project-wide requirements — version floors, dependency
//        limits, naming and copy rules, platform requirements — one line each, with exact
//        values copied verbatim from the spec. Every step implicitly includes them.]
```

## Step right-sizing

A step is the smallest unit that carries its own test cycle and is worth a fresh reviewer's gate.
When drawing step boundaries: fold setup, configuration, scaffolding, and documentation steps
into the step whose deliverable needs them; split only where a reviewer could meaningfully reject
one step while approving its neighbor. Each step ends with an independently testable deliverable.

## Two shapes, and only two

**Sequential** is plain sequencing of `Workflow.Agent` calls:

```csharp
var fetched = Workflow.Step("fetch", () => Shell("git", "diff", "--stat").Stdout);
var design = Workflow.Agent("design", "Here is the change:\n" + fetched + "\nWrite the design.");
var code = Workflow.Agent("implement", "Implement this design:\n" + design);
var review = Workflow.Agent("review", "Review this work:\n" + code);
return review;
```

**Concurrent** is `Workflow.Parallel` over a computed list, with a gather after it:

```csharp
var paths = Workflow.Step("list", () => Directory.GetFiles(Workspace, "*.cs", SearchOption.AllDirectories));
var chunks = Workflow.Step("chunk", () => paths.Chunk(8).Select(c => c.ToList()).ToList());
var reports = Workflow.Parallel<List<string>, string>("write", chunks,
    (chunk, index) => Task.FromResult(
        Workflow.Agent("write-" + index, "Implement these files: " + string.Join(", ", chunk))),
    maxConcurrency: 3);
var summary = Workflow.Agent("gather", "Summarize these reports:\n" + string.Join("\n---\n", reports));
return summary;
```

**Handoff, group chat and magentic are out of scope.** Each is control flow a script writes in
ten to fifteen lines, and shipping them as library functions would hide the flow and multiply the
variants. They are not vocabulary to learn. If you need one, write it.

## A workflow may not call another workflow

Composition is the indirection that makes a program unreadable. A script that needs another
script's work runs it as a step — `Shell` the file, or `Workflow.Step` the work itself.

## Repairing a failed run, then resuming

A failed run's journal tells you which step stopped it and why — `workflow.run-status` renders
every recorded step with its detail. To repair it:

1. Read the failing step's detail. It carries the exception's own message.
2. Fix the cause: the code, the input, the environment, or the script itself.
3. `workflow.resume-run` with the run id. The script re-executes from the top, every step already
   recorded answers from the journal, and the failing step runs for real.

ANY run resumes that nothing is driving — failed, paused, left Running by a closed app, or
finished and then extended with a further step. A script edited since its run started resumes
too: a call the journal never saw runs, and a call it recorded as succeeded replays.

NOTHING RESUMES BY ITSELF. Opening the workspace performs no run and continues none: a run a
closed app left behind waits for `workflow.resume-run`, and a failed run waits for its repair.

## Checking where a run stands

- `workflow.show` with the workflow id: the script verbatim, the runs, and each run's journal.
- `workflow.run-status` with the run id: one run's steps in order, with their kinds, statuses and
  details, plus the script's exit value.
- `workflow.index`: every workflow with the status of its newest run.

## A complete worked example

```csharp
// Job-resume batch
//
// Goal: score every resume against the job description and write the shortlist.
// Architecture: fetch and chunk as steps, scoring and writing as sessions, one review session,
//               and a final land step that writes the shortlist.
// Tech Stack: C#, the harness's own exec engine.
// Spec: state key 'job-resume-batch/spec'.
//
// Global Constraints: every file written under resumes/; no network access; the shortlist is
//        markdown with one bullet per candidate, ranked by score.

var job = Workflow.Step("read-job", () => File.ReadAllText(Path.Combine(Workspace, "job.md")));
var resumes = Workflow.Step("list-resumes", () =>
    Directory.GetFiles(Path.Combine(Workspace, "resumes"), "*.md"));
if (resumes.Length == 0)
{
    Workflow.Fail("no resumes under resumes/; there is nothing to score.");
}

var batches = Workflow.Step("chunk", () => resumes.Chunk(5).Select(b => b.ToList()).ToList());

// A batch that fails is reported, not fatal: the other batches are still worth scoring.
var scored = Workflow.ParallelSettled<List<string>, string>("score", batches,
    (batch, index) => Task.FromResult(Workflow.Agent(
        "score-" + index,
        "Score each of these resumes against this job description.\n\n"
        + "JOB:\n" + job + "\n\nRESUMES:\n" + string.Join("\n---\n", batch))),
    maxConcurrency: 2);

var good = Workflow.Step("keep", () => scored
    .Where(outcome => outcome.IsSuccess)
    .Select(outcome => outcome.Value)
    .ToList());
if (good.Count == 0)
{
    Workflow.Fail("every scoring batch failed; see the run's journal for each item's error.");
}

var shortlist = Workflow.Agent("shortlist",
    "Write the shortlist from these scores.\n\n" + string.Join("\n---\n", good));

Workflow.Step("land", () =>
{
    string path = Path.Combine(Workspace, "resumes", "shortlist.md");
    File.WriteAllText(path, shortlist);
    return path;
});

return shortlist;
```

That is roughly forty lines and reads top to bottom. A pipeline of this shape is the target: if
yours is much longer, some of it probably belongs in a session rather than in the script.
