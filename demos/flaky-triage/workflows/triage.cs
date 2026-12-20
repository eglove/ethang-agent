// Flaky-test triage
//
// Goal: find the cause of every failing test and report one verdict per failure.

var run = Workflow.Step("run", () => Shell("dotnet", "test", "tests").Stdout);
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
