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
  [InlineData(WorkflowRunStatus.Cancelled)]
  public void CompletedAndCancelled_HaveEnded(WorkflowRunStatus status)
  {
    Assert.True(WorkflowRunStatuses.HasEnded(status));
    Assert.True(WorkflowRunStatuses.IsDefined(status));
  }

  /// <summary>A failed run has not ended: its journal records what settled, so it is resumed
  ///     rather than left behind.</summary>
  /// <param name="status">The status to check.</param>
  [Theory]
  [InlineData(WorkflowRunStatus.Pending)]
  [InlineData(WorkflowRunStatus.Running)]
  [InlineData(WorkflowRunStatus.Paused)]
  [InlineData(WorkflowRunStatus.Failed)]
  public void PendingRunningPausedAndFailed_HaveNotEnded(WorkflowRunStatus status) =>
      Assert.False(WorkflowRunStatuses.HasEnded(status));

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

  /// <summary>A run status reads as one lowercase word, never the enum's own name.</summary>
  [Fact]
  public void ARunStatus_WordsItselfInPlainWords()
  {
    string[] expected = ["pending", "running", "paused", "completed", "failed", "cancelled"];
    string[] actual = [.. WorkflowRunStatuses.All.Select(WorkflowRunStatuses.Word)];
    Assert.Equal(expected, actual);
  }
}
