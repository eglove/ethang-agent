---
title: Use cases
summary: Examples of local, repeatable work with inspectable results.
group: Guide
order: "09"
---

eThang Agent fits work centered on a project folder: maintaining code, reviewing documents, running checks, or producing files. Start with a session. Add a workflow when the steps repeat, durable state when another session needs the record, and a workspace UI when you want a project-specific panel.

| Need | Feature |
| --- | --- |
| Repeat the same procedure | [Workflow](/docs/workflows) |
| Keep a decision or handoff for another session | [Durable state](/docs/state-and-experiments) |
| Show project data in a custom panel | [Workspace UI](/docs/workspace-ui) |
| Read or produce Word, PDF, or PowerPoint files | [Document tools](/docs/tools#documents) |
| Draw the same diagram deterministically | `compose_image` |

## Try the included demos

The repository's [`demos`](https://github.com/eThang-Org/ethang-agent/tree/master/demos) directory contains the examples below. Each README supplies a `materialize` command that copies the demo into a throwaway directory. Where a demo includes a workflow, materializing also seeds a completed run so you can inspect it without a provider key or model call.

Every screenshot on this site is a headless rendering of the real desktop view over these demo files. Nothing in the images is a redrawn interface.

## Maintain a release

The [`cut-release`](https://github.com/eThang-Org/ethang-agent/tree/master/demos/cut-release) demo combines a small billing library, a release workflow, and a release panel.

The workflow reads the branch, recent commits, and `VERSION`; asks an agent to draft the changelog; writes the file; and tags the commit. If the tag step fails, you can fix the cause and resume without repeating the successful changelog step.

The workspace UI reads Git state and the workflow journal. Its **Cut release** button starts a background agent turn. See the panel in [Workspace UI](/docs/workspace-ui) and the run graph in [Workflows](/docs/workflows).

## Triage failing tests

The [`flaky-triage`](https://github.com/eThang-Org/ethang-agent/tree/master/demos/flaky-triage) demo runs a test command, collects failure lines, gives each failure its own agent session, and gathers the findings.

![The Workflows view for flaky-triage, showing the run and failures steps, a parallel triage node, and the final gather node](/images/use-cases/triage-workflow.png)

*The seeded triage run shows two steps, a parallel fan-out, and a final agent session.*

The demo uses `Parallel`, so an item failure fails the run after in-flight items settle. Use `ParallelSettled` when you want one outcome per failure and intend to continue the batch.

## Review answers against documents

The [`document-answer`](https://github.com/eThang-Org/ethang-agent/tree/master/demos/document-answer) demo contains an annual report and a `questions.md` file with saved answers. Its workspace UI reads those answers and displays a source button for each one. Clicking a button opens `annual-report.pdf` in the **Files** tab.

![The document-answer panel showing three saved answers, each with a button that opens annual-report.pdf](/images/use-cases/document-answer.png)

*The demo's Answers panel links each saved answer to its source document.*

For a live task, the `pdf` and `docx` tools can read the source files and an agent can produce answers or extract fields. A workflow can process documents concurrently and gather the results. Ask for file and page references when you need that level of citation; the demo itself stores file-level references.

## Other good fits

- **Documentation:** compare instructions with the code, rewrite guides, check links, render diagrams, and produce publication files.
- **Operations:** repeat service checks, investigate logs, and preserve hypotheses and evidence in the experiment ledger.
- **Client work:** keep each client in a separate workspace and draft or edit `.docx`, `.pptx`, and `.pdf` deliverables in that folder.
- **Recurring personal admin:** track status in durable state and add a small workspace UI for the queue you review often.

## Limits to consider

The desktop is Windows-only, and a workspace has one desktop process. It is not a real-time collaborative editor for several people.

Workspace UIs run trusted C# inside the desktop process. Do not add UI source from a project you do not trust. Browser-only work may also need a browser or desktop tool rather than file tools alone.

## Build your own

- [Workflows](/docs/workflows): checkpoints, concurrency, journals, and resume behavior.
- [Workspace UI](/docs/workspace-ui): create a project-specific tab.
- [Workspace UI context](/docs/workspace-ui-context): services available to that tab.
- [State and experiments](/docs/state-and-experiments): durable records and verification.
- [Tool catalog](/docs/tools): actions available to agent sessions.
