using eThangAgent.Desktop.ViewModels;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The Workflows view's graph is a READ-ONLY RENDERING of a run's journal.
///     <para>A SCRIPT DECLARES NO NODE LIST, so the only shape a graph can draw is the one a run
///     recorded. Every case here builds a journal and asserts what the graph makes of it - there
///     is nothing to declare ahead of the run.</para></summary>
public sealed class WorkflowGraphViewModelTests
{
  private static WorkflowStepState Step(string id, WorkflowNodeStatus status,
      WorkflowStepKind kind = WorkflowStepKind.Step, string? detail = null,
      DateTimeOffset? startedAt = null, DateTimeOffset? endedAt = null) =>
      WorkflowStepState.Checked(id, kind, status, null, startedAt, endedAt, detail);

  private static WorkflowJournal Journal(params WorkflowStepState[] steps) =>
      WorkflowJournal.Of(steps);

  /// <summary>A four-step linear run with step 2 in flight: four boxes, three edges, and the
  ///     running one marked.</summary>
  [Fact]
  public void AFourStepLinearRun_DrawsEveryStep_AndMarksTheRunningOne()
  {
    WorkflowJournal journal = Journal(
        Step("one", WorkflowNodeStatus.Succeeded),
        Step("two", WorkflowNodeStatus.Running),
        Step("three", WorkflowNodeStatus.Pending),
        Step("four", WorkflowNodeStatus.Pending));

    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(journal);

    Assert.Equal(4, graph.NodeCount);
    Assert.Equal(3, graph.EdgeCount);
    Assert.True(graph.Nodes[1].IsRunning, "the step in flight must be marked running");
    Assert.False(graph.Nodes[0].IsRunning);
    Assert.True(graph.Nodes[2].IsUnreached);
    Assert.Equal(["one -> two", "two -> three", "three -> four"],
        [.. graph.Edges.Select(edge => edge.Display)]);
  }

  /// <summary>A run that recorded nothing says why rather than rendering an empty canvas.
  ///     </summary>
  [Fact]
  public void AnEmptyJournal_SaysWhy_InsteadOfRenderingNothing()
  {
    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(WorkflowJournal.Empty);

    Assert.True(graph.IsEmpty);
    Assert.False(graph.HasNodes);
    Assert.NotNull(graph.Message);
    Assert.Contains("recorded no step", graph.Message, StringComparison.Ordinal);
  }

  /// <summary>A null journal is the same fact as an empty one, and must not throw.
  ///     </summary>
  [Fact]
  public void ANullJournal_IsEmptyRatherThanAFault()
  {
    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(null);

    Assert.True(graph.IsEmpty);
    Assert.NotNull(graph.Message);
  }

  /// <summary>A step's duration is its own two timestamps, so a settled step reports what it
  ///     took and a step still in flight reports nothing.
  ///     <para>A RUNNING STEP MUST NOT REPORT ZERO: zero reads as instantaneous rather than as
  ///     still running.</para></summary>
  [Fact]
  public void ASettledStep_ReportsItsDuration_AndARunningOneReportsNone()
  {
    DateTimeOffset start = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    WorkflowJournal journal = Journal(
        Step("done", WorkflowNodeStatus.Succeeded, startedAt: start,
            endedAt: start.AddSeconds(90)),
        Step("live", WorkflowNodeStatus.Running, startedAt: start));

    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(journal);

    Assert.Equal(TimeSpan.FromSeconds(90), graph.Nodes[0].Duration);
    Assert.Null(graph.Nodes[1].Duration);
    Assert.Contains("1 m 30 s", graph.Nodes[0].Subtitle, StringComparison.Ordinal);
  }

  /// <summary>A run waiting on a session names it, so a slow session does not read as a stuck
  ///     run.</summary>
  [Fact]
  public void ARunWaitingOnASession_NamesIt()
  {
    WorkflowJournal journal = Journal(
        Step("fetch", WorkflowNodeStatus.Succeeded),
        Step("score", WorkflowNodeStatus.Running, WorkflowStepKind.Agent));

    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(journal, "session-42");

    Assert.Equal("score", graph.Running?.ActionId);
    Assert.NotNull(graph.Waiting);
    Assert.Contains("session-42", graph.Waiting, StringComparison.Ordinal);
    Assert.Contains("score", graph.Waiting, StringComparison.Ordinal);
  }

  /// <summary>A run with nothing in flight waits for nothing, and says nothing.</summary>
  [Fact]
  public void ARunWithNothingInFlight_WaitsForNothing()
  {
    WorkflowJournal journal = Journal(Step("done", WorkflowNodeStatus.Succeeded));

    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(journal, "session-42");

    Assert.Null(graph.Running);
    Assert.Null(graph.Waiting);
  }

  /// <summary>A step's value preview is the recorded detail, which is what a reader scans for.
  ///     </summary>
  [Fact]
  public void AStep_CarriesItsValuePreview()
  {
    WorkflowJournal journal = Journal(
        Step("fetch", WorkflowNodeStatus.Succeeded, detail: "\"hello\""));

    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(journal);

    Assert.Equal("\"hello\"", graph.Nodes[0].Detail);
  }

  /// <summary>A failed step reads as failed, never as a step that merely finished.</summary>
  [Fact]
  public void AFailedStep_ReadsAsFailed()
  {
    WorkflowJournal journal = Journal(
        Step("boom", WorkflowNodeStatus.Failed, detail: "the shell exited 1"));

    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(journal);

    Assert.True(graph.Nodes[0].IsFailed);
    Assert.True(graph.Nodes[0].IsSettled);
    Assert.False(graph.Nodes[0].IsSucceeded);
  }

  /// <summary>The graph exposes no command that changes a step, an edge or a script.
  ///     </summary>
  [Fact]
  public void TheGraph_ExposesNoEditCommand()
  {
    Assert.DoesNotContain(typeof(WorkflowGraphViewModel).GetMethods(),
        method => method.Name.Contains("Edit", StringComparison.Ordinal)
            || method.Name.Contains("Set", StringComparison.Ordinal)
            || method.Name.Contains("Save", StringComparison.Ordinal));
  }

  /// <summary>A step is captioned by its id, which is the name the script gave it.</summary>
  [Fact]
  public void AStepIsCaptionedByItsStepId()
  {
    WorkflowJournal journal = Journal(Step("fetch", WorkflowNodeStatus.Succeeded));

    Assert.Equal("fetch", WorkflowGraphViewModel.For(journal).Nodes[0].DisplayName);
  }

  /// <summary>A step box says where the step stands and which workflow call recorded it in plain
  ///     words, never the enum's own name.</summary>
  [Fact]
  public void AStepBox_SaysWhereTheStepStands_InPlainWords()
  {
    WorkflowJournal journal = Journal(
        Step("done", WorkflowNodeStatus.Succeeded, WorkflowStepKind.Agent),
        Step("live", WorkflowNodeStatus.Running, WorkflowStepKind.Parallel),
        Step("boom", WorkflowNodeStatus.Failed, WorkflowStepKind.ParallelSettled),
        Step("passed", WorkflowNodeStatus.Skipped),
        Step("unreached", WorkflowNodeStatus.Pending));

    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(journal);

    Assert.Equal(["done", "running", "failed", "skipped", "not reached"],
        [.. graph.Nodes.Select(node => node.StatusText)]);
    Assert.Equal(["agent session", "parallel, stops at first failure",
        "parallel, per-item outcome", "step", "step"],
        [.. graph.Nodes.Select(node => node.KindWord)]);
  }

  /// <summary>A step the run deliberately passed and a step it never reached are two different
  ///     facts, and the view's two classes follow the two statuses rather than one flag.
  ///     </summary>
  [Fact]
  public void ASkippedStep_AndAnUnreachedOne_AreToldApart()
  {
    WorkflowJournal journal = Journal(
        Step("passed", WorkflowNodeStatus.Skipped),
        Step("unreached", WorkflowNodeStatus.Pending));

    WorkflowGraphViewModel graph = WorkflowGraphViewModel.For(journal);

    Assert.True(graph.Nodes[0].IsSkipped);
    Assert.False(graph.Nodes[0].IsUnreached);
    Assert.False(graph.Nodes[1].IsSkipped);
    Assert.True(graph.Nodes[1].IsUnreached);
  }
}
