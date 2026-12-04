// Resume screening batch
// Goal: score every resume against a job description and write the ranked shortlist.
// Architecture: fetch, filter and chunk as steps; scoring and resume writing as sessions; a
//               fan-out over computed ranges; one review session; a final land step.
// Tech Stack: C#, the harness's own exec engine.
// Spec: docs/design/2026-12-01-workflow-api-csharp.md section 12 - the same KIND of work as
//       job-resume-batch, not the real pipeline.
//
// Global Constraints: nothing is written outside out/; no network access; the shortlist is
//        markdown with one bullet per candidate, ranked by score, highest first.

// ---- fetch ---------------------------------------------------------------

var job = Workflow.Step("read-job", () =>
{
    string path = Path.Combine(Workspace, "job.md");
    return File.Exists(path)
        ? File.ReadAllText(path)
        : "Senior C# engineer. Distributed systems, SQLite, Roslyn. Five years minimum.";
});

var resumes = Workflow.Step("list-resumes", () =>
{
    string directory = Path.Combine(Workspace, "resumes");
    return Directory.Exists(directory)
        ? Directory.GetFiles(directory, "*.md")
        : [];
});

if (resumes.Length == 0)
{
    Workflow.Fail("no resumes under resumes/; there is nothing to score.");
}

Workflow.Log("scoring " + resumes.Length + " resume(s)");

// ---- filter --------------------------------------------------------------

// A cheap deterministic pass: a resume with no text cannot be scored by a session either, and
// spending a turn on an empty file is the one waste a filter can remove for free.
var readable = Workflow.Step("filter", () => resumes
    .Where(path => new FileInfo(path).Length > 0)
    .OrderBy(path => path, StringComparer.Ordinal)
    .ToList());

if (readable.Count == 0)
{
    Workflow.Fail("every resume under resumes/ is empty; there is nothing to score.");
}

// ---- chunk ---------------------------------------------------------------

// THE FAN-OUT IS OVER COMPUTED RANGES, not over the files: a range is what a session can be
// handed as one prompt, and a range survives a resume as a recorded value.
const int PerBatch = 3;
var batches = Workflow.Step("chunk", () =>
{
    List<(int Index, int Start, int End)> ranges = [];
    for (int start = 0; start < readable.Count; start += PerBatch)
    {
        ranges.Add((ranges.Count, start, Math.Min(start + PerBatch, readable.Count)));
    }

    return ranges;
});

// ---- score ---------------------------------------------------------------

// ParallelSettled, not Parallel: one unreadable batch is a batch to report, not a reason to
// abandon the candidates the other batches cover.
var scored = Workflow.ParallelSettled<(int Index, int Start, int End), string>("score", batches,
    (batch, _) => Task.FromResult(Workflow.Agent("score-" + batch.Index,
        "Score each of these resumes against the job description below."
        + "\n\nReturn one line per candidate, formatted exactly as:"
        + "\n  <file name> | <score 0-100> | <one sentence why>"
        + "\n\nJOB:\n" + job
        + "\n\nRESUMES:\n" + string.Join("\n---\n",
            readable.Skip(batch.Start).Take(batch.End - batch.Start)
                .Select(path => Path.GetFileName(path) + "\n" + File.ReadAllText(path))))),
    maxConcurrency: 2);

// ---- gather --------------------------------------------------------------

var kept = Workflow.Step("keep", () => scored
    .Where(outcome => outcome.IsSuccess)
    .Select(outcome => outcome.Value)
    .ToList());

if (kept.Count == 0)
{
    Workflow.Fail("every scoring batch failed; see the run's journal for each item's error.");
}

var failures = Workflow.Step("failures", () => scored
    .Where(outcome => !outcome.IsSuccess)
    .Select(outcome => outcome.Error)
    .ToList());

if (failures.Count > 0)
{
    Workflow.Log(failures.Count + " batch(es) failed and are reported, not scored");
}

// ---- write ---------------------------------------------------------------

// One session per surviving batch writes the per-candidate notes. This is where a resume would
// be rewritten, and it is judgment rather than computation, so it is a session.
var notes = Workflow.Parallel<string, string>("write", kept,
    (batch, index) => Task.FromResult(Workflow.Agent("write-" + index,
        "Turn these scores into one short paragraph per candidate, keeping the score."
        + "\n\nSCORES:\n" + batch)),
    maxConcurrency: 2);

// ---- review --------------------------------------------------------------

var review = Workflow.Agent("review",
    "Here are per-candidate notes for a shortlist against this job description."
    + "\n\nJOB:\n" + job
    + "\n\nNOTES:\n" + string.Join("\n---\n", notes)
    + "\n\nWrite the shortlist: markdown, one bullet per candidate, ranked by score highest"
    + " first, each bullet naming the candidate and its score. Add one closing sentence on the"
    + " strongest match and why.");

// ---- land ----------------------------------------------------------------

var written = Workflow.Step("land", () =>
{
    string directory = Path.Combine(Workspace, "out");
    _ = Directory.CreateDirectory(directory);
    string path = Path.Combine(directory, "shortlist.md");
    File.WriteAllText(path, review);
    return path;
});

return written;
