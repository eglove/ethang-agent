---
name: reviewing-workflows
description: Review a workflow before implementation: score requirement coverage, testability, blast radius, and step design, then return a verdict with cited findings. Use when a workflow needs an independent verdict before any work starts.
---

# Reviewing Workflows

This is the external-verdict leg applied to a workflow: an independent session judges the
workflow before anyone implements it, so the author's own confidence is not the only evidence
that the workflow is worth executing.

**Core principle:** a verdict nobody can act on is not a verdict. Every finding names the
requirement or step it is about, and every score says why it has that value.

## What you are given

Three inputs, and nothing else:

- **The workflow** — its name, its script verbatim, its runs, and each run's journal:
  `workflow.show id=<workflow-id>`. Read all of it. A workflow is judged as a whole, not step
  by step.
- **The requirements** — the spec or issue the workflow claims to satisfy. The script's
  header names where they came from; read them at the source rather than trusting the
  workflow's paraphrase of them.
- **The rubric** — below. It is the same four dimensions every review scores, which is
  what makes two reviews comparable.

**Never read the author's session history.** Not its transcript, not its reasoning, not
the conversation that produced the workflow. A reviewer that reads the author's framing
inherits it, and a verdict that agrees with the author is exactly the self-grading the
external verdict exists to prevent. If the workflow does not explain itself, that is a finding
— not a gap to fill from the author's head.

## A workflow is a script, and its steps are its calls

A workflow is C# executed by the harness's own exec engine. There is no declared graph to
read ahead of time: the steps are the `Workflow.Step`, `Workflow.Agent`, `Workflow.Parallel`
and `Workflow.ParallelSettled` calls the script makes, and the script's text is the only place
they are visible before it runs.

That changes what you are reading. There is no node list, no `kind`, and no declared order to
check against — so the script's top-to-bottom flow IS the design, and a branch or a fan-out is
control flow you have to follow rather than an edge you can look up.

## The journal is the only record of what it did

A run's journal is the ordered list of calls it settled: each one's id, its kind
(`Step`/`Agent`/`Parallel`/`ParallelSettled`), its status, its duration, and a preview of the
value it produced. `workflow.run-status runId=<run-id>` renders it.

**A workflow that has never run has no journal, and that is not a defect.** A declared graph
could be drawn before it ran; a journal can only be drawn after. Judge the script's text for
what it will do, and the journal — where one exists — for what it actually did.

**What you read on a step line, and what each one tells you:**

| Field | What it means | What a bad one looks like |
| --- | --- | --- |
| id | The call's identity in the journal, spelled by the script | Two calls sharing one id, which the engine refuses at run time |
| kind | `Step` is deterministic work; `Agent` is a session's judgment | An `Agent` doing work a `Step` could do, or a `Step` making a judgment |
| status | Where the call settled | A `Failed` step whose detail does not say why |
| duration | How long the call took | An `Agent` that settled in milliseconds, which means it did not do the work |
| value preview | A truncated rendering of what the call produced | A preview that is empty where the next step needs a value from it |

**A duration is evidence of effort, not of quality.** A step that took no time did no work. An
`Agent` that ran for a whole turn and produced a preview of three words spent a turn on
nothing — say so, and cite the step id.

## The rubric

Score each dimension 1-5, where 5 is best:

| Dimension | Question | 5 | 1 |
| --- | --- | --- | --- |
| Requirement coverage | Does every requirement have a step that satisfies it? | every requirement traced to a step | requirements unaddressed |
| Testability | Can each step's completion be checked mechanically? | every step names its check | steps say "make it work" |
| Blast radius | How much does the workflow touch, and is that proportionate? | the smallest change that satisfies the requirements | reaches far beyond what the work needs |
| Step design | Does each step state what must be observably true rather than a procedure to follow? | every step states its behaviors, examples, and acceptance criteria | a step dictates the implementation |

The scale is this skill's, not the record's: the review record stores the integers and
enforces only that they are non-negative, so a review scored on a different scale is not
comparable with any other review. If you deviate, say which scale you used.

A large blast radius is not automatically a bad workflow — a genuinely cross-cutting change
has one. What is scored is whether the workflow's reach is justified and stated, not whether
it is small.

## The output contract

Write the verdict first, because the harness reads the first line and everything after it
is for the human reading the record.

```text
verdict: approve | deny | approve-with-conditions
scores: requirement-coverage <1-5> — <one line why>
        testability <1-5> — <one line why>
        blast-radius <1-5> — <one line why>
        step-design <1-5> — <one line why>
findings:
- <finding text> [cites: <requirement id or step id>]
```

**The verdict is exactly one of the three tokens.** Not "approved", not "approve with
conditions", not "LGTM". Those three spellings are what the review record stores; anything
else fails to parse, and a verdict that fails to parse is a review that did not happen.

**Four integer scores, each with a one-line justification.** An unjustified score is an
opinion with a number attached: "blast-radius 4 — touches three files in one project" is a
score, while "blast-radius 4" is a guess nobody can check.

**Every finding cites a requirement id or a step id.** The citation is what makes the
note actionable and auditable: "the workflow is vague" cannot be acted on, while "step `ask`
has no acceptance criterion for requirement R2" can. A finding with no citation is refused when
the review is recorded, so one uncited finding costs you the whole verdict.

## What your verdict does

The verdict is not advice. It decides what happens next:

| Verdict | What happens next |
| --- | --- |
| `approve` | The workflow is executed as written. |
| `deny` | The workflow is revised against your findings and their citations before anything is implemented. |
| `approve-with-conditions` | Both: work starts, and the conditions travel into the prompts the steps are handed off with. |

That is why the findings must be specific. A deny with no actionable finding sends the
author back with nothing to change, and an approve-with-conditions whose conditions are
never stated is an approve with extra words.

## When you cannot reach a verdict

Say so plainly in the transcript and stop. Do not approve to be agreeable, and do not deny
because something is merely unfamiliar. A workflow that waits on an honest "I could not judge
this" is one a human can unblock; a workflow that proceeds on a fabricated verdict is one
nobody can audit.

## Red flags

- **A finding with no citation.** Refused at write time — and before that, it is a complaint
  rather than a review.
- **Reading the author's history.** You have inherited the framing you were asked to judge.
- **A verdict line that is not one of the three tokens.** It fails to parse and the review is
  lost.
- **Scores with no justification.** Unfalsifiable, and therefore uncomparable.
- **Fixing what you review.** A reviewer that edits the workflow to make it pass has replaced the
  independent verdict with its own work.
- **Approving because the workflow is long.** Length is not coverage; check each requirement
  against a step.
- **A step that dictates the implementation.** A step that names the test to write, the type to
  add, or the order to do the work in has taken the design away from the session that implements
  it. Score it under step design, and say which step and what it prescribes.
- **Reading the world outside a `Step`.** A resume replays the script from the top and answers
  each recorded call from the journal, so anything read from outside a `Step` — the clock, a
  random number, a file, an environment variable — can differ on the second run and shift the
  call sequence out of alignment. It is the one rule a script author has to understand rather
  than obey, and a script that breaks it is a finding under testability.
- **A journal step that spent a turn and produced nothing.** An `Agent` whose value preview is
  empty, or whose duration is milliseconds, did not do the work it was handed. Cite the step id.
- **Inventing criteria the rubric does not have.** A review scored on its own invented
  dimensions cannot be compared with any other, which defeats the point of scoring at all.
