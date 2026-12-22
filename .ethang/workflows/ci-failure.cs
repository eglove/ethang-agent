// Resolve a CI failure
//
// Goal: watch the CI run for the current commit, diagnose every failed job in its own
// session, apply the fixes, push, and watch the new run.
//
// Architecture: head, run, watch, logs, push and rerun are steps; diagnose is a parallel
// fan-out of sessions; fix is one session; the second watch is a step.

using System.Threading;

string Settle(string id, CancellationToken ct)
{
    var deadline = DateTime.UtcNow.AddMinutes(90);
    while (true)
    {
        var view = Shell("gh", "run", "view", id, "--json", "status,conclusion",
            "--template", "{{.status}} {{.conclusion}}");
        if (view.ExitCode != 0)
        {
            throw new InvalidOperationException("gh run view " + id + " failed: " + view.Stderr.Trim());
        }
        var parts = view.Stdout.Trim().Split(' ');
        if (parts.Length > 0 && parts[0] == "completed")
        {
            return parts.Length > 1 ? parts[1] : "";
        }
        if (DateTime.UtcNow > deadline)
        {
            throw new TimeoutException("CI run " + id + " did not settle within 90 minutes.");
        }
        Task.Delay(TimeSpan.FromSeconds(20), ct).GetAwaiter().GetResult();
    }
}

var head = Workflow.Step("head", () =>
{
    var rev = Shell("git", "rev-parse", "HEAD");
    if (rev.ExitCode != 0)
    {
        throw new InvalidOperationException("git rev-parse HEAD failed: " + rev.Stderr.Trim());
    }
    return rev.Stdout.Trim();
});

var runId = Workflow.Step("run", () =>
    Shell("gh", "run", "list", "--commit", head, "--workflow", "ci.yml", "--limit", "1",
        "--json", "databaseId", "--jq", ".[0].databaseId").Stdout.Trim());
if (runId.Length == 0)
{
    Workflow.Fail("no CI run exists for " + head + "; push the commit and start again.");
}

var conclusion = Workflow.Step("watch", ct => Settle(runId, ct));
if (conclusion == "success")
{
    return "CI passed for " + head + "; there is nothing to resolve.";
}

var failures = Workflow.Step("logs", () =>
{
    var logs = Shell("gh", "run", "view", runId, "--log-failed");
    if (logs.ExitCode != 0)
    {
        throw new InvalidOperationException("gh run view --log-failed failed: " + logs.Stderr.Trim());
    }
    var byJob = new Dictionary<string, List<string>>();
    foreach (var line in logs.Stdout.Split('\n'))
    {
        var parts = line.Split('\t', 4);
        if (parts.Length < 4)
        {
            continue;
        }
        if (!byJob.TryGetValue(parts[0], out var jobLines))
        {
            jobLines = new List<string>();
            byJob[parts[0]] = jobLines;
        }
        jobLines.Add(parts[3]);
    }
    var blocks = new List<string>();
    foreach (var pair in byJob)
    {
        var text = string.Join("\n", pair.Value);
        if (text.Length > 12000)
        {
            text = text.Substring(text.Length - 12000);
        }
        blocks.Add(pair.Key + "\n" + text);
    }
    return blocks;
});
if (failures.Count == 0)
{
    Workflow.Fail("the run settled as " + conclusion + " with no failed job logs; nothing to diagnose.");
}

var diagnoses = Workflow.Parallel<string, string>("diagnose", failures,
    (failure, index) => Task.FromResult(Workflow.Agent(
        "diagnose-" + index,
        "A CI job failed. Read its log, find the cause, and name the file and the test or step"
            + " that failed. Do not edit anything.\n\n" + failure)),
    maxConcurrency: 3);

var fixReport = Workflow.Agent("fix",
    "Apply the fixes these CI diagnoses call for. Run the fast test loop, then commit the"
        + " change with a conventional commit message. Report what you changed and the commit"
        + " sha.\n\n" + string.Join("\n---\n", diagnoses));

var pushed = Workflow.Step("push", () =>
{
    var status = Shell("git", "status", "--porcelain");
    if (status.Stdout.Trim().Length != 0)
    {
        throw new InvalidOperationException("the fix session left uncommitted changes: " + status.Stdout.Trim());
    }
    var next = Shell("git", "rev-parse", "HEAD").Stdout.Trim();
    if (next == head)
    {
        throw new InvalidOperationException("no new commit was made; nothing to push.");
    }
    var push = Shell("git", "push");
    if (push.ExitCode != 0)
    {
        throw new InvalidOperationException("git push failed: " + push.Stderr.Trim());
    }
    return next;
});

var rerun = Workflow.Step("rerun", async ct =>
{
    for (var attempt = 0; attempt < 30; attempt++)
    {
        var found = Shell("gh", "run", "list", "--commit", pushed, "--workflow", "ci.yml",
            "--limit", "1", "--json", "databaseId", "--jq", ".[0].databaseId").Stdout.Trim();
        if (found.Length > 0)
        {
            return found;
        }
        await Task.Delay(TimeSpan.FromSeconds(10), ct);
    }
    throw new TimeoutException("no CI run appeared for " + pushed + " within five minutes.");
});

var final = Workflow.Step("watch-again", ct => Settle(rerun, ct));
return "CI for " + pushed + " settled as " + final + ".\n\n" + fixReport;
