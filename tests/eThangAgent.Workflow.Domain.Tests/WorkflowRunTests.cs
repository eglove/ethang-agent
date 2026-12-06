namespace eThangAgent.WorkflowDomain.Tests;

public class WorkflowRunTests
{
  private static readonly DateTimeOffset Now = new(2026, 12, 3, 20, 4, 36, TimeSpan.Zero);

  [Fact]
  public void New_IsPending_AndCarriesTheDefinitionVersion()
  {
    WorkflowRun run = WorkflowRun.New(1, 2, "session-1");
    Assert.Equal(WorkflowRunStatus.Pending, run.Status);
    Assert.Equal(2, run.DefinitionVersion);
    Assert.Null(run.StartedAt);
    Assert.Null(run.EndedAt);
    Assert.Equal("session-1", run.SessionId);
    Assert.Empty(run.Nodes);
    Assert.Equal(0, run.Id);
  }

  [Fact]
  public void New_WithADefinitionVersionBelowOne_IsRefusedNamingTheValue()
  {
    WorkflowInputException refusal = Assert.Throws<WorkflowInputException>(
        () => WorkflowRun.New(1, 0, null));
    Assert.Contains("0", refusal.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Start_MovesToRunning_AndStampsTheStart()
  {
    WorkflowRun run = WorkflowRun.New(1, 1, null).Start(Now);
    Assert.Equal(WorkflowRunStatus.Running, run.Status);
    Assert.Equal(Now, run.StartedAt);
  }

  [Fact]
  public void Start_Twice_IsRefused()
  {
    WorkflowRun started = WorkflowRun.New(1, 1, null).Start(Now);
    _ = Assert.Throws<WorkflowInputException>(() => started.Start(Now.AddMinutes(1)));
  }

  [Fact]
  public void AStatusThatEndsTheRun_StampsTheEnd()
  {
    WorkflowRun run = WorkflowRun.New(1, 1, null).Start(Now)
        .SetStatus(WorkflowRunStatus.Completed, Now.AddMinutes(5));
    Assert.Equal(WorkflowRunStatus.Completed, run.Status);
    Assert.Equal(Now.AddMinutes(5), run.EndedAt);
    Assert.True(run.HasEnded);
    Assert.False(run.CanResume);
  }

  [Fact]
  public void AStatusThatLeavesTheRunOpen_LeavesTheEndUnset()
  {
    WorkflowRun run = WorkflowRun.New(1, 1, null).Start(Now)
        .SetStatus(WorkflowRunStatus.Paused, Now.AddMinutes(5));
    Assert.Equal(WorkflowRunStatus.Paused, run.Status);
    Assert.Null(run.EndedAt);
    Assert.True(run.CanResume);
  }

  /// <summary>A failed run is resumable, and a finished one is too: a run is a record of attempts,
  ///     not a state machine, so moving it back to Running is how it is continued.</summary>
  [Fact]
  public void AFailedRun_IsResumable_AndMovingItToRunningClearsTheEnd()
  {
    WorkflowRun failed = WorkflowRun.New(1, 1, null).Start(Now)
        .SetStatus(WorkflowRunStatus.Failed, Now.AddMinutes(5));
    Assert.True(failed.CanResume);

    WorkflowRun resumed = failed.SetStatus(WorkflowRunStatus.Running, Now.AddMinutes(6));
    Assert.Equal(WorkflowRunStatus.Running, resumed.Status);
    Assert.Null(resumed.EndedAt);
  }

  [Fact]
  public void ACompletedRun_MovesBackToRunning_ForAScriptThatGrewAStep()
  {
    WorkflowRun done = WorkflowRun.New(1, 1, null).Start(Now)
        .SetStatus(WorkflowRunStatus.Completed, Now.AddMinutes(5));
    WorkflowRun resumed = done.SetStatus(WorkflowRunStatus.Running, Now.AddMinutes(6));
    Assert.Equal(WorkflowRunStatus.Running, resumed.Status);
    Assert.Null(resumed.EndedAt);
  }

  [Fact]
  public void AnUndefinedStatus_IsRefusedNamingTheValue()
  {
    WorkflowRun run = WorkflowRun.New(1, 1, null).Start(Now);
    WorkflowInputException refusal = Assert.Throws<WorkflowInputException>(
        () => run.SetStatus((WorkflowRunStatus)99, Now));
    Assert.Contains("99", refusal.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void WithNode_ReplacesTheStateForTheSameActionId()
  {
    WorkflowRun run = WorkflowRun.New(1, 1, null)
        .WithNode(WorkflowNodeState.Checked("write", WorkflowNodeStatus.Running, Now, null, null))
        .WithNode(WorkflowNodeState.Checked("write", WorkflowNodeStatus.Succeeded, Now, Now, "done"));
    WorkflowNodeState state = Assert.Single(run.Nodes);
    Assert.Equal("write", state.ActionId);
    Assert.Equal(WorkflowNodeStatus.Succeeded, state.Status);
    Assert.Equal("done", state.Detail);
  }

  [Fact]
  public void WithNode_KeepsDistinctActionIds()
  {
    WorkflowRun run = WorkflowRun.New(1, 1, null)
        .WithNode(WorkflowNodeState.Unreached("a"))
        .WithNode(WorkflowNodeState.Unreached("b"));
    Assert.Equal(2, run.Nodes.Count);
  }

  [Fact]
  public void Unreached_IsPending_AndNotSettled()
  {
    WorkflowNodeState state = WorkflowNodeState.Unreached("a");
    Assert.Equal(WorkflowNodeStatus.Pending, state.Status);
    Assert.False(state.IsSettled);
  }

  [Theory]
  [InlineData(WorkflowNodeStatus.Succeeded)]
  [InlineData(WorkflowNodeStatus.Failed)]
  [InlineData(WorkflowNodeStatus.Skipped)]
  public void SucceededFailedAndSkipped_AreSettled(WorkflowNodeStatus status)
  {
    WorkflowNodeState state = WorkflowNodeState.Checked("a", status, Now, Now, null);
    Assert.True(state.IsSettled);
  }

  [Fact]
  public void ANodeState_WithABlankActionId_IsRefusedNamingTheField()
  {
    WorkflowInputException refusal = Assert.Throws<WorkflowInputException>(
        () => WorkflowNodeState.Unreached("  "));
    Assert.Contains("action id", refusal.Message, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public void ANodeState_WithAnUndefinedStatus_IsRefusedNamingTheValue()
  {
    WorkflowInputException refusal = Assert.Throws<WorkflowInputException>(
        () => WorkflowNodeState.Checked("a", (WorkflowNodeStatus)77, Now, null, null));
    Assert.Contains("77", refusal.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void ASessionOutcome_WithABlankSessionId_IsRefusedNamingTheField()
  {
    WorkflowInputException refusal = Assert.Throws<WorkflowInputException>(
        () => WorkflowSessionOutcome.Of("  ", WorkflowNodeStatus.Succeeded, null));
    Assert.Contains("session id", refusal.Message, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public void ASessionOutcome_CarriesTheReportAsTheNodesOutput()
  {
    WorkflowSessionOutcome outcome = WorkflowSessionOutcome.Of("s1", WorkflowNodeStatus.Succeeded, "wrote it");
    Assert.True(outcome.IsSuccess);
    Assert.Equal("wrote it", outcome.Report);
  }
}
