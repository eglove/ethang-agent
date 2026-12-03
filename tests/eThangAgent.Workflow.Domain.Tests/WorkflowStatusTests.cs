namespace eThangAgent.WorkflowDomain.Tests;

public class WorkflowStatusTests
{
  [Fact]
  public void ARunStatus_IsExactlyTheSixValues()
  {
    string[] expected = ["Pending", "Running", "Paused", "Completed", "Failed", "Cancelled"];
    Assert.Equal(expected, Enum.GetNames<WorkflowRunStatus>());
    Assert.Equal(6, WorkflowRunStatuses.All.Count);
  }

  [Fact]
  public void ANodeStatus_IsExactlyTheFiveValues()
  {
    string[] expected = ["Pending", "Running", "Succeeded", "Failed", "Skipped"];
    Assert.Equal(expected, Enum.GetNames<WorkflowNodeStatus>());
    Assert.Equal(5, WorkflowNodeStatuses.All.Count);
  }

  [Theory]
  [InlineData(WorkflowRunStatus.Completed)]
  [InlineData(WorkflowRunStatus.Failed)]
  [InlineData(WorkflowRunStatus.Cancelled)]
  public void CompletedFailedAndCancelled_AreTerminal(WorkflowRunStatus status)
  {
    Assert.True(WorkflowRunStatuses.IsTerminal(status));
    Assert.True(WorkflowRunStatuses.IsDefined(status));
  }

  [Theory]
  [InlineData(WorkflowRunStatus.Pending)]
  [InlineData(WorkflowRunStatus.Running)]
  [InlineData(WorkflowRunStatus.Paused)]
  public void PendingRunningAndPaused_AreNotTerminal(WorkflowRunStatus status) =>
      Assert.False(WorkflowRunStatuses.IsTerminal(status));

  [Fact]
  public void AnUndefinedRunStatus_IsRefusedNamingTheValue()
  {
    WorkflowInputException refusal = Assert.Throws<WorkflowInputException>(
        () => WorkflowRunStatuses.Require((WorkflowRunStatus)42));
    Assert.Contains("42", refusal.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void AnUndefinedNodeStatus_IsRefusedNamingTheValue()
  {
    WorkflowInputException refusal = Assert.Throws<WorkflowInputException>(
        () => WorkflowNodeStatuses.Require((WorkflowNodeStatus)42));
    Assert.Contains("42", refusal.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void EveryDefinedStatus_IsAccepted()
  {
    foreach (WorkflowRunStatus status in WorkflowRunStatuses.All)
    {
      Assert.Equal(status, WorkflowRunStatuses.Require(status));
    }

    foreach (WorkflowNodeStatus status in WorkflowNodeStatuses.All)
    {
      Assert.Equal(status, WorkflowNodeStatuses.Require(status));
    }
  }
}
