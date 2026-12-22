---
name: experiment-driven-development
description: Run a workflow node as an experiment with an external verdict - the ledger carries what was learned, and a handoff puts the judgement in fresh eyes. Use when a workflow exists whose nodes each deserve their own session and a verdict the implementer cannot self-grade.
---

# Experiment-Driven Development

This carries the experiment and external-verdict legs of the scientific loop: each workflow node
is an experiment, and a review is an external verdict the implementer cannot self-grade.

**Two roles do the non-implementation work, and they are not the same job.** `refine` makes the
WORKFLOW executable and returns no verdict. `review` judges the IMPLEMENTATION and returns pass or
fail. A workflow is made ready by one and judged as built by the other, so neither can stand in for
the other.

Execute a workflow by STARTING IT: the C# script is a file in a workflow directory, `workflow.start`
hands it to the harness, and the harness launches one session per `Workflow.Agent` call. The run's
journal, the ledger, and the outcomes live in the database - the record is the work.

**Nothing watches a sibling.** A session works the one step it was launched for and then finishes.
It does not read another agent's status, wait for one, or start one - the harness launches the next
step when the record says this one settled. A session that stayed open to watch would be a second
orchestrator beside the harness, and it would hold a conversation open to do it.

**Why a fresh session beats a long conversation:** a session seeded for node 4 never inherits node
2's history, so it cannot be anchored by a wrong turn taken twenty messages ago, and it cannot
exhaust its window re-reading work that is already recorded.

**Core principle:** fresh session per node + external verdict + the record in the database = high
quality, fast iteration.

**Models:** every session inherits the configured default model. There is no model selection -
never choose, request, or mention models.

**Narration:** between tool calls, narrate at most one short line - the ledger and the tool
results carry the record.

**Rulings, not stalls.** Nothing waits on a human. Conflicts, ambiguities, document defects, a cap
you would have asked to exceed - decide them. The spec is the binding authority, the workflow is its
argument, and your judgment settles what neither answers. Record every decision in the ledger as
`Ruling: <what you decided> - <why> - <what it costs if wrong>`, and keep going. A wrong ruling
costs rework your human partner can see and undo; a session parked on a question costs their whole
day and buys nothing.

Four things stop you, and only these: an irreversible or destructive operation; a security-sensitive
action; a side effect outside this workspace that norms say you ask about first (a merge, a push to
a shared branch, a publish); and a workflow so broken that every path forward is a guess. For those,
stop and ask.

## When to use this

```dot
digraph when_to_use {
    "Have a workflow record?" [shape=diamond];
    "Is the workflow started?" [shape=diamond];
    "Work your node, then finish" [shape=box];
    "Start it, then finish this turn" [shape=box];
    "plan first" [shape=box];

    "Have a workflow record?" -> "Is the workflow started?" [label="yes"];
    "Have a workflow record?" -> "plan first" [label="no"];
    "Is the workflow started?" -> "Work your node, then finish" [label="yes"];
    "Is the workflow started?" -> "Start it, then finish this turn" [label="no"];
}
```

**Every node gets its own session, and the harness starts them.** There is no inline mode. A node
that shares a tight edit loop with its neighbour is still its own session: the record carries what
the earlier node learned, and a session that re-reads it costs less than a conversation that has to
hold every earlier node's history to stay correct.

## Setup

Work in an isolated workspace: use `using-git-worktrees` to create one or verify the existing one.
Never start implementation on a main/master branch without your human partner's explicit consent.

### The ledger is workflow scope

Every node of a workflow reads and writes the SAME key: `sci.<slug>/ledger`, where the slug is
derived from the workflow's title by the harness. A refutation recorded at node 3 is node 7's to
read.

**The privacy rule:** do not wander into another workflow's work. Its ledger holds its conclusions -
how it built what it built - and those describe work you are not doing. What IS yours to read is
every REFUTATION in the workspace, because "approach X does not work because Y" is a fact about
the world rather than about one workflow's work, and rediscovering it costs the next workflow real
budget. They live in the workspace-visible `refutations/` namespace: search it with `state.find`
before you start, and never write to it by hand - a refuted verdict writes the shared record for
you, in the same call that records the verdict in your own ledger.

An empty ledger is normal - the first node of a workflow starts with one. Check with
`state.get key="sci.<slug>/ledger"`. A ledger whose identity line names a different workflow belongs
to another run: leave it alone.

Record with the `experiment` tool. Its actions are `record-hypothesis`, `record-prediction`,
`record-verdict`, `record-observation`, `record-conclusion`, `record-skip`, `list`, and `summary`.
Parameters are `slug`, `id`, `text`, `falsifiedBy`, `verdict`, and `evidence` - the tool rejects
unknown keys strictly.

`falsifiedBy` is the exact command whose output would refute the prediction, and a confirmed or
refuted verdict requires that command to have been run in this session: the tool refuses a
verdict whose check it cannot find in the session's command ledger. Run the check, then record
the verdict - a verdict whose check never ran is FalsifyingCheckNotRun.

The ledger is the recovery map: the commits it names exist in git even when a session's context no
longer remembers creating them. Append one line at a time with `state.append` (CAS by design: pass
`expectedVersion` when resuming after a conflict report; on VersionConflict re-get, reconcile,
retry - never blind-overwrite).

## Working a workflow

Read the spec first. The document's header carries it, and the spec is the authority the workflow
argues from; conflicts inside the document resolve against it. A workflow with no reachable spec
gets a ledger note saying so - rulings made without one are provisional.

Before starting, scan the document once for conflicts, writing down what you checked as you check
it:

- nodes that contradict each other or the document's Global Constraints
- anything the document explicitly mandates that the review rubric treats as a defect

The scan's output is a table in the ledger, not a verdict: one row for every pair of nodes sharing a
file or interface, one row per node for self-consistency (tests vs code, files created vs files
touched). Rule on each conflict - spec as binding authority - record the ruling beside its row, then
start. If the scan is clean, say so in the ledger and proceed. Review nodes remain the net for
conflicts that emerge only from implementation.

### The harness runs the workflow, and the record is the workflow

`workflow.index` lists the workflows, `workflow.show <id>` renders every node, its runs, and each
run's node states. `workflow.start` begins execution: from that moment the harness launches one
session per session node, in position order, and each session works exactly the node it was launched
for.

**You are one of those sessions.** Your brief names the workflow, the node, and what the node
requires. The harness records the node's state as the run advances; you do not mark it yourself.

**When your node settles, your session is done.** Do not read another agent's status, poll for a
sibling, or stay open to watch the run advance. The record carries the progress; a session that
stayed open to watch it would be a second orchestrator beside the harness.

**Your turn ending is the node settling.** Nothing judges the node after you: the harness records
what you reported and the run moves on. What the node's work has to satisfy is the workflow's own
business, written as a step that checks it - so state plainly in your report what you verified and
how, because that report is what the next node reads.

## Launching an agent of your own

`agent.launch` starts a sibling agent in your workspace, seeded with the prompt you write. The
harness uses it to run a workflow's nodes; you use it when your own node needs a second pair of eyes
on something specific - a review of work you just finished, an investigation you cannot do inside
your node.

```text
Tools.Invoke("agent.launch", new { timeoutSeconds = 30,
    prompt = "Judge the change in src/Foo.cs against the spec at state key specs/foo. Record a verdict.",
    label = "review Foo" })
→ id=<guid> status=running
```

**The prompt carries the whole assignment.** A launched agent inherits nothing from you - no
transcript, no memory of your node - so name the files, the spec, and what a good answer looks like.

**A REVIEW NODE ALWAYS LAUNCHES A NEW AGENT.** A reviewer that fixes what it reviews has replaced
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

## What a node's session owes the record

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

1. **SPEC COMPLIANCE** - every requirement in the node's detail is present; nothing extra.
2. **TASK QUALITY** - correctness, test honesty (do the tests assert the behaviour?), and fit with
   surrounding code.
3. **LEDGER AUDIT** - the prediction and verdict are in the workflow's ledger (`experiment` with
   `list`). The prediction names a real falsifying command, the verdict's evidence shows that
   command's actual output, and the verdict word matches what the output shows. Read the listing
   header's open-prediction count and confirm it is zero before approving. A report claiming
   success with no verdict in the ledger is NEEDS_CONTEXT, not a pass - and so is a claimed skip
   with no skip row.

## When the run stops

A run stops in three ways, and only one of them is success.

| State | What it means | What you do |
| --- | --- | --- |
| `Completed` | Every node is `Succeeded` or `Skipped`. | Read the ledger's conclusions, then use `finishing-a-development-branch`. |
| `Cancelled` | Someone dropped it deliberately. | Nothing - the record says what happened. |
| `Paused` or `Running` with no work moving | A node is stuck on something no session can settle. | Read the node, record why, and rule on it or ask. |

**A retry RESUMES the same session**, re-entered with a note naming what the failed attempt recorded
- not with an idleness nudge, which would tell the session something untrue about why it restarted.

## What a node's detail must carry

A node's detail is the only place your intent survives, because the session that takes it has the
record and nothing else. Write it for a stranger:

- **Examples** - a concrete input and its expected result, one per interesting case, including the
  awkward ones: empty, boundary, failure.
- **Behaviors** - named, ordered statements of what the system must do.
- **Acceptance criteria** - what a check would observe when the behavior is true.
- **Architecture** - exact file paths, and the names and shapes of anything one node hands to
  another.
- **Exact values** - version floors, dependency limits, naming and copy rules, verbatim.
- **Traps you already ruled out**, so the node does not spend its budget rediscovering them.

Anything not in the record does not reach the session. A detail that says "see the earlier
discussion" reaches a session that has no such discussion.

That is why the detail is dense, and density is not a procedure. What the detail does not carry is
the method: the test list, the test code, and the implementation belong to the session that can read
the code and run the tests, and no node detail reaches for them.

## Common rationalizations

| Excuse | Reality |
| --- | --- |
| "I'll judge my own work, it's faster" | A reviewer that fixes what it reviews has replaced the verdict with its own. Launch the review. |
| "I'll stay open to watch the next node start" | Nothing to watch. The harness launches it from the record, and a session left open is a second orchestrator beside it. |
| "I'll write a detailed handoff so the next session knows what happened" | The brief names the workflow and the node; the record carries the rest. A summary of a summary drifts. |
| "Close enough on spec compliance" | A reviewer's spec gap is not done. Fix it, or record the ruling and its cost. |
| "refine and review are both 'a second look'" | They are different jobs on different artifacts. Refine edits the document before implementation; review judges implementation and can send it back. A refiner cannot fail work and a reviewer cannot rewrite the document. |
| "This finding is obviously wrong, I'll drop it" | Rule on it and record the ruling. Silent discards are forbidden. |
| "Ledger bookkeeping is overhead" | The ledger is what survives a session's context. Sessions without one re-derive work the record already holds. |
| "I'll pick a stronger model for the stuck node" | Model selection does not exist here. Escalation is fresh eyes, never a model tier. |

## Related skills

- `writing-workflows` - how the document is written, and what its node details must carry.
- `reviewing-workflows` - the rubric a WORKFLOW review applies, before any work starts.
- `requesting-code-review` - the review a single session requests of its own change.
- `finishing-a-development-branch` - merging once the run has completed.
