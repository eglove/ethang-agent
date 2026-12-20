---
title: Tools and skills
summary: Tools let the agent act; skills give it procedures for particular kinds of work.
group: Guide
order: "04"
---

## Tools

A tool gives the model a defined way to read information or make a change. Tools cover files, commands, tests, Git, documents, images, browser and desktop control, app state, workflows, and more.

Every tool has an input contract. Invalid input returns an error to the model as a tool result, where the model can read it and correct the call. Expected tool failures do not crash the session.

The [tool catalog](/docs/tools) groups the available tools by task. Host settings and configured services can change the exact set available to a session.

## Skills

A skill contains instructions for a kind of task. Debugging, test-driven development, writing, verification, and other skills give the model a procedure to follow instead of asking it to invent one for every task.

Skills can ship with the harness, apply to every workspace, or belong to one workspace. When a task matches a skill, the model loads it before relying on it. You can also name a skill explicitly; a named skill loads even when it was not listed automatically.

## How work gets checked

Non-trivial work follows a scientific loop: observe the current state, form a hypothesis, make a prediction, test it, analyze the result, and report the evidence. Different tasks use different parts of that loop. A bug fix needs a failing reproduction and a passing check; documentation needs claims supported by their sources.

Verification is part of the work. A claim that a fix passed needs a real build, test, or other check behind it.

## Prefer a mechanical check

When a validation, specification, or tool can perform a task reliably, the harness prefers it over asking the model to repeat the work by hand. Model judgment is reserved for the parts that need it.
