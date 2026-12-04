// Smoke pipeline
// Goal: exercise every shape a workflow has - deterministic steps around shell calls, sequential
//       sessions, a fan-out over a computed list, and a branch - and prove the run reaches its end.
// Architecture: three shell steps, two sequential sessions, one fan-out, one branch, one land step.
// Tech Stack: C#, the harness's own exec engine.
// Spec: docs/design/2026-12-01-workflow-api-csharp.md section 12.
//
// Global Constraints: every file it writes lands under .workflow-smoke/; no network access; the
//        report is markdown with one bullet per item, in the order the fan-out returned them.

// THE SCRIPT'S WORLD IS Workspace, which is the global every workflow script sees. Reading it
// directly is safe because it is a constant for the run - unlike the clock or a file's contents,
// which is what the determinism rule is about.
string root = Workspace;

// DETERMINISTIC STEPS AROUND SHELL CALLS: each one records its output, so a resume replays the
// value rather than spawning the command again.
var head = Workflow.Step("head", () => Shell("git", "rev-parse", "--short", "HEAD").Stdout.Trim());
var status = Workflow.Step("status", () => Shell("git", "status", "--porcelain").Stdout.Trim());
var branch = Workflow.Step("branch", () => Shell("git", "rev-parse", "--abbrev-ref", "HEAD").Stdout.Trim());

Workflow.Log("at " + head + " on " + branch + " in " + root);

// A BRANCH: the decision is read INSIDE a step, so a resume takes the same branch.
var dirty = Workflow.Step("is-dirty", () => status.Length > 0);
if (dirty)
{
    var summary = Workflow.Agent("summarize-dirty",
        "The working tree at " + head + " has uncommitted changes:\n\n" + status
        + "\n\nSummarize in three bullets what these changes appear to be. Be concrete.");
    Workflow.Step("note-dirty", () =>
    {
        string directory = Path.Combine(root, ".workflow-smoke");
        _ = Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "dirty.md"), summary);
        return summary.Length;
    });
}
else
{
    Workflow.Log("the tree is clean; nothing to summarize");
}

// SEQUENTIAL SESSIONS: the second reads the first's report, which is the whole point of the
// order being explicit.
var plan = Workflow.Agent("plan",
    "You are looking at commit " + head + " of a C# repository at " + root
    + ". Propose three small, independent improvements to it as a numbered list. One line each.");
var ranked = Workflow.Agent("rank",
    "Here is a list of proposed improvements:\n\n" + plan
    + "\n\nRank them by value per unit of effort, most valuable first. Return only the ranked list.");

// A FAN-OUT OVER A COMPUTED LIST: the items come from a step, not from the script's own literal,
// so a resume replays the same list rather than recomputing it.
var items = Workflow.Step("split", () => ranked
    .Split('\n')
    .Select(line => line.Trim())
    .Where(line => line.Length > 0)
    .Take(3)
    .ToList());

if (items.Count == 0)
{
    Workflow.Fail("the ranking session returned nothing to work on; see the run's journal.");
}

var findings = Workflow.Parallel<string, string>("expand", items,
    (item, index) => Task.FromResult(Workflow.Agent("expand-" + index,
        "Write one short paragraph explaining this proposed improvement and what it would change:"
        + "\n\n" + item)),
    maxConcurrency: 2);

// A REVIEW SESSION over everything the fan-out produced.
var review = Workflow.Agent("review",
    "Here are " + findings.Count + " proposed improvements to commit " + head
    + ", each with an explanation:\n\n" + string.Join("\n---\n", findings)
    + "\n\nWrite a short markdown report: one bullet per improvement, in this order, and one"
    + " closing sentence on which to do first.");

// A FINAL LAND STEP: deterministic, and the last thing the run does.
var written = Workflow.Step("land", () =>
{
    string directory = Path.Combine(root, ".workflow-smoke");
    _ = Directory.CreateDirectory(directory);
    string path = Path.Combine(directory, "report.md");
    File.WriteAllText(path, review);
    return path;
});

return written;
