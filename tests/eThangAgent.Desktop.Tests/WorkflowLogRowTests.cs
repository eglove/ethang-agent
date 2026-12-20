using eThangAgent.Desktop.ViewModels;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>One line of a run's log, as the Workflows tab draws it: the label column names the
///     step the line is about, and the text says what happened to it.
///     <para>THE LABEL IS THE STEP'S NAME, NOT THE HARNESS'S WORD FOR THE BOUNDARY. A reader
///     scanning a log is looking for which step moved; StepStarted and StepSucceeded say nothing
///     about that and are the enum's own names leaked into the pane.</para></summary>
public sealed class WorkflowLogRowTests
{
  private static WorkflowLogRowViewModel Row(WorkflowRunLogKind kind, string text,
      string? stepId = null) =>
      WorkflowLogRowViewModel.For(
          WorkflowRunLogEntry.Checked(DateTimeOffset.UnixEpoch, kind, text, stepId));

  /// <summary>A step line names the step, and its text says what happened.</summary>
  [Fact]
  public void AStepLine_NamesTheStep_AndSaysWhatHappened()
  {
    WorkflowLogRowViewModel started = Row(WorkflowRunLogKind.StepStarted, "started.",
        "score-chunk-588");
    WorkflowLogRowViewModel done = Row(WorkflowRunLogKind.StepSucceeded, "scored 4 rows",
        "score-chunk-588");

    Assert.Equal("score-chunk-588", started.Label);
    Assert.Equal("started.", started.Text);
    Assert.Equal("score-chunk-588", done.Label);
    Assert.Equal("succeeded \u00B7 scored 4 rows", done.Text);
  }

  /// <summary>The publisher's placeholder for a step with no detail is not repeated as if it
  ///     were a detail.</summary>
  [Fact]
  public void AStepWithNoDetail_SaysOnlyWhatHappened()
  {
    Assert.Equal("succeeded.", Row(WorkflowRunLogKind.StepSucceeded, "succeeded.", "fetch").Text);
    Assert.Equal("failed.", Row(WorkflowRunLogKind.StepFailed, "failed.", "fetch").Text);
    Assert.Equal("failed \u00B7 the shell exited 1",
        Row(WorkflowRunLogKind.StepFailed, "the shell exited 1", "fetch").Text);
  }

  /// <summary>A script message is labelled as one, and a run-level line carries no label
  ///     because its text already names the run.</summary>
  [Fact]
  public void AMessage_AndARunLevelLine_CarryTheirOwnLabels()
  {
    WorkflowLogRowViewModel message = Row(WorkflowRunLogKind.Message, "feed captured: 20 results");
    WorkflowLogRowViewModel run = Row(WorkflowRunLogKind.RunStarted, "run started.");

    Assert.Equal("log", message.Label);
    Assert.Equal("feed captured: 20 results", message.Text);
    Assert.True(message.IsMessage);
    Assert.Equal(string.Empty, run.Label);
    Assert.Equal("run started.", run.Text);
  }

  /// <summary>No label is the enum's own name, for any kind of line: the harness's vocabulary
  ///     never reaches the pane.</summary>
  [Fact]
  public void NoLabel_IsTheEnumsOwnName()
  {
    foreach (WorkflowRunLogKind kind in WorkflowRunLogKinds.All)
    {
      WorkflowLogRowViewModel row = Row(kind, "a line", "fetch");
      Assert.NotEqual(kind.ToString(), row.Label);
      Assert.DoesNotContain(kind.ToString(), row.Text, StringComparison.Ordinal);
    }
  }
}
