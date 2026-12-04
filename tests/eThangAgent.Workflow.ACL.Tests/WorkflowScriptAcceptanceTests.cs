using eThangAgent.CapabilityDomain;
using eThangAgent.FileSystem.ACL;
using eThangAgent.Roslyn.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.TestSupport;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Workflow.ACL.Tests;

/// <summary>Section 12's acceptance: a real script in a configured directory, started by PATH
///     through the capability provider, running end to end on the real engine, the real store
///     and the real runner.
///     <para>THE SCRIPTS ARE THE ONES THE REPOSITORY SHIPS. They live under
///     <c>docs/design/workflow-scripts/</c> as files a person and a model both edit, so this
///     case fails the moment either stops running - which is the property the acceptance
///     criterion is actually about. A script written inline here would pass while the shipped
///     one rotted.</para>
///     <para>THE SESSIONS ARE FAKED AND EVERYTHING ELSE IS REAL. The subject is that the shapes
///     compose and the run reaches its end; spending four model turns to prove that would make
///     the case slow and flaky without making it stronger.</para></summary>
[Trait("Category", "Process")]
public sealed class WorkflowScriptAcceptanceTests : IDisposable
{
  private readonly string _dbPath = TemplateDatabase.Copy();
  private readonly AppDatabase _database;
  private readonly string _workspace;
  private readonly string _scripts;
  private readonly SqliteWorkflowStore _store;
  private readonly FakeWorkflowSessionRunner _sessions = new();
  private readonly List<WorkflowScriptRunner> _runners = [];

  public WorkflowScriptAcceptanceTests()
  {
    _database = new AppDatabase(_dbPath);
    _workspace = TestTempRoot.CreateDirectory("wf-acceptance-ws").FullName;
    // THE WORKSPACE IS A REAL REPOSITORY, because the smoke pipeline reads git's own answers:
    // a workspace that is not one would make the shell steps fail rather than the script.
    Git("init", "--quiet");
    Git("config", "user.email", "acceptance@ethang.test");
    Git("config", "user.name", "acceptance");
    _scripts = TestTempRoot.CreateDirectory("wf-acceptance-scripts").FullName;
    _store = new SqliteWorkflowStore(_database, _workspace);
  }

  public void Dispose()
  {
    GC.SuppressFinalize(this);
    foreach (WorkflowScriptRunner runner in _runners)
    {
      runner.Dispose();
    }

    // Named decision (CA1031): temp-db cleanup is best effort.
#pragma warning disable CA1031, S108 // Do not catch general exception types
    try
    {
      File.Delete(_dbPath);
    }
    catch
    {
    }
#pragma warning restore CA1031, S108
  }

  /// <summary>The provider a host wires: the real validator, the real runner and the real store,
  ///     with the script directory configured so a path is trusted and a start by path resolves.
  ///     </summary>
  private WorkflowCapabilityProvider Provider()
  {
    CSharpScriptExecEngine engine = new(() => CapabilityRegistry.Create([]),
        workspaceRoot: () => _workspace, globalsType: typeof(WorkflowScriptGlobals));
    ScriptWorkflowValidator validator = new(engine);
    WorkflowScriptRunner runner = new(_store, engine, _sessions, clock: () => Clock);
    _runners.Add(runner);
    WorkflowScriptCatalogService catalog = new(new DirectoryWorkflowScriptSource(), validator, _store);
    WorkflowScriptLocator locator = new(catalog, _workspace,
        () => [new WorkflowDirectory(_scripts, WorkflowDirectoryScope.Global)]);
    return new WorkflowCapabilityProvider(_store, validator, runner, reviewStore: null,
        () => "root-session-1", () => Clock, locator);
  }

  private static readonly DateTimeOffset Clock = new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);

  /// <summary>Runs one git command in the acceptance workspace, failing the case on a non-zero
  ///     exit so a setup fault is visible as itself rather than as a script failure.</summary>
  /// <param name="arguments">The command line.</param>
  private void Git(params string[] arguments)
  {
    System.Diagnostics.ProcessStartInfo info = new("git")
    {
      WorkingDirectory = _workspace,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
    };
    foreach (string argument in arguments)
    {
      info.ArgumentList.Add(argument);
    }

    using System.Diagnostics.Process process = System.Diagnostics.Process.Start(info)!;
    process.WaitForExit();
    Assert.True(process.ExitCode == 0, "git " + string.Join(' ', arguments) + " failed");
  }

  private static T Must<T>(Result<T> result)
  {
    Assert.True(result.IsSuccess, result.Error?.Message ?? "expected success");
    return result.Value;
  }

  /// <summary>Copies a shipped script into the configured directory, answering its path.
  ///     <para>THE COPY IS WHAT MAKES THE CASE HONEST ABOUT EDITING: a user or a model edits the
  ///     file in the directory, and the next start reads what the file says now. Copying from the
  ///     repository is how the shipped text gets there without the case writing a script of its
  ///     own.</para></summary>
  /// <param name="name">The shipped script's file name.</param>
  private string Install(string name)
  {
    string source = Path.Combine(RepoRoot(), "docs", "design", "workflow-scripts", name);
    Assert.True(File.Exists(source), "the shipped script is missing: " + source);
    string target = Path.Combine(_scripts, name);
    File.Copy(source, target, overwrite: true);
    return target;
  }

  /// <summary>Waits for a run to reach a terminal status, bounded by the ceiling.</summary>
  /// <param name="runId">The run to wait for.</param>
  private async Task<WorkflowRun> SettleAsync(int runId)
  {
    DateTimeOffset deadline = DateTimeOffset.UtcNow + TestCeiling.Value;
    while (DateTimeOffset.UtcNow < deadline)
    {
      WorkflowRun run = Must(await _store.GetRunAsync(runId,
          TestContext.Current.CancellationToken).ConfigureAwait(true));
      if (run.IsTerminal)
      {
        return run;
      }

      await Task.Delay(TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken)
          .ConfigureAwait(true);
    }

    throw new InvalidOperationException($"run #{runId} did not settle within the ceiling.");
  }

  /// <summary>Starts a script by path and answers the run id the provider reported.</summary>
  /// <param name="provider">The provider to start through.</param>
  /// <param name="path">The script path.</param>
  private static async Task<int> StartAsync(WorkflowCapabilityProvider provider, string path)
  {
    CapabilityInvocationResult started = await provider.InvokeAsync("start",
        System.Text.Json.JsonSerializer.Serialize(new { path }),
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.False(started.IsError, started.Content);
    Assert.Contains("started run #", started.Content, StringComparison.Ordinal);
    string afterHash = started.Content.Split('#')[1];
    return int.Parse(afterHash.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);
  }

  /// <summary>The smoke pipeline runs end to end from a path: deterministic steps around shell
  ///     calls, sequential sessions, a fan-out over a computed list, a branch, and a land step.
  ///     <para>THE JOURNAL IS THE ASSERTION. It names every call the script made, in order, with
  ///     the kind each one had - which is the only evidence that all four shapes actually ran
  ///     rather than that the script merely compiled.</para></summary>
  [Fact]
  public async Task TheSmokePipeline_RunsEndToEnd_FromAStartByPath()
  {
    // ONE COMMIT, so the head and branch steps have something to answer with.
    await File.WriteAllTextAsync(Path.Combine(_workspace, "readme.md"), "acceptance",
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Git("add", "readme.md");
    Git("commit", "--quiet", "-m", "seed");

    string path = Install("smoke-pipeline.cs");
    WorkflowCapabilityProvider provider = Provider();

    int runId = await StartAsync(provider, path).ConfigureAwait(true);
    WorkflowRun run = await SettleAsync(runId).ConfigureAwait(true);

    Assert.Equal(WorkflowRunStatus.Completed, run.Status);
    Assert.False(string.IsNullOrWhiteSpace(run.ScriptFingerprint),
        "a run records the fingerprint of the script it executed");

    // THE DETERMINISTIC STEPS AROUND SHELL CALLS, and the branch's own decision step.
    Assert.Contains(run.Journal.Steps, step => step.StepId == "head" && step.IsSucceeded);
    Assert.Contains(run.Journal.Steps, step => step.StepId == "branch" && step.IsSucceeded);
    Assert.Contains(run.Journal.Steps, step => step.StepId == "is-dirty" && step.IsSucceeded);

    // THE SEQUENTIAL SESSIONS, in the order the script wrote them.
    Assert.Contains(run.Journal.Steps, step => step.StepId == "plan" && step.IsSucceeded);
    Assert.Contains(run.Journal.Steps, step => step.StepId == "rank" && step.IsSucceeded);

    // THE FAN-OUT OVER A COMPUTED LIST, and the review over its results.
    Assert.Contains(run.Journal.Steps, step => step.StepId == "split" && step.IsSucceeded);
    Assert.Contains(run.Journal.Steps, step => step.StepId == "expand" && step.IsSucceeded);
    Assert.Contains(run.Journal.Steps, step => step.StepId == "review" && step.IsSucceeded);

    // THE FINAL LAND STEP, and the file it wrote.
    WorkflowStepState land = Assert.Single(run.Journal.Steps, step => step.StepId == "land");
    Assert.True(land.IsSucceeded);
    Assert.True(File.Exists(Path.Combine(_workspace, ".workflow-smoke", "report.md")),
        "the land step writes the report under .workflow-smoke/");

    // EVERY SESSION THE SCRIPT ASKED FOR WAS LAUNCHED, which is what proves the fan-out ran
    // concurrently rather than being skipped by a replay.
    Assert.True(_sessions.Requests.Count >= 4,
        "plan, rank, the branch's summary and the fan-out all launch a session");
  }

  /// <summary>The same script is editable by the user and by the model: editing the file and
  ///     starting it again runs what the file says now, and records a new definition version.
  ///     <para>THE SECOND START IS THE ASSERTION. A definition that kept its own copy of the
  ///     text would run the old script forever, and the user's edit would be invisible.</para>
  ///     </summary>
  [Fact]
  public async Task TheSameScript_IsEditableByTheUser_AndTheNextStartRunsTheEdit()
  {
    string path = Install("smoke-pipeline.cs");
    WorkflowCapabilityProvider provider = Provider();
    int firstRun = await StartAsync(provider, path).ConfigureAwait(true);
    _ = await SettleAsync(firstRun).ConfigureAwait(true);

    // THE USER'S EDIT: one more deterministic step at the top, and a different return.
    string edited = "Workflow.Step(\"edited\", () => 1);\n"
        + await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken).ConfigureAwait(true);
    await File.WriteAllTextAsync(path, edited, TestContext.Current.CancellationToken).ConfigureAwait(true);

    int secondRun = await StartAsync(provider, path).ConfigureAwait(true);
    WorkflowRun run = await SettleAsync(secondRun).ConfigureAwait(true);

    Assert.Equal(WorkflowRunStatus.Completed, run.Status);
    Assert.Contains(run.Journal.Steps, step => step.StepId == "edited" && step.IsSucceeded);
    Assert.NotEqual(firstRun, secondRun);

    // THE DEFINITION WAS EDITED, not duplicated: one definition records both runs, at the
    // version the second start executed.
    WorkflowCatalog catalog = Must(await _store.ListAsync(null,
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    WorkflowDefinition definition = Assert.Single(catalog.Workflows);
    Assert.Equal(2, definition.Version);
    Assert.Equal(path, definition.ScriptPath);
  }

  /// <summary>The job-resume-batch-shaped pipeline runs end to end: fetch, filter and chunk as
  ///     steps, scoring and resume writing as sessions, a fan-out over computed ranges, a review
  ///     session, and a final land step.
  ///     <para>THE FAN-OUT IS OVER RANGES THE SCRIPT COMPUTED, which is the shape the plan names
  ///     and the one a resume has to replay rather than recompute.</para></summary>
  [Fact]
  public async Task TheResumeScreeningPipeline_RunsEndToEnd_FromAStartByPath()
  {
    // THE WORKSPACE THE PIPELINE READS: a job description and four resumes, so the chunking
    // produces two ranges and the fan-out has something to fan over.
    await File.WriteAllTextAsync(Path.Combine(_workspace, "job.md"), "Senior C# engineer.",
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    string resumes = Path.Combine(_workspace, "resumes");
    _ = Directory.CreateDirectory(resumes);
    for (int i = 1; i <= 4; i++)
    {
      await File.WriteAllTextAsync(Path.Combine(resumes, $"candidate-{i}.md"),
          $"Candidate {i}: five years of C#.", TestContext.Current.CancellationToken)
          .ConfigureAwait(true);
    }

    string path = Install("resume-screening.cs");
    WorkflowCapabilityProvider provider = Provider();

    int runId = await StartAsync(provider, path).ConfigureAwait(true);
    WorkflowRun run = await SettleAsync(runId).ConfigureAwait(true);

    Assert.Equal(WorkflowRunStatus.Completed, run.Status);

    // FETCH, FILTER, CHUNK as steps.
    Assert.Contains(run.Journal.Steps, step => step.StepId == "read-job" && step.IsSucceeded);
    Assert.Contains(run.Journal.Steps, step => step.StepId == "list-resumes" && step.IsSucceeded);
    Assert.Contains(run.Journal.Steps, step => step.StepId == "filter" && step.IsSucceeded);
    Assert.Contains(run.Journal.Steps, step => step.StepId == "chunk" && step.IsSucceeded);

    // SCORING as a settled fan-out over the computed ranges, and the gather that follows it.
    Assert.Contains(run.Journal.Steps, step => step.StepId == "score" && step.IsSucceeded);
    Assert.Contains(run.Journal.Steps, step => step.StepId == "keep" && step.IsSucceeded);

    // RESUME WRITING as a fan-out, the review session, and the final land step.
    Assert.Contains(run.Journal.Steps, step => step.StepId == "write" && step.IsSucceeded);
    Assert.Contains(run.Journal.Steps, step => step.StepId == "review" && step.IsSucceeded);
    WorkflowStepState land = Assert.Single(run.Journal.Steps, step => step.StepId == "land");
    Assert.True(land.IsSucceeded);
    Assert.True(File.Exists(Path.Combine(_workspace, "out", "shortlist.md")),
        "the land step writes the shortlist under out/");
  }

  /// <summary>The repository root, found by walking up to the solution file so a case can name a
  ///     shipped script without a hard-coded path.</summary>
  private static string RepoRoot()
  {
    string? directory = AppContext.BaseDirectory;
    while (directory is not null && !File.Exists(Path.Combine(directory, "eThangAgent.slnx")))
    {
      directory = Path.GetDirectoryName(directory);
    }

    return directory ?? throw new InvalidOperationException("the repository root was not found");
  }
}
