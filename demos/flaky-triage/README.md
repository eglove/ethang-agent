# Flaky-test triage

A QA engineer's workspace: a test suite, the last run's report, and the workflow that
triages the failures.

## What is in here

- `workflows/triage.cs` - the workflow. Running the suite and collecting the failures are
  steps; each failure gets its own session through `Workflow.Parallel`; a gather session
  groups the findings by cause.
- `tests/`, `reports/` - the suite the workflow runs and the report it reads.

## Opening it

```
dotnet run --project tools/eThangAgent.Demos -- materialize demos/flaky-triage %TEMP%\flaky-triage
ethang-agent %TEMP%\flaky-triage
```

Materializing makes the directory a git repository and seeds one completed run of the
workflow, so the Workflows tab has a graph and a journal to show with no provider key.

## The screenshot the docs show

```
dotnet run --project tools/eThangAgent.Demos -- shot %TEMP%\flaky-triage site/public/images/use-cases/triage-workflow.png workflows 560
```
