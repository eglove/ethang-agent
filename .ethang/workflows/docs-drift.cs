// Check the docs against the code
//
// Goal: name every documentation page that describes behaviour the commits since the last
// release changed.
//
// Architecture: last-tag, changed and pages are steps; review is a parallel fan-out of
// sessions, one per changed source area; gather is one session.

var previous = Workflow.Step("last-tag", () =>
{
    var tags = Shell("git", "tag", "--sort=-v:refname").Stdout
        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Trim())
        .Where(line => line.Length > 0)
        .ToList();
    return tags.Count > 0 ? tags[0] : "";
});

var changed = Workflow.Step("changed", () =>
{
    var output = previous.Length == 0
        ? Shell("git", "ls-files", "src").Stdout
        : Shell("git", "diff", "--name-only", previous + "..HEAD").Stdout;
    return output
        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Trim())
        .Where(line => line.StartsWith("src/", StringComparison.Ordinal))
        .ToList();
});
if (changed.Count == 0)
{
    return "No source file changed" + (previous.Length == 0 ? "." : " since " + previous + ".");
}

var pages = Workflow.Step("pages", () =>
    Directory.EnumerateFiles(Path.Combine(Workspace, "site", "content"), "*.md")
        .Select(path => Path.GetFileName(path))
        .OrderBy(name => name, StringComparer.Ordinal)
        .ToList());

var areas = Workflow.Step("areas", () =>
{
    var byArea = new Dictionary<string, List<string>>();
    foreach (var file in changed)
    {
        var parts = file.Split('/');
        var area = parts.Length > 1 ? parts[1] : file;
        if (!byArea.TryGetValue(area, out var files))
        {
            files = new List<string>();
            byArea[area] = files;
        }
        files.Add(file);
    }
    return byArea
        .Select(pair => pair.Key + "\n" + string.Join("\n", pair.Value))
        .ToList();
});

var pageList = string.Join(", ", pages);
var findings = Workflow.Parallel<string, string>("review", areas,
    (area, index) => Task.FromResult(Workflow.Agent(
        "review-" + index,
        "These source files changed" + (previous.Length == 0 ? "" : " since " + previous) + ":\n"
            + area + "\n\nThe documentation pages are: " + pageList + ".\n"
            + "Read the pages that describe this area and name each one whose text is now wrong"
            + " or missing. Quote the stale sentence and say what it should say. Do not edit"
            + " anything.")),
    maxConcurrency: 3);

return Workflow.Agent("gather",
    "Consolidate these documentation findings into one list of pages to update, each with"
        + " the stale sentence and the correction:\n" + string.Join("\n---\n", findings));
