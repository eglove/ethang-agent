---
name: requesting-code-review
description: Request structured code review of completed work before integrating it. Use when finishing a task, feature, or fix that another reviewer should check.
---

# Requesting Code Review

This is the external-verdict leg: a reviewer who did not write the change grades it — the loop's
check against self-grading.

**Core principle:** review early, review often.

## How a review happens here

A review is an INDEPENDENT SESSION that judges your work. You start it yourself: `agent.launch` a
sibling with a prompt naming what to judge, and it records a verdict. You do not judge your own
work, and nothing starts a reviewer for you.

**A review judges implementation, not a workflow.** It looks at work that already exists and answers one
question: may this stand? Workflow work is a different role — `refine` — which makes a workflow executable
before anything is built. Do not confuse the two: a refiner returns no verdict, and a reviewer does
not rewrite the document.

**A session cannot review itself into an external verdict.** A review step always launches a new
agent; if you cannot launch one, say so plainly rather than grading your own work.

## When a review is worth a fresh session

**Mandatory:**

- Before a run completes and its work is integrated.
- After a step whose change is large enough that a reviewer could meaningfully reject it.

**Optional but valuable:**

- A step you expect to be contentious.
- A step that changes a shared interface later steps build on.

## What the reviewer receives

The reviewer receives the prompt you write. It names the node, the workflow's goal, the run's ledger
key, and the work it judges — and it never includes your session's history. A reviewer that reads
your reasoning inherits your framing, which is the self-grading the external verdict exists to
prevent.

## What the reviewer returns

A verdict recorded in the ledger and the run record — not prose in a transcript:

```text
verdict: pass | fail
findings: [{text: <what is wrong>, citation: <requirement id, file, test, or step position>}]
```

| Verdict | What happens |
| --- | --- |
| `pass` | The judged node is recorded Succeeded and the run moves on. |
| `fail` | The judged step reopens for a fix session seeded with the findings and their citations. |

A fail is capped at three round trips per step. Past the cap the disagreement needs a human, not a
fourth round: a third fail of the same work means the document is wrong.

## If you are the reviewer

Two rules that matter most:

- **Never read the implementer's session history.** Judge the work, the workflow's requirement, and the
  evidence that the work runs.
- **Never fix what you review.** A reviewer that edits the work to make it pass has replaced the
  independent verdict with its own.

A finding with no citation is not a finding. "The code is unclear" cannot be acted on or audited;
"step 3 has no acceptance criterion for requirement R2" can.

## Acting on feedback you receive

- Fix Critical issues immediately.
- Fix Important issues before proceeding.
- Note Minor issues in the ledger for later.
- Push back when the reviewer is wrong — with reasoning and evidence, and by recording the ruling,
  never by silently dropping the finding.

## Red flags

**Never:**

- Skip review because "it's simple".
- Ignore a Critical finding.
- Proceed with unfixed Important findings.
- Argue with valid technical feedback.
- Review your own change and call it reviewed.

**If the reviewer is wrong:** push back with technical reasoning, show the code or tests that prove
it works, and record the ruling in the ledger.

## Related skills

- `reviewing-workflows` — the rubric for a WORKFLOW review, which is a different judgment entirely.
- `receiving-code-review` — what to do with feedback you get.

---
