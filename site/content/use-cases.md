---
title: Use cases
summary: The jobs people point the harness at, and the workflows and panels that fit them.
group: Guide
order: "09"
---

Most work that suits eThang Agent has the same shape: a folder on your machine, a job that comes back, and an answer someone will want to check later. You point the harness at the folder, and what it learns and does stays with the folder rather than in a chat that scrolls away.

Three pieces carry that shape, and every use case below combines them: a [workflow](/docs/workflows) for the steps that repeat, a [workspace UI](/docs/workspace-ui) for the panel you want to look at, and [durable state](/docs/state-and-experiments) for the record.

![A workspace: the folder carries the UI and the procedures, the window shows them, the app database keeps the state and the history](/images/use-cases/workspace-anatomy.png)

| You want | Reach for |
| --- | --- |
| A job that runs the same way every time | A workflow |
| A panel over the project's own data | A workspace UI |
| An answer someone can check later | State keys and the experiment ledger |
| A document as the deliverable | The `docx`, `pdf` and `pptx` tools |
| A diagram that renders the same every time | `compose_image` |

## Maintaining a codebase

The maintainer of a repository has the folder already, and the jobs that repeat are release cuts, dependency bumps and sweeping one change across many files. A workflow makes each of them a procedure with a journal: when a step fails, the cause is fixed and the run resumes without redoing the steps that already succeeded.

![The cut-release workflow: fetch, changelog, bump, tag and publish, with the journal showing a failure at tag and the completed steps answered from the record](/images/use-cases/release-workflow.png)

```csharp
// Cut release
//
// Goal: write the changelog for the current version and tag the commit.
// Architecture: branch, log and version as steps; changelog as a session; land and tag as steps.

var branch = Workflow.Step("branch", () =>
    Shell("git", "rev-parse", "--abbrev-ref", "HEAD").Stdout.Trim());
if (branch != "main")
{
    Workflow.Fail("releases are cut from main; this checkout is on " + branch + ".");
}

var log = Workflow.Step("log", () => Shell("git", "log", "--oneline", "-20").Stdout);
var version = Workflow.Step("version", () =>
    File.ReadAllText(Path.Combine(Workspace, "VERSION")).Trim());

var changelog = Workflow.Agent("changelog",
    "Write the changelog for v" + version + " from these commits:\n" + log);

Workflow.Step("land", () =>
{
    File.WriteAllText(Path.Combine(Workspace, "CHANGELOG.md"), changelog);
    return "CHANGELOG.md";
});

var tagged = Workflow.Step("tag", () => Shell("git", "tag", "v" + version).ExitCode == 0);
if (!tagged)
{
    Workflow.Fail("git tag v" + version + " failed; fix the cause and resume.");
}
return "v" + version;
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

![Flaky-test triage: run suite and collect failures as steps, one agent session per failure, a gather session and a step that records verdicts in the ledger](/images/use-cases/triage-workflow.png)

```csharp
// Flaky-test triage
//
// Goal: find the cause of every failing test and report one verdict per failure.

var run = Workflow.Step("run", () => Shell("dotnet", "test", "eThangAgent.slnx").Stdout);
var failures = Workflow.Step("failures", () => run
    .Split('\n')
    .Where(line => line.Contains("failed"))
    .Select(line => line.Trim())
    .ToList());
if (failures.Count == 0)
{
    Workflow.Fail("the suite passed; there is nothing to triage.");
}

var findings = Workflow.Parallel<string, string>("triage", failures,
    (failure, index) => Task.FromResult(Workflow.Agent(
        "triage-" + index,
        "Find the cause of this failure and say whether it is a race in the test"
            + " or a defect in the code:\n" + failure)),
    maxConcurrency: 3);

return Workflow.Agent("gather",
    "Group these findings by cause:\n" + string.Join("\n---\n", findings));
```

`Parallel` fails the run on the first item that fails. When one failure should not sink the others, `ParallelSettled` records each item's failure as that item's outcome, and the run completes with one outcome per failure.

## Analyst and due diligence

An analyst's workspace is a folder of filings, reports and papers. The harness reads them with the `pdf` and `docx` tools, and the answers cite the file and the page they came from.

![A question about capital expenditure answered from annual-report.pdf, with a citation that opens the file in the Files tab at page 12](/images/use-cases/document-answer.png)

Extracting the same fields from many documents is a workflow: one session per document, a concurrency ceiling, and a gather step that reconciles the results into a table. A citation is a workspace-relative link, so a reviewer clicks through to the source instead of trusting the summary.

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
