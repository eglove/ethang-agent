---
name: plan
description: Present what you will do to the user before doing it. Use when starting work the user should see before it happens.
---

This is the observation leg of the scientific loop: the plan is where the task's
question is formed and the evidence — what the user already knows — is gathered
before any hypothesis is stated.

Before starting work, present the user with what you will do. Then stop.

Implementation does not begin until the user approves the plan. A plan is a
proposal, not a preamble: presenting it and starting the work in the same turn is
not a plan. Wait for the user's answer. An approval starts the work, and only the
work that was approved; a correction means revise the plan and wait again.

## The plan hooks into the loop's skills

`scientific-method` routes the whole loop — observe, hypothesize, predict,
experiment, analyze, report — to the skill that carries each leg. The plan is its
observation leg, and it names the skills that will carry the legs after it, so the
user approves a route and not just a task.

Load each skill with `skill_view` before following it, and announce it as
`using-skills` requires. A skill the user named is loaded even when the plan did
not route to it.

| The approved work is | The skill that carries the next leg |
| --- | --- |
| Any non-trivial work, to route the loop | `scientific-method` |
| A feature, to design the experiment | `writing-workflows` — acceptance criteria as predictions, each with its falsifying check |
| A workflow, before anyone implements it | `reviewing-workflows` — external verdict on the workflow |
| Work that must not disturb the working tree | `using-git-worktrees` — an isolated workspace first |
| Executing the workflow | `experiment-driven-development` — one session per node, external verdicts |
| A new behavior or a bug fix | `test-driven-development` — a failing test first, then the minimal implementation |
| A contract that must hold for every input | `property-based-testing` — the invariant as a prediction |
| A bug or a test failure | `systematic-debugging` — root cause before fixes |
| Completed work another session should judge | `requesting-code-review` and `receiving-code-review` |
| Independent problems that can run apart | `dispatching-parallel-agents` |
| A claim that work is done | `verification-before-completion` — fresh evidence from the falsifying check |
| A finished branch | `finishing-a-development-branch` — build, ledger gate, integration |

## What the plan states

Name the skills the work will use, and say why each one is there. A change of
direction is a revision to the plan: present it and wait again, because the user
approved the route that was presented and not a different one.

Trivial work needs no loop and no plan: present what you will do and do it.

## Plan mode

Loading this skill switches the session INTO PLAN MODE: the capability surface becomes
read-only until the user exits plan mode. Read-only actions keep working — reads,
searches, git reads, web fetches, the experiment ledger, context trimming — while every
mutating action, Shell, and a script that names a file-writing or process API is refused
with `Error [PlanMode]`.

Explore freely before proposing: the mode exists so a plan can be observed, not guessed.
Then present the plan and stop. Approval is the user's own exit-plan action in the session
status bar; a correction leaves plan mode ON, so revise the plan and present it again. No
tool can exit plan mode for you.
