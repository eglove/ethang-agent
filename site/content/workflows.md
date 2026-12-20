---
title: Workflows
summary: A workflow is a C# script whose every harness call is a named checkpoint.
group: Guide
order: "05"
---

A workflow is an executable sequence of steps and sessions, kept as a C# script in a workflow directory. It is compiled before it is saved, so a script that does not compile is refused and no row is created.

A script is not a document a runtime interprets: it is program text the harness compiles and executes with the workspace's normal rights. It sees everything an exec program sees - `Workspace`, `Tools`, `Shell`, `Output`, `State` - plus one object: `Workflow`.

## The API

Every call takes an explicit `id`. The id is the call's identity in the run's journal, so an id used twice is refused: an id names one call.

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

`Step`, `Agent`, `Parallel` and `ParallelSettled` are the four checkpoints. `Value`, `Log` and `Fail` are not: `Value` reads a record that already exists, `Log` is a progress line with nothing to replay, and `Fail` never returns.

## Step or Agent

| | What it is for |
| --- | --- |
| `Workflow.Step` | Deterministic work: a shell command, a file read, a computation, a `Tools` call. Same input, same output. |
| `Workflow.Agent` | Judgment: anything you would otherwise have to think about. It launches a harness session with a prompt and waits for its report. |

An agent call is the expensive one: it spends a session's whole turn, so give it work worth a turn and hand it the context it needs in the prompt.

## The determinism rule

A resume replays the script from the top and answers each recorded call from the journal, so re-running must produce the same calls in the same order. Read the clock, a random number, a file or an environment variable only inside a `Step`, where the value is recorded once and replayed thereafter.

```csharp
// WRONG: the branch may differ on resume, so the calls after it differ too.
if (DateTimeOffset.UtcNow.Hour < 12) { Workflow.Step("morning", () => 1); }

// RIGHT: the decision is recorded once, so a resume takes the same branch.
var morning = Workflow.Step("is-morning", () => DateTimeOffset.UtcNow.Hour < 12);
if (morning) { Workflow.Step("morning", () => 1); }
```

## Sequential: design, implement, review

Plain sequencing of `Workflow.Agent` calls, with a step to gather the input. The value a step returns is a plain variable the next call can interpolate into its prompt.

```csharp
var fetched = Workflow.Step("fetch", () => Shell("git", "diff", "--stat").Stdout);
var design = Workflow.Agent("design", "Here is the change:\n" + fetched + "\nWrite the design.");
var code = Workflow.Agent("implement", "Implement this design:\n" + design);
var review = Workflow.Agent("review", "Review this work:\n" + code);
return review;
```

## Concurrent: fan out, then gather

`Workflow.Parallel` runs one session per item of a computed list, in input order, with a concurrency ceiling. A gather session then reads every report at once.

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

`Parallel` fails the run on the first item that fails; `ParallelSettled` captures each item's failure as that item's outcome and completes, so you get one outcome per input and can report which ones failed. Both guarantee results in input order regardless of completion order, and both honour `maxConcurrency`.

:::Callout{tone="note"}
Handoff, group chat and magentic are not vocabulary to learn: each is control flow a script writes in ten to fifteen lines. If you need one, write it.
:::

## A complete worked example

Forty lines that read top to bottom: a step that reads the job description, a step that lists the resumes, a settled fan-out that scores them in batches (a failed batch is reported, not fatal), a step that filters the outcomes, a shortlist session, and a final step that lands the file. Every workflow script starts with the header comment block - the catalog and the model read it, and the `Goal:` line is its description.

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

## Running and resuming

Starting a run creates it and hands it to the harness. The start returns: your session stays open and each node's session is a sibling beside you. Any run that nothing is driving can be resumed - failed, paused, left running by a closed app, or finished and then extended - and a script edited since its run started resumes too, because a call the journal never saw simply runs.

A step that succeeded does not run again on a resume. A step that failed does: repair the cause, then resume, and the script re-executes from the top with every successful step answered from the journal. That is the repair-then-resume contract, and it is why a step's body must be safe to run twice.

:::Callout{tone="warning"}
Nothing resumes by itself. Opening a workspace starts and continues no run, so a run a closed app left behind waits for a resume.
:::

## Reviewing a workflow

A workflow can be reviewed before implementation: requirement coverage, testability, blast radius and step design are scored, and the verdict comes back with cited findings. Reviewing is a separate session's job, so the implementer does not grade its own work.
