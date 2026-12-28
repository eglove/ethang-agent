---
title: Workflows
summary: Checkpoint C# steps and agent sessions so repeated work can be inspected and resumed.
group: Guide
order: "05"
---

A workflow is a C# script for a repeatable job. It can run commands, read files, call tools, and launch agent sessions. The harness records each checkpoint in a run journal, so you can inspect the run and resume it after a failure.

Scripts execute with the workspace's normal rights. Add workflow directories in **App Settings** or **Workspace settings**; `workflow.scripts` lists what those directories contain. A workspace can keep its own scripts in `.ethang/workflows` and register that directory in its workspace settings, so the scripts are versioned with the project.

## A small workflow

```csharp
// Draft release notes
//
// Goal: draft release notes from the current working-tree diff.

var diff = Workflow.Step("read-diff", () => Shell("git", "diff", "--stat").Stdout);
if (string.IsNullOrWhiteSpace(diff))
{
    Workflow.Fail("the working tree has no diff to summarize.");
}

return Workflow.Agent("draft-notes",
    "Draft concise release notes from this diff:\n" + diff);
```

The leading comment block gives the catalog a name and description. Without a header, the catalog falls back to the file name.

`workflow.validate` compiles a script without saving it. `workflow.create` refuses to save a script that does not compile. You can start a saved workflow from the **Workflows** view or with `workflow.start`.

## Checkpoint API

| Call | Purpose |
| --- | --- |
| `Workflow.Step(id, body)` | Run a command, file operation, computation, or tool call and record its result |
| `Workflow.Step(id, ct => body)` | The same checkpoint with the run's cancellation token handed to the body, for a body that waits |
| `Workflow.Agent(id, prompt)` | Launch a session and record its final report |
| `Workflow.Parallel(id, items, body, maxConcurrency)` | Run a body concurrently; any item failure fails the run after in-flight items settle |
| `Workflow.ParallelSettled(...)` | Run a body concurrently and return a success or error outcome for every item |
| `Workflow.Value<T>(id)` | Read an earlier checkpoint's recorded value |
| `Workflow.Log(message)` | Add a progress line to the run record |
| `Workflow.Fail(reason)` | Stop the run with a named failure |

`Step`, `Agent`, `Parallel`, and `ParallelSettled` are checkpoints. Their ids must be unique within the script. `Value`, `Log`, and `Fail` do not create checkpoints.

Use a `Step` for work the script can do directly. Use an `Agent` when the work needs model judgment, and include the context that session needs in its prompt.

## Wait inside a step

A wait belongs in a `Step`, not in a session that polls. The token overloads hand the body the run's cancellation token, which fires when the run is cancelled, so a wait ends with the run:

```csharp
var settled = Workflow.Step("watch", async ct =>
{
    while (true)
    {
        var view = Shell("gh", "run", "view", runId, "--json", "status", "--template", "{{.status}}");
        if (view.Stdout.Trim() == "completed")
        {
            return true;
        }

        await Task.Delay(TimeSpan.FromSeconds(20), ct);
    }
});
```

Pause lands at the next call boundary and never mid-call, so a run waiting inside a step can be cancelled but not paused. Give the wait its own ceiling so a run that never settles fails with a reason.

## Keep replay deterministic

Resuming runs the script again from the top. Recorded checkpoints return their journal values instead of executing, so the script must make the same calls in the same order.

Read the clock, random values, files, and environment variables inside a `Step`. Branch on the recorded value, not on a fresh read outside it.

```csharp
// Wrong: a resume can take a different branch.
if (DateTimeOffset.UtcNow.Hour < 12)
{
    Workflow.Step("morning", () => 1);
}
```

```csharp
// Right: the branch decision is recorded.
var morning = Workflow.Step("is-morning", () => DateTimeOffset.UtcNow.Hour < 12);
if (morning)
{
    Workflow.Step("morning", () => 1);
}
```

## Run work concurrently

`Parallel` runs the supplied body, not necessarily an agent. Call `Workflow.Agent` inside that body when each item needs its own session:

```csharp
var findings = Workflow.Parallel<string, string>("triage", failures,
    (failure, index) => Task.FromResult(Workflow.Agent(
        "triage-" + index,
        "Find the cause of this test failure:\n" + failure)),
    maxConcurrency: 3);
```

Results stay in input order. `Parallel` propagates an item failure after the items already in flight settle. `ParallelSettled` returns one `WorkflowItemOutcome<T>` per item, allowing the script to inspect `IsSuccess`, `Value`, and `Error` and continue after individual failures.

## Inspect, pause, and resume

Starting a run returns control to your session. Agent calls in the workflow appear as sibling sessions, and the **Workflows** view shows the definition, runs, graph, and log.

![The Workflows view for the cut-release demo, showing six completed nodes for the selected run and the workflow script below the run log](/images/use-cases/release-workflow.png)

*A completed cut-release run rendered by the desktop's headless UI.*

On resume:

- Successful `Step` and `Agent` calls return their recorded values.
- Settled items in a parallel fan-out do not run again.
- Failed, interrupted, and previously unrecorded calls execute.
- Calls added by an edited script execute because the journal has no value for them.

Changing an existing checkpoint's body does not invalidate its recorded result. Give the replacement a new id or start a new run when it must execute.

A step can fail after making a change but before its success is recorded. Make side-effecting steps safe to repeat, or repair their effects before resuming.

`workflow.pause` pauses at the next step boundary. `workflow.cancel-run` cancels the run and its in-flight sessions. Nothing resumes automatically when you reopen a workspace; use `workflow.resume-run`.

## Complete examples and review

The repository includes a [release workflow](https://github.com/eThang-Org/ethang-agent/blob/master/demos/cut-release/workflows/cut-release.cs) and a [parallel test-triage workflow](https://github.com/eThang-Org/ethang-agent/blob/master/demos/flaky-triage/workflows/triage.cs). Their demo READMEs explain how to materialize and open them.

`workflow.review` records scores and findings for requirement coverage, testability, blast radius, and step design. Use a separate review session when the verdict should be independent of the implementer.
