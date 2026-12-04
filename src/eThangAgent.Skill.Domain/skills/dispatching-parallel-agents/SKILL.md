---
name: dispatching-parallel-agents
description: Split independent problems into separate sessions instead of investigating them one by one. Use when several unrelated failures or subsystems each need their own attention.
---

# Parallel Agents

## Overview

When several problems are genuinely independent, investigating them one after another wastes the
one resource that is actually scarce: your context. Each investigation is its own question, and a
session that answers it can start with a clean window.

**Core principle:** one problem domain, one session. Independence is the precondition, not a
preference.

## How this harness does it

There is no dispatch-and-wait. Agents ARE sessions: `agent.launch` starts a sibling and returns at
once, and nothing joins on it. A session does not start children and then block on them.

So parallel work has two shapes here, and picking the wrong one is the common failure:

| Shape | When | How |
| --- | --- | --- |
| **One session per problem** (the default) | The problems are genuinely disjoint. | `agent.launch` one sibling per domain, each with a prompt naming its scope. |
| **One session works them in order** | The problems share a repository, a test suite, or a file. | Work the workflow yourself, one node at a time. |

**Sequential is the honest default when the work is coupled.** This codebase's work usually is:
every node touches the same solution and the same test suite. A workflow whose nodes are "fix test file
A, fix test file B, fix test file C" looks parallel and is not - all three write to the same tree,
and the second one's build sees the first one's half-finished edit.

**Two siblings editing one tree can collide.** File claims catch the collision when it happens, and
the agent that loses the claim waits or works elsewhere. That is a guard, not a scheduler: nothing
sequences siblings for you, so launch them when the work really is disjoint.

## When the problems really are independent

```dot
digraph when_to_use {
    "Multiple failures?" [shape=diamond];
    "Independent?" [shape=diamond];
    "Share files or a suite?" [shape=diamond];
    "One session per problem" [shape=box];
    "One session works them in order" [shape=box];
    "One session investigates all" [shape=box];

    "Multiple failures?" -> "Independent?" [label="yes"];
    "Multiple failures?" -> "One session investigates all" [label="no"];
    "Independent?" -> "Share files or a suite?" [label="yes"];
    "Independent?" -> "One session investigates all" [label="no - related"];
    "Share files or a suite?" -> "One session works them in order" [label="yes"];
    "Share files or a suite?" -> "One session per problem" [label="no"];
}
```

**Launch a sibling per problem when:**

- 3+ test files failing with different root causes, each fixable without the others
- Multiple subsystems broken independently
- Each problem can be understood without context from the others
- No problem's edit invalidates another's tests

**Investigate in one session when:**

- Failures are related (fixing one might fix others)
- Understanding requires seeing the whole system state
- The problems touch the same files

## The pattern

### 1. Identify the independent domains

Group the failures by what is broken, not by which file the test lives in:

- "tool approval flow" - a domain
- "batch completion behavior" - a domain
- "abort functionality" - a domain

Each domain is a workflow NODE. Fixing tool approval does not change the abort tests, so a reviewer can
judge each step on its own - which is the test for whether the split is real. Where the whole group's
merged result deserves one verdict, declare a single review step after the reconciler rather than
one per member.

### 2. Write each prompt for a stranger

The session you launch has your prompt and nothing else: no transcript, no earlier discussion, no
memory of what you tried. Each prompt must carry:

- **Scope:** the exact files or subsystem - a path, not a theme
- **The failure verbatim:** the test names and the output you actually saw
- **The goal:** what passing means
- **Constraints:** what not to touch
- **What to return:** the outcome, and the evidence for it
- **The workflow node it owns**, if it owns one: the workflow id and the node's action id, with the instruction
  to mark it InProgress on start and Done or Skipped when it settles

### 3. Launch them

```text
Tools.Invoke("agent.launch", new { timeoutSeconds = 30,
    prompt = "Workflow #12, node 'abort' - fix the abort timing failures. ...",
    label = "abort timing" })
→ id=<guid> status=running
```

One launch per domain, plus a review launch where an independent verdict is worth the round trip.
**A review step always launches a new agent** - a reviewer that fixes what it reviews has replaced
the verdict with its own. A launch returns an id and returns; `agent.status` and `agent.result` are
your own later acts, never a wait.

### 4. Read the record, then integrate

When every node has settled (`workflow.show <id>`):

- Read each step's outcome and the ledger's conclusions.
- Check for conflicts the steps could not see - they ran at once, and they edited one tree.
- Run the full suite yourself. Each step ran the tests covering its own change.
- Use `finishing-a-development-branch`.

## Common mistakes

**❌ Too broad:** "Fix all the tests" - the session has no scope and no stopping point.
**✅ Specific:** "Fix `agent-tool-abort.test.ts`" - one file, one deliverable.

**❌ No context:** "Fix the race condition" - the session does not know where.
**✅ Context:** the exact test names and the output you saw, verbatim.

**❌ No constraints:** the session refactors the subsystem.
**✅ Constraints:** "change tests only" or "do not touch production code".

**❌ Vague output:** "Fix it" - you cannot tell what changed.
**✅ Specific:** "Return the root cause and the change, with the test output."

**❌ Parallel simulation on one tree:** launching siblings that all edit the same files.
**✅ Sequential when coupled:** work the workflow yourself, one node at a time.

## A real example

**Scenario:** 6 failures across 3 files after a refactor.

| Domain | Failures |
| --- | --- |
| abort handling | 3, timing |
| batch completion | 2, tools not executing |
| approval race | 1, execution count zero |

**Decision:** three independent domains, but one shared tree - so one session worked them in order,
one step at a time, rather than three siblings racing the same files.

**Result:** each node fixed its own file and left the others alone; the run completed; the full
suite ran once at the end and passed.

## Verification

After the run completes:

1. **Read each outcome** - what changed and why.
2. **Check for conflicts** - did two steps touch the same code?
3. **Run the full suite** - each step only ran the tests covering its own change.
4. **Spot check** - a session can make a systematic error consistently.

## Related skills

- `experiment-driven-development` - how a workflow is worked, and how a node is handed off.
- `writing-workflows` - the node detail that reaches the session.
