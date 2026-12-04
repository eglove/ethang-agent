---
name: writing-workflows
description: Write a workflow whose nodes state what must be observably true, stored as a YAML document in the app database. Use when requirements are settled and the work needs an executable graph of nodes.
---

# Writing Workflows

This is the prediction leg of the scientific loop: a workflow node's acceptance criteria are
the predictions, and each criterion names the check that would falsify it. The workflow is the
experiment design.

Write comprehensive implementation workflows. Assume the session that takes a node has zero
context for our codebase and questionable taste: it knows the files to touch, the names and
shapes it hands on, the exact values, and what must be observably true — and nothing else about
our problem domain.

Assume it is a skilled developer, but knows almost nothing about our toolset.

**Announce at start:** "I'm using the writing-workflows skill to create the implementation workflow."

**Context:** If working in an isolated worktree, it should have been created via the
`using-git-worktrees` skill at execution time.

**Save workflows to:** persist the implementation workflow as a YAML document — `workflow.create`
with `name` and the whole `yaml` (announce the workflow id). Each node's `input.messages` carries
what that node's session is handed: the file paths, the interfaces, the examples, and the exact
values. Call `workflow.validate` while the document is still being written — it saves nothing and
returns the same report a create would.

**A document must declare its actions under `beginDialog`** (`kind: OnConversationStart`) or under
a trigger. An action list at the document's root builds no executor and would never run, so the
validator refuses it.

## A node is a slice of context

A node exists to bound what one session must hold: the files it touches, the names it hands
on, the behavior it must produce, and the traps already ruled out. It is not a set of orders.
The red-green-refactor cycle, the test list, and the design decisions belong to the session
doing the work — it can read the code, run the tests, and revise; you cannot.

So a node states what must be observably true and hands over the context that makes it
achievable. Everything else is the session's to decide.

## What a node's detail carries

- **Examples** — a concrete input and its expected result, one per interesting case,
  including the awkward ones: empty, boundary, failure.
- **Behaviors** — named, ordered statements of what the system must do.
- **Acceptance criteria** — what a check would observe when the behavior is true.
- **Architecture** — exact file paths, and the names and shapes of anything one node hands
  to another.
- **Exact values** — version floors, dependency limits, naming and copy rules, verbatim.
- **Traps you already ruled out**, so the session does not spend its budget rediscovering
  them.

## What a node's detail forbids

- **Test code and implementation code in any form**, including a complete snippet offered
  as an illustration. A snippet is not a hint: it is a design decision taken out of the
  hands of the session that can run the tests and see the code.
- **A numbered procedure** the session must follow step by step. "Write a test, run it,
  watch it fail, then add the field" is the session's method, not your instruction.
- **An ordered test list.** The workflow states behavior; the implementer derives the tests.

### Before and after

Before — a node whose detail prescribes the method and carries the code:

> Write a test asserting that a review records four scores, run it, watch it fail, then add
> the field.

After — the same node stating what must be observably true:

> A review recorded with four scores reads back with four. A review recorded with three is
> refused, and the refusal names the missing dimension.

Both describe one change. The second leaves the test, the field, and the order of work to
the session that will run them, and it is the only one of the two a check can falsify.

### Why this rule, in numbers

The same specification passed 21% of hidden acceptance scenarios written as prose and 97%
written as examples (codecentric, Emrich and Ade, EXACT Coding). Examples carry a
specification; prose does not. So the examples are required and the code is not.

## Scope check

If the spec covers multiple independent subsystems, suggest breaking it into separate workflows —
one per subsystem. Each workflow should produce working, testable software on its own.

## File structure

Before defining nodes, map out which files will be created or modified and what each one is
responsible for. This is where decomposition decisions get locked in.

- Design units with clear boundaries and well-defined interfaces. Each file should have one clear
  responsibility.
- You reason best about code you can hold in context at once, and your edits are more reliable when
  files are focused. Prefer smaller, focused files over large ones that do too much.
- Files that change together should live together. Split by responsibility, not by technical layer.
- In existing codebases, follow established patterns. If the codebase uses large files, don't
  unilaterally restructure — but if a file you're modifying has grown unwieldy, including a split in
  the workflow is reasonable.

This structure informs the node decomposition. Each node should produce self-contained changes that
make sense independently.

## Node right-sizing

A node is the smallest unit that carries its own test cycle and is worth a fresh reviewer's gate.
When drawing node boundaries: fold setup, configuration, scaffolding, and documentation steps into
the node whose deliverable needs them; split only where a reviewer could meaningfully reject one
node while approving its neighbor. Each node ends with an independently testable deliverable.

## The document header

**Every workflow document starts with this shape:**

```yaml
kind: Workflow
# [Feature Name] Implementation Workflow
#
# Goal: [One sentence describing what this builds]
# Architecture: [2-3 sentences about approach]
# Tech Stack: [Key technologies/libraries]
# Spec: [state key of the spec this workflow implements — the workflow argues from the spec,
#        so the spec travels with it]
#
# Global Constraints: [the spec's project-wide requirements — version floors, dependency
#        limits, naming and copy rules, platform requirements — one line each, with exact
#        values copied verbatim from the spec. Every node implicitly includes them.]
beginDialog:
  kind: OnConversationStart
  id: main
  actions:
    - kind: InvokeAzureAgent
      id: <node-action-id>
      agent:
        name: worker
      input:
        messages: |
          Files:
          - Create: exact/path/to/file.py

          Behaviors: [named, ordered statements of what the system must do]

          Acceptance criteria: [what a check observes when each behavior is true]
      output:
        messages: Local.Answer
```

**The detail is a YAML block scalar (`messages: |`), indented under the key.** A plain
`messages: some text` works too, but a block scalar is what carries a multi-line detail
verbatim — measured: the session receives every line, in order, with nothing folded or
trimmed. Do not prefix it with `=` unless you mean a PowerFx expression; a bare `=` makes the
runtime evaluate the detail as a formula instead of passing it through.

## Node structure

Every node's `input.messages` carries these blocks, in this order:

```text
Files:
- Create: exact/path/to/file.py
- Modify: exact/path/to/existing.py:123-145
- Test: tests/exact/path/to/test.py

Interfaces:
- Consumes: [what this node uses from earlier nodes — exact names and shapes]
- Produces: [what later nodes rely on — exact names, parameter and return types. A node's
  session sees only its own node; this block is how it learns the names and types
  neighboring nodes use.]

Behaviors: [named, ordered statements of what the system must do]

Examples:
- input ... -> ...
- the awkward case: empty / boundary / failure, one line each

Acceptance criteria: [what a check observes when each behavior is true]

Traps ruled out: [what you already tried, and what it showed]
```

## The node's detail is the only thing that reaches the session

A session launched for a node is seeded with the node's own `input.messages`, wrapped in a brief
that names the node, the workflow, and the run. Nothing else from your session travels.

So the node's detail is where your intent has to live. It must carry:

- the exact file paths (create / modify / test),
- the exact interfaces the node produces, with names and shapes,
- the examples — a concrete input and its expected result, one per interesting case,
- the acceptance criteria each behavior is checked against,
- the exact values — version floors, dependency limits, naming and copy rules — verbatim,
- the traps you already ruled out.

A detail that says "see the earlier discussion" reaches a session that has no such discussion.

## No placeholders

Every node must carry the content an engineer needs. These are **workflow failures** — never write
them:

- "TBD", "TODO", "implement later", "fill in details"
- "Add appropriate error handling" / "add validation" / "handle edge cases" — name the behavior
  and the example that shows it instead
- "Write tests for the above" — the tests are the session's; what is missing is the behavior and
  its example
- "Similar to node N" (repeat the detail — the session may be reading nodes out of order)
- A node whose completion nothing could observe
- References to types, functions, or methods not defined in any node

## Self-review

After writing the complete workflow, look at the spec with fresh eyes and check the workflow
against it. This is a checklist you run yourself.

**1. Spec coverage:** Skim each section/requirement in the spec. Can you point to a node that
implements it? List any gaps.

**2. Placeholder scan:** Search your document for red flags — any of the patterns from the "No
placeholders" section above. Fix them.

**3. Type consistency:** Do the names and shapes you used in later nodes match what you defined in
earlier nodes? A function called `clearLayers()` in node 3 but `clearFullLayers()` in node 7 is a
bug.

**4. Behavior, not code:** Does any node carry test code, implementation code, or an ordered
procedure? Rewrite it as the behavior it was trying to produce, with an example.

**5. Validate it.** Call `workflow.validate` with the whole document. It reports every fault it
finds, naming the node it belongs to, and it saves nothing — so a document can be checked as many
times as it takes.

If you find issues, fix them inline. No need to re-review — just fix and move on. If you find a spec
requirement with no node, add the node.


## Execution handoff

After saving the workflow, start it:

**"Workflow complete and stored as workflow `#<id>`. Starting it now — the harness launches one
session per node."**

Then call `workflow.start` with the workflow id. That call ends this turn: the workflow is the
harness's from that moment, and the session that wrote it has nothing further to do with it. There
is no execution choice to offer and no mode to pick — handoff per node is the only way a workflow is
worked.

### Two roles serve the workflow, and they do different jobs

A workflow written this way is not ready the moment it is saved. Two roles stand between it and the
work, and it matters which you use for what:

**`refine` makes the workflow executable.** A refining session reads the workflow, resolves what is
ambiguous, and sharpens each remaining node until it states what must be observably true. It
returns no verdict and nothing comes back to it - it refines until the workflow is ready and
finishes. Use it when your own document is thin, which is the ordinary case: launch one agent for it
with the workflow id and the instruction to refine it.

**`review` judges the implementation.** It is not a workflow review: it asks whether work that was
built may stand, and returns pass or fail with cited findings. **A review node always launches a new
agent** - a reviewer that fixes what it reviews has replaced the verdict with its own. Use it after
work worth judging.

A workflow reviewed BEFORE anything is built is the stakeholder's judgment, recorded with
`workflow.review` and the `reviewing-workflows` rubric - that is a decision you and the person
directing the work make, not a node. The roles start after that decision.

One refinement of the whole workflow, before implementation. There is no per-phase pause inside a
session and no checkpoint between nodes - a node runs to its own completion.

**Starting the workflow is the handoff:**

- **REQUIRED SUB-SKILL:** Use `experiment-driven-development`.
- Call `workflow.start` with the workflow id. The harness launches a fresh agent for every node, in
  position order, and each one is handed its own detail. A `refine` launch first when the document
  is thin, and a `review` launch after work worth judging, are nodes like any other - write them
  into the document and the harness runs them.

## Related skills

- `experiment-driven-development` — how the harness works a workflow, and what a node's session owes.
- `reviewing-workflows` — the rubric a workflow review applies before any work starts.
