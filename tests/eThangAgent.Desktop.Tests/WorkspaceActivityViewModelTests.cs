using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Tests;

/// <summary>The rail's progress indicator: what it counts and what it says.</summary>
public sealed class WorkspaceActivityViewModelTests
{
  /// <summary>A refresh shows the counts the shell reports, and lights the indicator when
  ///     either kind of work is running.</summary>
  [Fact]
  public void Refresh_ShowsTheCountsTheShellReports()
  {
    WorkspaceActivityCounts counts = new(0, 0);
    WorkspaceActivityViewModel activity = new(() => counts, static action => action());
    Assert.False(activity.IsRunning);

    counts = new WorkspaceActivityCounts(2, 1);
    activity.Refresh();

    Assert.Equal(2, activity.AgentsRunning);
    Assert.Equal(1, activity.WorkflowsRunning);
    Assert.True(activity.IsRunning);
    Assert.True(activity.HasAgents);
    Assert.True(activity.HasWorkflows);
  }

  /// <summary>The counts are read, never accumulated: work that stopped is gone from the next
  ///     reading whatever the indicator was showing before.</summary>
  [Fact]
  public void Refresh_ReadsTheCountsFresh()
  {
    WorkspaceActivityCounts counts = new(3, 0);
    WorkspaceActivityViewModel activity = new(() => counts, static action => action());
    activity.Refresh();
    Assert.Equal(3, activity.AgentsRunning);

    counts = new WorkspaceActivityCounts(0, 0);
    activity.Refresh();

    Assert.Equal(0, activity.AgentsRunning);
    Assert.False(activity.IsRunning);
  }

  /// <summary>The hover names what is running, in words, and says so plainly when nothing is.
  ///     </summary>
  [Theory]
  [InlineData(0, 0, "Nothing running in this workspace")]
  [InlineData(1, 0, "1 agent running")]
  [InlineData(3, 0, "3 agents running")]
  [InlineData(0, 1, "1 workflow running")]
  [InlineData(0, 2, "2 workflows running")]
  [InlineData(2, 1, "2 agents running \u00B7 1 workflow running")]
  public void Tooltip_NamesWhatIsRunning(int agents, int workflows, string expected)
  {
    WorkspaceActivityViewModel activity = new(
        () => new WorkspaceActivityCounts(agents, workflows), static action => action());
    activity.Refresh();

    Assert.Equal(expected, activity.Tooltip);
  }

  /// <summary>The indicator is refreshed through the shell's marshal, so a count that moved on
  ///     a worker thread reaches the UI thread rather than the binding's own thread.</summary>
  [Fact]
  public void Refresh_RunsThroughTheShellsMarshal()
  {
    int marshalled = 0;
    WorkspaceActivityViewModel activity = new(() => new WorkspaceActivityCounts(1, 0), _ =>
    {
      marshalled++;
    });

    activity.Refresh();

    Assert.Equal(1, marshalled);
    Assert.False(activity.IsRunning, "nothing is applied until the marshal runs the read");
  }
}
