---
title: State and experiments
summary: Keep durable workspace records, experiment notes, and verifiable claims in the app database.
group: Guide
order: "06"
---

The app database holds records that should outlive a conversation. Agents can read those records in later turns or sessions without creating state files in the workspace.

## Durable state

Durable state is a set of workspace-scoped keys and values. Use it for facts another session needs, such as a decision, a current status, or a handoff note.

| Operation | Behavior |
| --- | --- |
| `state.get` / `state.set` | Read or write a key |
| `state.append` | Append one line atomically |
| `state.delete` / `state.prune` | Delete one key or a namespace prefix |
| `state.list` / `state.find` | List keys or search their contents |
| `state.history` | Replay the state timeline |

A write can use compare-and-swap: supply the version you read, and the store rejects the write if another writer changed the value first.

Agents do not have a message channel. A state key is one way to leave a record for another agent to read.

## Experiment ledger

An experiment ledger records what was tried and what the evidence showed. Each named experiment has an append-only ledger containing:

| Entry | What it records |
| --- | --- |
| Hypothesis | What you believe and what would falsify it |
| Prediction | What you expect to observe if the hypothesis holds |
| Verdict | Whether the prediction held, with evidence |
| Observation | A fact produced by the experiment |
| Conclusion | What the experiment established |
| Skip | Work considered and deliberately not done |

A later session can read the ledger instead of repeating a failed approach or losing the reasoning behind a decision.

A prediction names the exact command that would refute it. A confirmed or refuted verdict requires that command to have been run in the session: the tool refuses a verdict whose check it cannot find in the session's command ledger, whatever the command's exit code. A verdict whose check never ran is refused as `FalsifyingCheckNotRun`.

A turn that ends with an open prediction in a ledger the session wrote to carries a note naming it, and a commit made while one is open carries a warning. Both are advisory: the turn continues and the commit proceeds.

## Claims and verification

`state.transition` attaches a claim and its evidence to a transition between states. The evidence is stored when the claim is made; it is not run at that moment.

`state.verify` runs the attached evidence fail-closed and certifies the result. A claim that has not been checked remains distinguishable from one that passed verification.
