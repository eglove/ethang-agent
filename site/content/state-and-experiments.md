---
title: State and experiments
summary: Durable state is a row, and the experiment ledger records what the work showed.
group: Guide
order: "06"
---

## Durable state

A workspace's durable state is a set of keys in the app database. A key holds a value; an append adds one line atomically; a compare-and-swap write takes the version the writer read. Nothing is a file, so nothing has to be found, cleaned up or kept in sync.

State keys are also how agents communicate when they need to: an agent writes what it found to a key and the next reader reads the record. There is no message channel between agents.

## The experiment ledger

The scientific loop records its work in a ledger: hypotheses, predictions, verdicts, observations, conclusions and skips. Each entry is appended to the ledger of a named experiment, and the ledger is what a later session reads to know what was already tried.

| Entry | What it records |
| --- | --- |
| Hypothesis | What is believed to be true, and what would falsify it |
| Prediction | What should be observed if the hypothesis holds |
| Verdict | Whether the prediction held, with the evidence |
| Observation | A fact the experiment produced |
| Conclusion | What the experiment established |
| Skip | Work that was considered and deliberately not done |

## Claims and evidence

A claim attaches evidence to a transition between states, and verification runs that evidence fail-closed and certifies the result. Evidence is stored when the claim is made and run when it is verified, so a claim that was never checked stays visibly unchecked.

:::Callout{tone="tip"}
A limitation you could remove is not a limitation to disclose; it is work you have not done. The ledger and the verification gate exist so that gap is visible before the report is written.
:::
