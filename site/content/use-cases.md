---
title: Use cases
summary: The jobs people point the harness at, and the workflows and panels that fit them.
group: Guide
order: "09"
---

Most work that suits eThang Agent has the same shape: a folder on your machine, a job that comes back, and an answer someone will want to check later. You point the harness at the folder, and what it learns and does stays with the folder rather than in a chat that scrolls away.

Three pieces carry that shape, and every use case below combines them: a [workflow](/docs/workflows) for the steps that repeat, a [workspace UI](/docs/workspace-ui) for the panel you want to look at, and [durable state](/docs/state-and-experiments) for the record.

Every screenshot on this page is the harness running a workspace from [`demos`](https://github.com/eglove/ethang-agent/tree/main/demos). Each one is a folder you can materialize and open yourself; its README says how.

![The harness window on a demo workspace: the tab strip carries the workspace's own UI beside Agents, Workflows, Ledger, Git, Files and Database, and the Files tab shows the project's own files](/images/use-cases/workspace-anatomy.png)

| You want | Reach for |
| --- | --- |
| A job that runs the same way every time | A workflow |
| A panel over the project's own data | A workspace UI |
| An answer someone can check later | State keys and the experiment ledger |
| A document as the deliverable | The `docx`, `pdf` and `pptx` tools |
| A diagram that renders the same every time | `compose_image` |

## Maintaining a codebase

The maintainer of a repository has the folder already, and the jobs that repeat are release cuts, dependency bumps and sweeping one change across many files. A workflow makes each of them a procedure with a journal: when a step fails, the cause is fixed and the run resumes without redoing the steps that already succeeded.

![The Workflows tab on demos/cut-release: the workflow's definition, its run, and the graph of the six calls that run settled - branch, log, version, changelog, land and tag](/images/use-cases/release-workflow.png)

```csharp
// include: demos/cut-release/workflows/cut-release.cs
```

The repository's own tab shows what the maintainer looks at before pressing the button: the branch, the last run's steps and the runs before it. It reads git, runs and journals through the [context's seams](/docs/workspace-ui-context), so there is no port, token or HTTP client between the panel and the workspace. The panel above is the one in [`demos/cut-release`](https://github.com/eglove/ethang-agent/tree/main/demos/cut-release), rendered from its own source.

![The release panel from demos/cut-release: branch main, three changed files, the last run's six completed steps, a Cut release button and the runs before it](/images/use-cases/release-panel.png)

```csharp
// Inside the panel's click handler: one turn in a background session, then the file it wrote.
var outcome = await context.AgentTurns.RunAsync(
    new WorkspaceUiAgentTurn("Cut the release: write the changelog and tag the commit."));
if (outcome.IsSuccess)
{
    await context.Navigation.OpenFileAsync("CHANGELOG.md");
}
```

## Triage and QA

A QA engineer's folder holds the tests and the reports. Flaky-test triage is a workflow: run the suite, collect the failures, give each failure its own session to find the cause, then gather the verdicts into one summary.

![The Workflows tab on demos/flaky-triage: run and failures as steps, a parallel fan-out with one session per failure, and a gather session that groups the findings by cause](/images/use-cases/triage-workflow.png)

```csharp
// include: demos/flaky-triage/workflows/triage.cs
```

`Parallel` fails the run on the first item that fails. When one failure should not sink the others, `ParallelSettled` records each item's failure as that item's outcome, and the run completes with one outcome per failure. The workflow above is [`demos/flaky-triage`](https://github.com/eglove/ethang-agent/tree/main/demos/flaky-triage).

## Analyst and due diligence

An analyst's workspace is a folder of filings, reports and papers. The harness reads them with the `pdf` and `docx` tools, and the answers cite the file and the page they came from.

![The Answers tab on demos/document-answer: three questions with their answers, each citing annual-report.pdf, and a citation that opens the file in the Files tab](/images/use-cases/document-answer.png)

Extracting the same fields from many documents is a workflow: one session per document, a concurrency ceiling, and a gather step that reconciles the results into a table. A citation is a workspace-relative link, so a reviewer clicks through to the source instead of trusting the summary. The panel above is [`demos/document-answer`](https://github.com/eglove/ethang-agent/tree/main/demos/document-answer).

## Freelancer and small agency

Every client is a folder, and each folder opens as its own workspace with its own panel. Proposals are drafted from the client's own brief, contracts are reviewed in Word with tracked changes and comments, and a status panel lists what is outstanding. Deliverables are real `.docx`, `.pptx` and `.pdf` files written into the client's folder.

## Operations and support

An operations engineer's workspace holds logs and incident notes. The routine checks become workflows - is the service healthy, what changed since yesterday, write the incident summary - so each one runs the same way every time. The [experiment ledger](/docs/state-and-experiments) keeps the hypotheses and verdicts of an investigation, which is what a post-incident review needs and what a chat history never preserves. A claim attaches its evidence when it is made, and verification runs that evidence fail-closed.

## Writing and documentation

A manuscript or a docs folder. Editing passes are workflows; diagrams are drawn by `compose_image` and render identically every time; the report or deck is produced as a Word or PowerPoint file rather than markdown pasted somewhere. A workspace UI can be a simple checklist of chapters and their state, read from the workspace's durable state keys.

## A solo back office

Invoicing, expense reconciliation and renewals. The queue lives in the workspace UI panel, the routine steps live in workflows, and the history lives in the app database - so closing the laptop and reopening the folder picks up the same world. This is the case where the first commitment matters most: the structure carries the work, so a cheap model is enough.

## What does not fit

- Work that lives entirely in a browser SaaS with no local files.
- Several people editing one document at once. A window is one workspace and a workspace is one process, so the harness is one person, one directory.
- A workspace UI is C# compiled into the desktop and trusted the way the workspace's own code is. It belongs to a project you own, not to something a stranger handed you.

## Where the pieces are documented

- [Workflows](/docs/workflows): steps, sessions, the journal and resuming a run.
- [Workspace UI](/docs/workspace-ui): what `.ethang/ui/Main.cs` is and how the harness compiles it.
- [Workspace UI context](/docs/workspace-ui-context): every seam a UI is handed.
- [State and experiments](/docs/state-and-experiments): durable state, the ledger, claims and evidence.
- [Tool catalog](/docs/tools): every capability the model can call.
