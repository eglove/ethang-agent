using eThangAgent.CapabilityDomain;
using eThangAgent.Roslyn.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Workflow.ACL.Tests;

/// <summary>Proves the whole increment end to end: a real C# script, compiled by the harness's own
///     exec engine, calls <c>Workflow</c> and is replayed from its journal on a second run.
///     <para>THIS IS THE TEST THE UNIT CASES CANNOT GIVE. Every other replay test drives the
///     engine directly, so they would all pass over a surface a script could not actually
///     compile against - a missing member, a wrong globals type, an overload that does not
///     resolve. Here the script is text, the engine compiles it, and the journal is what the
///     second run reads.</para></summary>
public class WorkflowScriptExecutionTests
{
  private const string Script = """
      var first = Workflow.Step("first", () => 21);
      var second = Workflow.Step("second", () => first * 2);
      Workflow.Log("first is " + first);
      var results = Workflow.Parallel<int, int>("fan", [1, 2, 3],
          (item, index) => Task.FromResult(item * 10), 2);
      return second + results[2];
      """;

  [Fact]
  public async Task ARealScript_CallsWorkflow_AndTheSecondRunReplaysItsJournal()
  {
    Harness harness = new();

    ExecRunResult first = await harness.RunAsync(Script);
    Assert.Empty(first.ErrorLines);
    Assert.Equal("72", first.Output.Trim());
    Assert.Equal(2, harness.StepsRun);

    // THE SECOND RUN IS THE RESUME. Every step is already recorded, so no body runs and the
    // answer comes from the journal - which is only true if the recorded values round-trip.
    Harness resumed = harness.Resume();
    ExecRunResult second = await resumed.RunAsync(Script);
    Assert.Empty(second.ErrorLines);
    Assert.Equal("72", second.Output.Trim());
    Assert.Equal(0, resumed.StepsRun);
  }

  [Fact]
  public async Task AWorkflowScript_SeesWorkflow_AndAnExecProgramDoesNot()
  {
    Harness harness = new();
    const string Calling = "return Workflow.Step(\"one\", () => 1);";

    // THE WORKFLOW GLOBALS CARRY Workflow, so the text compiles and runs.
    ExecRunResult ran = await harness.RunAsync(Calling);
    Assert.Empty(ran.ErrorLines);

    // THE EXEC TOOL'S GLOBALS CARRY NONE, so the same text must not compile at all.
    ExecRunResult refused = await Harness.RunAsExecAsync(Calling);
    Assert.NotEmpty(refused.ErrorLines);
    Assert.Contains(refused.ErrorLines, line =>
        line.Contains("Workflow", StringComparison.Ordinal));
  }

  /// <summary>One run's script surface: the real exec engine over the workflow globals, and a
  ///     journal that survives into the resumed harness.</summary>
  private sealed class Harness
  {
    private readonly JournalStore _store = new();
    private readonly CountingCallContext? _context;

    public Harness() => _context = new CountingCallContext(this, _store);

    private Harness(Harness previous)
    {
      _store = previous._store;
      _context = new CountingCallContext(this, _store);
    }

    public int StepsRun { get; private set; }

    public Harness Resume() => new(this);

    /// <summary>Compiles and runs <paramref name="script"/> through the workflow globals, which is
    ///     exactly what the runner will do.</summary>
    /// <param name="script">The script text.</param>
    public Task<ExecRunResult> RunAsync(string script)
    {
      CSharpScriptExecEngine engine = new(() => CapabilityRegistry.Create([]),
          workspaceRoot: () => AppContext.BaseDirectory,
          globals: context => new WorkflowScriptGlobals(context.Registry, context.Workspace,
              context.Temp, _context!, shellToken: CancellationToken.None));
      return engine.ExecuteAsync(new ExecProgram(script), TestContext.Current.CancellationToken);
    }

    /// <summary>Compiles and runs <paramref name="script"/> through the PLAIN exec globals, which
    ///     is the exec tool's surface and carries no <c>Workflow</c>.</summary>
    /// <param name="script">The script text.</param>
    public static Task<ExecRunResult> RunAsExecAsync(string script)
    {
      CSharpScriptExecEngine engine = new(() => CapabilityRegistry.Create([]),
          workspaceRoot: () => AppContext.BaseDirectory);
      return engine.ExecuteAsync(new ExecProgram(script), TestContext.Current.CancellationToken);
    }

    /// <summary>Counts the step bodies that actually ran, so a replay that re-ran them is visible.
    ///     </summary>
    private sealed class CountingCallContext(Harness harness, JournalStore store)
        : IWorkflowCallContext
    {
      private readonly WorkflowReplayEngine _engine =
          new(1, store.Journal, store, new FakeWorkflowSessionRunner(), null, null,
              () => DateTimeOffset.UnixEpoch);

      public Task<object?> StepAsync(string stepId, Func<Task<object?>> body, CancellationToken ct) =>
          _engine.StepAsync(stepId, () =>
          {
            harness.StepsRun++;
            return body();
          }, ct);

      public Task<string> AgentAsync(string stepId, string prompt, string? label, string? model,
          CancellationToken ct) => _engine.AgentAsync(stepId, prompt, label, model, ct);

      public Task<IReadOnlyList<TResult>> ParallelAsync<T, TResult>(string stepId,
          IEnumerable<T> items, Func<T, int, Task<TResult>> body, int maxConcurrency,
          CancellationToken ct) =>
          _engine.ParallelAsync(stepId, items, body, maxConcurrency, ct);

      public Task<IReadOnlyList<WorkflowItemOutcome<TResult>>> ParallelSettledAsync<T, TResult>(
          string stepId, IEnumerable<T> items, Func<T, int, Task<TResult>> body, int maxConcurrency,
          CancellationToken ct) =>
          _engine.ParallelSettledAsync(stepId, items, body, maxConcurrency, ct);

      public T Value<T>(string stepId) => _engine.Value<T>(stepId);

      public void Log(string message) => _engine.Log(message);

      public void Fail(string reason) => _engine.Fail(reason);
    }
  }

  /// <summary>An in-memory journal, so the test observes replay rather than the database.</summary>
  private sealed class JournalStore : IWorkflowStore
  {
    public WorkflowJournal Journal { get; private set; } = WorkflowJournal.Empty;

    public Task<Result<WorkflowStepState>> RecordStepAsync(int runId, WorkflowStepState recorded,
        CancellationToken ct = default)
    {
      Journal = Journal.Record(recorded);
      return Task.FromResult(Result.Success(recorded));
    }

    public Task<Result<WorkflowJournal>> ReadJournalAsync(int runId, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(Journal));

    public Task<Result<WorkflowRunLogEntry>> AppendRunLogAsync(int runId, WorkflowRunLogEntry entry,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<IReadOnlyList<WorkflowRunLogEntry>>> ReadRunLogAsync(int runId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<WorkflowRunLogEntry>>([]));

    public Task<Result<WorkflowDefinition>> CreateAsync(WorkflowDefinition draft,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowDefinition>> GetAsync(int id, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<WorkflowCatalog>> ListAsync(WorkflowRunStatus? status,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowDefinition>> UpdateAsync(WorkflowDefinition workflow,
        int expectedVersion, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<bool>> DeleteAsync(int id, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<WorkflowRun>> CreateRunAsync(WorkflowRun run, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<WorkflowRun>> GetRunAsync(int id, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<IReadOnlyList<WorkflowRun>>> ListRunsAsync(int workflowId,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<IReadOnlyList<WorkflowRun>>> ListOpenRunsAsync(
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowRun>> UpdateRunAsync(WorkflowRun run, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<WorkflowNodeState>> RecordNodeAsync(int runId, WorkflowNodeState node,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<IReadOnlyList<WorkflowNodeState>>> ListNodeStatesAsync(int runId,
        CancellationToken ct = default) => throw new NotSupportedException();
  }
}
