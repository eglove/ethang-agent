using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>A run's log, against a real SQLite file: the lines a run reported as it advanced,
///     kept after the process that wrote them is gone.
///     <para>THIS IS THE DEFECT THE LOG EXISTS FOR. A workflow writes progress lines about twenty
///     times a run, and before this table existed they reached nothing: a run could be watched
///     while it executed and then leave no readable trace of what it said. The cases below pin
///     the three facts a reader depends on - the lines are stored, they keep their order, and a
///     step that re-runs contributes a second line rather than overwriting the first.</para>
///     </summary>
public sealed class SqliteWorkflowRunLogTests : IDisposable
{
  private const string Workspace = "C:\\ws\\alpha";
  private const string Source = "var first = Workflow.Step(\"first\", () => 1);\nreturn first;\n";

  private readonly string _dbPath = TemplateDatabase.Copy();
  private readonly AppDatabase _database;
  private readonly SqliteWorkflowStore _store;

  public SqliteWorkflowRunLogTests()
  {
    _database = new AppDatabase(_dbPath);
    _store = new SqliteWorkflowStore(_database, Workspace);
  }

  public void Dispose()
  {
    GC.SuppressFinalize(this);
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

  /// <summary>A line the script wrote survives the process that wrote it: this is the whole
  ///     point of storing it rather than publishing it and moving on.</summary>
  [Fact]
  public async Task ALoggedMessage_IsReadBack_AfterTheWrite()
  {
    int runId = await NewRunAsync();
    WorkflowRunLogEntry line = WorkflowRunLogEntry.Checked(
        DateTimeOffset.UnixEpoch, WorkflowRunLogKind.Message, "feed captured: 20 results", null);

    _ = Must(await _store.AppendRunLogAsync(runId, line, TestContext.Current.CancellationToken));
    IReadOnlyList<WorkflowRunLogEntry> read = Must(await _store.ReadRunLogAsync(runId,
        TestContext.Current.CancellationToken));

    WorkflowRunLogEntry only = Assert.Single(read);
    Assert.Equal("feed captured: 20 results", only.Text);
    Assert.Equal(WorkflowRunLogKind.Message, only.Kind);
    Assert.Equal(DateTimeOffset.UnixEpoch, only.At);
    Assert.False(only.IsFailure);
  }

  /// <summary>The lines keep the order they were written in, including two written in the same
  ///     instant: a reader watching a run reads a sequence, and a timestamp alone cannot promise
  ///     one.</summary>
  [Fact]
  public async Task TheLines_KeepTheOrderTheyWereWrittenIn()
  {
    int runId = await NewRunAsync();
    DateTimeOffset same = DateTimeOffset.UnixEpoch;
    string[] said = ["first", "second", "third"];
    foreach (string text in said)
    {
      _ = Must(await _store.AppendRunLogAsync(runId,
          WorkflowRunLogEntry.Checked(same, WorkflowRunLogKind.Message, text, null),
          TestContext.Current.CancellationToken));
    }

    IReadOnlyList<WorkflowRunLogEntry> read = Must(await _store.ReadRunLogAsync(runId,
        TestContext.Current.CancellationToken));

    Assert.Equal(said, read.Select(entry => entry.Text));
  }

  /// <summary>A step that re-runs on a resume contributes a SECOND line: the log is what a
  ///     person reads, so it keeps every attempt rather than showing only where the step stands
  ///     now. The journal is the record that replaces, and it is a different table for this
  ///     reason.</summary>
  [Fact]
  public async Task AStepThatReruns_AppendsASecondLine_RatherThanReplacingTheFirst()
  {
    int runId = await NewRunAsync();
    _ = Must(await _store.AppendRunLogAsync(runId,
        WorkflowRunLogEntry.Checked(DateTimeOffset.UnixEpoch, WorkflowRunLogKind.StepFailed,
            "attempt one failed", "score-0"), TestContext.Current.CancellationToken));
    _ = Must(await _store.AppendRunLogAsync(runId,
        WorkflowRunLogEntry.Checked(DateTimeOffset.UnixEpoch, WorkflowRunLogKind.StepSucceeded,
            "attempt two succeeded", "score-0"), TestContext.Current.CancellationToken));

    IReadOnlyList<WorkflowRunLogEntry> read = Must(await _store.ReadRunLogAsync(runId,
        TestContext.Current.CancellationToken));

    Assert.Equal(2, read.Count);
    Assert.Equal("score-0", read[0].StepId);
    Assert.True(read[0].IsFailure, "a failed attempt must still read as a failure");
    Assert.False(read[1].IsFailure);
  }

  /// <summary>A line for a run that does not exist is refused rather than silently stored
  ///     against nothing.</summary>
  [Fact]
  public async Task ALineForAnUnknownRun_IsRefused()
  {
    Result<WorkflowRunLogEntry> refused = await _store.AppendRunLogAsync(4242,
        WorkflowRunLogEntry.Checked(DateTimeOffset.UnixEpoch, WorkflowRunLogKind.Message,
            "orphan", null), TestContext.Current.CancellationToken);

    Assert.False(refused.IsSuccess);
    Assert.Equal("RunNotFound", refused.Error.Code);
  }

  /// <summary>A run that has written nothing answers an empty log rather than a failure: 'this
  ///     run has said nothing yet' and 'this run does not exist' are different facts, and only
  ///     the second is an error.</summary>
  [Fact]
  public async Task AQuietRun_AnswersAnEmptyLog()
  {
    int runId = await NewRunAsync();

    IReadOnlyList<WorkflowRunLogEntry> read = Must(await _store.ReadRunLogAsync(runId,
        TestContext.Current.CancellationToken));

    Assert.Empty(read);
  }

  /// <summary>One run's log is its own: a second run's lines never appear in the first's.
  ///     </summary>
  [Fact]
  public async Task ARunsLog_HoldsOnlyThatRunsLines()
  {
    int first = await NewRunAsync();
    int second = await NewRunAsync();
    _ = Must(await _store.AppendRunLogAsync(first,
        WorkflowRunLogEntry.Checked(DateTimeOffset.UnixEpoch, WorkflowRunLogKind.Message,
            "the first run said this", null), TestContext.Current.CancellationToken));
    _ = Must(await _store.AppendRunLogAsync(second,
        WorkflowRunLogEntry.Checked(DateTimeOffset.UnixEpoch, WorkflowRunLogKind.Message,
            "the second run said this", null), TestContext.Current.CancellationToken));

    IReadOnlyList<WorkflowRunLogEntry> read = Must(await _store.ReadRunLogAsync(first,
        TestContext.Current.CancellationToken));

    Assert.Equal("the first run said this", Assert.Single(read).Text);
  }

  /// <summary>A definition and a Pending run of it, which is what a log line is appended to.
  ///     </summary>
  private async Task<int> NewRunAsync()
  {
    WorkflowDefinition created = Must(await _store.CreateAsync(
        WorkflowDefinition.New("deliver", Source, "a workflow", null, null, DateTimeOffset.UtcNow),
        TestContext.Current.CancellationToken).ConfigureAwait(false));
    WorkflowRun run = Must(await _store.CreateRunAsync(
        WorkflowRun.New(created.Id, created.Version, "session-1"),
        TestContext.Current.CancellationToken).ConfigureAwait(false));
    return run.Id;
  }

  private static T Must<T>(Result<T> result)
  {
    Assert.True(result.IsSuccess, result.Error?.Message ?? "expected success");
    return result.Value;
  }
}
