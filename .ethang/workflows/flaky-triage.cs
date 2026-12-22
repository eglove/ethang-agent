// Triage flaky tests
//
// Goal: find every test that went green on a retry and say whether the race is in the test or
// the code.
//
// Architecture: build, batch, composition and storage are steps; flaky parses the retry
// summary; triage is a parallel fan-out of sessions; gather is one session.

var build = Workflow.Step("build", () =>
{
    var built = Shell("dotnet", "build", "eThangAgent.slnx", "--nologo");
    if (built.ExitCode != 0)
    {
        throw new InvalidOperationException("dotnet build failed: " + built.Stdout.Substring(Math.Max(0, built.Stdout.Length - 2000)));
    }
    return true;
});

var cores = Environment.ProcessorCount.ToString();
var batch = Workflow.Step("batch", () => Shell("dotnet", "test", "--solution", "eThangAgent.Batch.slnf",
    "--no-build", "--max-parallel-test-modules", cores, "--retry-failed-tests", "2",
    "--output", "Minimal").Stdout);
var composition = Workflow.Step("composition", () => Shell("dotnet", "test",
    "--project", "tests/eThangAgent.Composition.Tests", "--no-build", "--retry-failed-tests", "2",
    "--output", "Minimal").Stdout);
var storage = Workflow.Step("storage", () => Shell("dotnet", "test",
    "--project", "tests/eThangAgent.Storage.ACL.Tests", "--no-build", "--retry-failed-tests", "2",
    "--output", "Minimal").Stdout);

var flaky = Workflow.Step("flaky", () =>
{
    var lines = new List<string>();
    foreach (var output in new[] { batch, composition, storage })
    {
        foreach (var line in output.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Contains("->", StringComparison.Ordinal) && trimmed.Contains("attempts", StringComparison.Ordinal))
            {
                lines.Add(trimmed);
            }
        }
    }
    return lines;
});
if (flaky.Count == 0)
{
    return "No test went green on a retry; the suite is deterministic on this run.";
}

var findings = Workflow.Parallel<string, string>("triage", flaky,
    (failure, index) => Task.FromResult(Workflow.Agent(
        "triage-" + index,
        "This test changed outcome across retries. Read the test and the code it exercises,"
            + " find the race, and name the file and the shared state that races. Do not edit"
            + " anything.\n\n" + failure)),
    maxConcurrency: 3);

return Workflow.Agent("gather",
    "Group these flaky-test findings by cause and name the fix for each group:\n"
        + string.Join("\n---\n", findings));
