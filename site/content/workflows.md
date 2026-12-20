---
title: Workflows
summary: A workflow is a C# script whose every harness call is a named checkpoint.
group: Guide
order: "05"
---

A workflow is an executable sequence of steps and sessions, kept as a C# script in a workflow directory. It is compiled before it is saved, so a script that does not compile is refused and no row is created.

## Steps and sessions

A script sees everything an exec program sees plus one member: `Workflow`. Every `Workflow.Step`, `Workflow.Agent` and `Workflow.Parallel` call is a named checkpoint, and a run's record is its journal - the ordered list of calls it settled.

`Workflow.Agent` launches a session for that node. The session works its own call and finishes; the run record is what both sides read.

## The determinism rule

A resume replays the script from the top and answers each recorded call from the journal, so re-running must produce the same calls in the same order. Read the clock, a random number, a file or an environment variable only inside a `Step`, where the value is recorded once and replayed thereafter.

## Running and resuming

Starting a run creates it and hands it to the harness. The start returns: your session stays open and each node's session is a sibling beside you. Any run that nothing is driving can be resumed - failed, paused, left running by a closed app, or finished and then extended - and a script edited since its run started resumes too, because a call the journal never saw simply runs.

:::Callout{tone="warning"}
Nothing resumes by itself. Opening a workspace starts and continues no run, so a run a closed app left behind waits for a resume.
:::

## Reviewing a workflow

A workflow can be reviewed before implementation: requirement coverage, testability, blast radius and step design are scored, and the verdict comes back with cited findings. Reviewing is a separate session's job, so the implementer does not grade its own work.
