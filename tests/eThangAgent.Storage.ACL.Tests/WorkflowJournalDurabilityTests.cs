using System.Globalization;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>Proves the journal survives a process kill: every settled call is a row on disk, so a
///     reopened database answers the replay with the calls that had already settled.
///     <para>THE SUBJECT IS THE WRITE, NOT THE ENGINE. A journal that batched its rows until the
///     run ended would pass every in-memory replay test and lose the whole run to a kill, so this
///     test writes rows and reads them back through a NEW store over a NEW connection - which is
///     what a restarted process does.</para></summary>
public sealed class WorkflowJournalDurabilityTests : IDisposable
{
  private const string Workspace = "C:\\ws\\journal";

  private readonly string _dbPath = TemplateDatabase.Copy();
  private readonly AppDatabase _database;

  public WorkflowJournalDurabilityTests() => _database = new AppDatabase(_dbPath);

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

  [Fact]
  public async Task SettledCalls_SurviveAReopenedStore_AndReplayInOrder()
  {
    int runId = await SeedRunAsync();
    SqliteWorkflowStore first = new(_database, Workspace);
    _ = await RecordAsync(first, runId, "alpha", 1);
    _ = await RecordAsync(first, runId, "beta", 2);

    // A NEW STORE OVER A NEW CONNECTION is what a process that was killed and restarted has.
    WorkflowJournal journal = Must(await new SqliteWorkflowStore(_database, Workspace)
        .ReadJournalAsync(runId, TestContext.Current.CancellationToken));

    Assert.Equal(["alpha", "beta"], [.. journal.Steps.Select(step => step.StepId)]);
    Assert.True(journal.IsReplayable("alpha"));
    Assert.True(journal.IsReplayable("beta"));
    Assert.Equal("1", journal.Find("alpha")!.Value);
  }

  [Fact]
  public async Task AFailedCall_SurvivesAsFailed_SoItReExecutesOnResume()
  {
    int runId = await SeedRunAsync();
    SqliteWorkflowStore store = new(_database, Workspace);
    _ = await store.RecordStepAsync(runId, WorkflowStepState.Checked("alpha",
        WorkflowStepKind.Step, WorkflowNodeStatus.Failed, null, DateTimeOffset.UnixEpoch,
        DateTimeOffset.UnixEpoch, "the body threw"),
        TestContext.Current.CancellationToken);

    WorkflowJournal journal = Must(await new SqliteWorkflowStore(_database, Workspace)
        .ReadJournalAsync(runId, TestContext.Current.CancellationToken));

    Assert.False(journal.IsReplayable("alpha"));
    Assert.True(journal.Find("alpha")!.IsFailed);
    Assert.Equal("the body threw", journal.Find("alpha")!.Detail);
  }

  [Fact]
  public async Task ReRecordingACall_ReplacesItsRow_AndKeepsItsPlace()
  {
    int runId = await SeedRunAsync();
    SqliteWorkflowStore store = new(_database, Workspace);
    _ = await RecordAsync(store, runId, "alpha", 1);
    _ = await RecordAsync(store, runId, "beta", 2);
    _ = await RecordAsync(store, runId, "alpha", 99);

    WorkflowJournal journal = Must(await store.ReadJournalAsync(runId,
        TestContext.Current.CancellationToken));

    // ONE ROW FOR ONE CALL, still in the place the script first reached it.
    Assert.Equal(2, journal.Steps.Count);
    Assert.Equal("alpha", journal.Steps[0].StepId);
    Assert.Equal("99", journal.Steps[0].Value);
  }

  [Fact]
  public async Task RecordingACallForAnUnknownRun_IsRefused()
  {
    SqliteWorkflowStore store = new(_database, Workspace);
    Result<WorkflowStepState> refused = await store.RecordStepAsync(4242,
        WorkflowStepState.Checked("alpha", WorkflowStepKind.Step, WorkflowNodeStatus.Succeeded,
            "1", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null),
        TestContext.Current.CancellationToken);

    Assert.False(refused.IsSuccess);
    Assert.Equal("RunNotFound", refused.Error.Code);
  }

  private static Task<Result<WorkflowStepState>> RecordAsync(SqliteWorkflowStore store, int runId,
      string stepId, int value) =>
      store.RecordStepAsync(runId, WorkflowStepState.Checked(stepId, WorkflowStepKind.Step,
          WorkflowNodeStatus.Succeeded, value.ToString(CultureInfo.InvariantCulture),
          DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null),
          TestContext.Current.CancellationToken);

  private static T Must<T>(Result<T> result)
  {
    Assert.True(result.IsSuccess, result.Error?.Message ?? "expected success");
    return result.Value;
  }

  /// <summary>Seeds one definition and one run, which is what a journal row needs to exist.
  ///     </summary>
  private async Task<int> SeedRunAsync()
  {
    SqliteWorkflowStore store = new(_database, Workspace);
    WorkflowDefinition definition = Must(await store.CreateAsync(WorkflowDefinition.New("probe",
        "name: probe", null, null, null, DateTimeOffset.UnixEpoch),
        TestContext.Current.CancellationToken).ConfigureAwait(false));
    WorkflowRun run = Must(await store.CreateRunAsync(WorkflowRun.New(definition.Id, 1, null),
        TestContext.Current.CancellationToken).ConfigureAwait(false));
    return run.Id;
  }
}
