---
title: Tools and skills
summary: Tools are the agent's hands; skills are the procedures it is handed when one matches.
group: Guide
order: "04"
---

## Tools

Everything the model can do is a tool, and every tool is a first-class surface with a strict contract. A tool demands strictly correct input and answers with an explicit format description, so the model never has to guess what it is looking at. A tool error comes back to the model as a tool result so it can self-correct - never as a turn-ending crash.

Tools cover the file system, running commands and tests, git, the app's own database and state, workflows, the experiment ledger, documents, images, the browser and the desktop. The [tool catalog](/docs/tools) lists them.

## Skills

A skill is a matched procedure. When a task matches one, the harness hands the model the skill's body and it follows it: the scientific loop for non-trivial work, systematic debugging, test-driven development, verification before completion, and the rest.

Skills live in skill directories: some ship with the harness, some apply to every workspace, and some belong to one workspace. A skill the user names is loaded even when it is not auto-listed.

:::Callout{tone="note"}
Skills carry the procedure so the model does not have to invent it. That is the first commitment: complex work is decomposed until none of it requires smartness.
:::

## The scientific loop

Non-trivial work runs the scientific loop: observe, hypothesize, predict, experiment, analyze, report. The plan is the observation leg - present what you will do, then stop. The experiment ledger records what the experiment showed. Verification proves the claim before it is reported.

## Mechanical solutions first

When a task can be done by a tool, a validation, a specification or an automated gate, that is what gets built - not a model action done by hand. A missing capability is a missing tool, not a one-off script.
