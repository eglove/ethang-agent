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
