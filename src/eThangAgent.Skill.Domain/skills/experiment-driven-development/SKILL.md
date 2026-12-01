---
name: experiment-driven-development
description: Run a plan step as an experiment with an external verdict - the ledger carries what was learned, and a handoff puts the judgement in fresh eyes. Use when a plan exists whose steps each deserve their own session and a verdict the implementer cannot self-grade.
---

# Experiment-Driven Development

This carries the experiment and external-verdict legs of the scientific loop: each plan step is an
experiment, and a review is an external verdict the implementer cannot self-grade.

**Two roles do the non-implementation work, and they are not the same job.** `refine` makes the
PLAN executable and returns no verdict. `review` judges the IMPLEMENTATION and returns pass or fail.
A plan is made ready by one and judged as built by the other, so neither can stand in for the other.

Execute a plan by STARTING IT: the plan goes in the database, `plan.start` hands it to the
harness, and the harness launches one session per step. The plan, the ledger, and the outcomes live
in the database - the record is the work.

**Nothing watches a sibling.** A session works the one step it was launched for and then finishes.
It does not read another agent's status, wait for one, or start one - the harness launches the next
step when the record says this one settled. A session that stayed open to watch would be a second
orchestrator beside the harness, and it would hold a conversation open to do it.

**Why a fresh session beats a long conversation:** a session seeded for step 4 never inherits step
2's history, so it cannot be anchored by a wrong turn taken twenty messages ago, and it cannot
exhaust its window re-reading work that is already recorded.

**Core principle:** fresh session per step + external verdict + the record in the database = high
quality, fast iteration.

**Models:** every session inherits the configured default model. There is no model selection -
never choose, request, or mention models.

**Narration:** between tool calls, narrate at most one short line - the ledger and the tool
results carry the record.

**Rulings, not stalls.** Nothing waits on a human. Conflicts, ambiguities, plan defects, a cap you
would have asked to exceed - decide them. The spec is the binding authority, the plan is its
argument, and your judgment settles what neither answers. Record every decision in the ledger as
`Ruling: <what you decided> - <why> - <what it costs if wrong>`, and keep going. A wrong ruling
costs rework your human partner can see and undo; a session parked on a question costs their whole
day and buys nothing.

Four things stop you, and only these: an irreversible or destructive operation; a security-sensitive
action; a side effect outside this workspace that norms say you ask about first (a merge, a push to
a shared branch, a publish); and a plan so broken that every path forward is a guess. For those,
stop and ask.

## When to use this

```dot
digraph when_to_use {
    "Have a plan record?" [shape=diamond];
    "Is the plan started?" [shape=diamond];
    "Work your step, then finish" [shape=box];
    "Start it, then finish this turn" [shape=box];
    "grill first" [shape=box];

    "Have a plan record?" -> "Is the plan started?" [label="yes"];
    "Have a plan record?" -> "grill first" [label="no"];
    "Is the plan started?" -> "Work your step, then finish" [label="yes"];
    "Is the plan started?" -> "Start it, then finish this turn" [label="no"];
}
```

**Every step gets its own session, and the harness starts them.** There is no inline mode. A step
that shares a tight edit loop with its neighbour is still its own session: the record carries what
the earlier step learned, and a session that re-reads it costs less than a conversation that has to
hold every earlier step's history to stay correct.

## Setup

Work in an isolated workspace: use `using-git-worktrees` to create one or verify the existing one.
Never start implementation on a main/master branch without your human partner's explicit consent.

### The ledger is plan scope

Every step of a plan reads and writes the SAME key: `sci.<slug>/ledger`, where the slug is derived
from the plan's title by the harness. A refutation recorded at step 3 is step 7's to read.

**The privacy rule:** do not wander into another plan's work. Its ledger holds its conclusions -
how it built what it built - and those describe work you are not doing. What IS yours to read is
every REFUTATION in the workspace, because "approach X does not work because Y" is a fact about
the world rather than about one plan's work, and rediscovering it costs the next plan real budget.
They live in the workspace-visible `refutations/` namespace: search it with `state.find` before you
start, and never write to it by hand - a refuted verdict writes the shared record for you, in the
same call that records the verdict in your own ledger.

An empty ledger is normal - the first step of a plan starts with one. Check with
`state.get key="sci.<slug>/ledger"`. A ledger whose identity line names a different plan belongs to
another run: leave it alone.

Record with the `experiment` tool. Its actions are `record-hypothesis`, `record-prediction`,
`record-verdict`, `record-observation`, `record-conclusion`, `record-skip`, `list`, and `summary`.
Parameters are `slug`, `id`, `text`, `falsifiedBy`, `verdict`, and `evidence` - the tool rejects
unknown keys strictly.

The ledger is the recovery map: the commits it names exist in git even when a session's context no
longer remembers creating them. Append one line at a time with `state.append` (CAS by design: pass
`expectedVersion` when resuming after a conflict report; on VersionConflict re-get, reconcile,
retry - never blind-overwrite).

## Working a plan

Read the spec first. The plan's `goal` carries it, and the spec is the authority the plan argues
from; conflicts inside the plan resolve against it. A plan with no reachable spec gets a ledger note
saying so - rulings made without one are provisional.

Before starting, scan the plan once for conflicts, writing down what you checked as you check it:

- tasks that contradict each other or the plan's Global Constraints
- anything the plan explicitly mandates that the review rubric treats as a defect

The scan's output is a table in the ledger, not a verdict: one row for every pair of tasks sharing a
file or interface, one row per task for self-consistency (tests vs code, files created vs files
touched). Rule on each conflict - spec as binding authority - record the ruling beside its row, then
start. If the scan is clean, say so in the ledger and proceed. Review steps remain the net for
conflicts that emerge only from implementation.

### The harness runs the plan, and the record is the plan

`plan.index` lists the plans, `plan.show <id>` renders every step, its status, and the session
working it. `plan.start` begins execution: from that moment the harness launches one session per
step, in position order, and each session works exactly the step it was launched for.

**You are one of those sessions.** Your brief names the plan, the step, and what the step requires.
Mark that step `InProgress` with `plan.update-step` when you start, do the work, then mark it `Done`
or `Skipped`. That completion is what the harness reads to launch the next step - you do not start
it, and you do not wait for it.

**When your step settles, your session is done.** Do not read another agent's status, poll for a
sibling, or stay open to watch the plan advance. The record carries the progress; a session that
stayed open to watch it would be a second orchestrator beside the harness.

**A step whose work is deliberately not being done is `Skipped`.** It is the truthful exit and it
counts as settled, so the plan can still complete. Without it the cheapest way past a gate would be
to mark unfinished work `Done`, which is the false record the gate exists to prevent.

**Completing a step is a completion claim**, so a `Done` also requires a fresh verification: your
shell ledger must hold a command that exited 0 after the newest workspace change. A stale, failed,
or never-run verification fails with `CompletionGateNotFresh`.

## Launching an agent of your own

`agent.launch` starts a sibling agent in your workspace, seeded with the prompt you write. The
harness uses it to run a plan's steps; you use it when your own step needs a second pair of eyes on
something specific - a review of work you just finished, an investigation you cannot do inside your
step.

```text
Tools.Invoke("agent.launch", new { timeoutSeconds = 30,
    prompt = "Judge the change in src/Foo.cs against the spec at state key specs/foo. Record a verdict.",
    label = "review Foo" })
→ id=<guid> status=running
```

**The prompt carries the whole assignment.** A launched agent inherits nothing from you - no
transcript, no memory of your step - so name the files, the spec, and what a good answer looks like.

**A REVIEW STEP ALWAYS LAUNCHES A NEW AGENT.** A reviewer that fixes what it reviews has replaced
the independent verdict with its own. Launch it, and do not judge your own work.

**A launch returns at once and nothing joins on it.** `agent.status` projects the agent's state and
`agent.result` returns its report once it settles - your own later acts, never a wait. Nothing here
is a supervisor: you are not made responsible for an agent by having started it, and you do not
watch it.

**What a launch costs:** each launch is a session and its own host process, so start the ones you
need and no more. Nothing gates that - no cap, no queue, and no parked state for this action -
which is why the count is yours to keep.

## The RED transcript is the TDD evidence

Watched-RED is unverifiable downstream: a session that says it wrote the test first is making a
claim, and a claim is not evidence. Every implementer's report must carry the RED transcript - the
exact test command it ran and the verbatim failing output, captured when it watched the test fail,
before it implemented anything.

**A missing or summarized-only RED transcript goes back.** Review does not start on an unaudited TDD
claim. **Audit the RED transcript**: does the exact test command match the code, and does the
verbatim output fail for the stated reason?

If no test changed in a round, the report says why RED does not apply. Silence is not an exemption.
The `test-driven-development` skill carries the checklist the implementer follows to capture it.

## What a step's session owes the record

```text
STATUS:  DONE | DONE_WITH_CONCERNS | NEEDS_CONTEXT | BLOCKED
COMMITS: <list>
TESTS:   <one line>
RED:     <exact command + verbatim failing output, or "n/a - no test changed">
VERDICT: <prediction id, confirmed|refuted|inconclusive, or "skip <id> — <reason>">
CONCERNS:<none, or one line each>
```

The full report - what it did, files touched, test commands with output summaries, self-review notes
- goes to a `state.set` key the prompt names, or into the ledger as an observation. The short
contract above is what the reviewer reads first.

**A review audits three things, with separate verdicts:**

1. **SPEC COMPLIANCE** - every requirement in the step's detail is present; nothing extra.
2. **TASK QUALITY** - correctness, test honesty (do the tests assert the behaviour?), and fit with
   surrounding code.
3. **LEDGER AUDIT** - the prediction and verdict are in the plan's ledger (`experiment` with
   `list`). The prediction names a real falsifying command, the verdict's evidence shows that
   command's actual output, and the verdict word matches what the output shows. Read the listing
   header's open-prediction count and confirm it is zero before approving. A report claiming
   success with no verdict in the ledger is NEEDS_CONTEXT, not a pass - and so is a claimed skip
   with no skip row.

## When the plan stops

A plan stops in three ways, and only one of them is success.

| State | What it means | What you do |
| --- | --- | --- |
| `Completed` | Every step is `Done` or `Skipped`. | Read the ledger's conclusions, then use `finishing-a-development-branch`. |
| `Abandoned` | Someone dropped it deliberately. | Nothing - the record says what happened. |
| `Active` with no work moving | A step is stuck on something no session can settle. | Read the step, record why, and rule on it or ask. |

**A retry RESUMES the same session**, re-entered with a note naming what the failed attempt recorded
- not with an idleness nudge, which would tell the session something untrue about why it restarted.

## What a plan step's detail must carry

A step's detail is the only place your intent survives, because the session that takes it has the
record and nothing else. Write it for a stranger:

- **Examples** - a concrete input and its expected result, one per interesting case, including the
  awkward ones: empty, boundary, failure.
- **Behaviors** - named, ordered statements of what the system must do.
- **Acceptance criteria** - what a check would observe when the behavior is true.
- **Architecture** - exact file paths, and the names and shapes of anything one step hands to
  another.
- **Exact values** - version floors, dependency limits, naming and copy rules, verbatim.
- **Traps you already ruled out**, so the step does not spend its budget rediscovering them.

Anything not in the record does not reach the session. A detail that says "see the earlier
discussion" reaches a session that has no such discussion.

That is why the detail is dense, and density is not a procedure. What the detail does not carry is
the method: the test list, the test code, and the implementation belong to the session that can read
the code and run the tests, and no step detail reaches for them.

## Common rationalizations

| Excuse | Reality |
| --- | --- |
| "I'll judge my own work, it's faster" | A reviewer that fixes what it reviews has replaced the verdict with its own. Launch the review. |
| "I'll stay open to watch the next step start" | Nothing to watch. The harness launches it from the record, and a session left open is a second orchestrator beside it. |
| "I'll write a detailed handoff so the next session knows what happened" | The brief names the plan and the step; the record carries the rest. A summary of a summary drifts. |
| "Close enough on spec compliance" | A reviewer's spec gap is not done. Fix it, or record the ruling and its cost. |
| "refine and review are both 'a second look'" | They are different jobs on different artifacts. Refine edits the plan before implementation; review judges implementation and can send it back. A refiner cannot fail work and a reviewer cannot rewrite the plan. |
| "This finding is obviously wrong, I'll drop it" | Rule on it and record the ruling. Silent discards are forbidden. |
| "Ledger bookkeeping is overhead" | The ledger is what survives a session's context. Sessions without one re-derive work the record already holds. |
| "I'll pick a stronger model for the stuck step" | Model selection does not exist here. Escalation is fresh eyes, never a model tier. |

## Related skills

- `writing-plans` - how the plan is written, and what its step details must carry.
- `reviewing-plans` - the rubric a PLAN review applies, before any work starts.
- `requesting-code-review` - the review a single session requests of its own change.
- `finishing-a-development-branch` - merging once the plan has completed.
