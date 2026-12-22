// Cut a release
//
// Goal: gate the commit on CI and MegaLinter, draft the release notes, tag the version in
// Directory.Build.props, push the tag, and watch the Release workflow settle.
//
// Architecture: version, tag-exists, gate, previous-tag, log and tag are steps; notes is one
// session; release-run waits for the tag's Release run.

using System.Text.RegularExpressions;
using System.Threading;

string Settle(string id, CancellationToken ct)
{
    var deadline = DateTime.UtcNow.AddMinutes(30);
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
            throw new TimeoutException("release run " + id + " did not settle within 30 minutes.");
        }
        Task.Delay(TimeSpan.FromSeconds(20), ct).GetAwaiter().GetResult();
    }
}

var version = Workflow.Step("version", () =>
{
    var props = File.ReadAllText(Path.Combine(Workspace, "Directory.Build.props"));
    var match = Regex.Match(props, "<Version>([^<]+)</Version>");
    if (!match.Success)
    {
        throw new InvalidOperationException("Directory.Build.props carries no <Version> element.");
    }
    return match.Groups[1].Value.Trim();
});

var tag = "v" + version;
var existing = Workflow.Step("tag-exists", () => Shell("git", "tag", "--list", tag).Stdout.Trim());
if (existing.Length > 0)
{
    Workflow.Fail(tag + " is already tagged; bump <Version> in Directory.Build.props and push before cutting the next release.");
}

var head = Workflow.Step("gate", () =>
{
    var sha = Shell("git", "rev-parse", "HEAD").Stdout.Trim();
    var missing = new List<string>();
    foreach (var workflow in new[] { "ci.yml", "mega-linter.yml" })
    {
        var run = Shell("gh", "run", "list", "--commit", sha, "--workflow", workflow, "--limit", "1",
            "--json", "status,conclusion",
            "--template", "{{range .}}{{.status}} {{.conclusion}}{{end}}").Stdout.Trim();
        if (run != "completed success")
        {
            missing.Add(workflow + ": " + (run.Length == 0 ? "no run for " + sha : run));
        }
    }
    if (missing.Count > 0)
    {
        throw new InvalidOperationException("the commit has not passed both gates: " + string.Join("; ", missing));
    }
    return sha;
});

var previous = Workflow.Step("previous-tag", () =>
{
    var tags = Shell("git", "tag", "--sort=-v:refname").Stdout
        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Trim())
        .Where(line => line.Length > 0 && line != tag)
        .ToList();
    return tags.Count > 0 ? tags[0] : "";
});

var log = Workflow.Step("log", () => previous.Length == 0
    ? Shell("git", "log", "--oneline", "-40").Stdout
    : Shell("git", "log", previous + "..HEAD", "--oneline").Stdout);

var notes = Workflow.Agent("notes",
    "Draft release notes for " + tag + " from these commits"
        + (previous.Length == 0 ? "" : " since " + previous) + ". Group them under Features,"
        + " Fixes and Other, and write one line per user-visible change.\n\n" + log);

var tagged = Workflow.Step("tag", () =>
{
    var status = Shell("git", "status", "--porcelain");
    if (status.Stdout.Trim().Length != 0)
    {
        throw new InvalidOperationException("the working tree is not clean: " + status.Stdout.Trim());
    }
    var create = Shell("git", "tag", "-a", tag, "-m", tag);
    if (create.ExitCode != 0)
    {
        throw new InvalidOperationException("git tag failed: " + create.Stderr.Trim());
    }
    var push = Shell("git", "push", "origin", tag);
    if (push.ExitCode != 0)
    {
        throw new InvalidOperationException("git push of " + tag + " failed: " + push.Stderr.Trim());
    }
    return tag;
});

var released = Workflow.Step("release-run", async ct =>
{
    for (var attempt = 0; attempt < 30; attempt++)
    {
        var found = Shell("gh", "run", "list", "--workflow", "release.yml", "--commit", head,
            "--limit", "1", "--json", "databaseId", "--jq", ".[0].databaseId").Stdout.Trim();
        if (found.Length > 0)
        {
            return Settle(found, ct);
        }
        await Task.Delay(TimeSpan.FromSeconds(10), ct);
    }
    throw new TimeoutException("no Release run appeared for " + head + " within five minutes.");
});

return "Released " + tagged + " - the Release workflow settled as " + released + ".\n\n" + notes;
