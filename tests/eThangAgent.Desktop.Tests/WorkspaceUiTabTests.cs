using eThangAgent.Api;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;

namespace eThangAgent.Desktop.Tests;

/// <summary>The workspace's own UI as a tab in the strip.
///     <para>THE TAB EXISTS BECAUSE THE WORKSPACE AUTHORED ONE. A workspace with no
///     <c>.ethang/ui</c> carries no UI tab at all, so the strip never offers a page that
///     cannot load.</para></summary>
public sealed class WorkspaceUiTabTests
{
  // Named decision (CA2000): every view built here is handed to the workbench, which owns it
  // and disposes it - the same ownership transfer the fixture's own builders declare.
#pragma warning disable CA2000 // Ownership is transferred to the workbench.

  /// <summary>A workspace that authored a UI opens its strip on it.</summary>
  [Fact]
  public void Tabs_WhenTheWorkspaceHasAUi_PutsItFirst()
  {
    using WorkbenchViewModel workbench = Build(new WorkspaceUiViewModel(@"C:\work", Never));

    WorkspaceTabStripItem first = workbench.Tabs[0];
    Assert.Equal(WorkspaceView.Ui, first.View);
    Assert.Equal("UI", first.Title);
  }

  /// <summary>A workspace with no UI carries no UI tab, and the agent grid stays first.
  ///     </summary>
  [Fact]
  public void Tabs_WhenTheWorkspaceHasNoUi_CarriesNoUiTab()
  {
    using WorkbenchViewModel workbench = Build(null);

    Assert.DoesNotContain(workbench.Tabs, tab => tab.View == WorkspaceView.Ui);
    Assert.Equal(WorkspaceView.Agents, workbench.Tabs[0].View);
  }

  /// <summary>Selecting the UI tab is what starts its server, and only then.</summary>
  [Fact]
  public void Select_WhenTheUiTabIsChosen_StartsIt()
  {
    int started = 0;
    using WorkbenchViewModel workbench = Build(new WorkspaceUiViewModel(@"C:\work",
        _ =>
        {
          started++;
          return Task.FromResult(Result.Failure<WorkspaceUiServerHandle>(
              new DomainError("NotStarted", "a test starts no listener.")));
        }));

    Assert.Equal(0, started);
    workbench.Select(WorkspaceView.Ui);
    Assert.Equal(1, started);
  }

  /// <summary>Builds a strip over the seams a headless fixture has.</summary>
  /// <param name="ui">The workspace's UI, or null when it authored none.</param>
  /// <returns>The strip.</returns>
  private static WorkbenchViewModel Build(WorkspaceUiViewModel? ui) =>
      new(
          new WorkflowsViewViewModel(new TestFixtures.FakeWorkflowStore(), signal: null,
              render => render()),
          new GitViewViewModel(@"C:\work", git: null, render => render()),
          new PullRequestPaneViewModel(@"C:\work", github: null, render => render()),
          ledgers: null,
          ui: ui);

  /// <summary>A starter that never runs, for the tests that never select the tab.
  ///     </summary>
  private static Task<Result<WorkspaceUiServerHandle>> Never(CancellationToken ct) =>
      Task.FromResult(Result.Failure<WorkspaceUiServerHandle>(
          new DomainError("NotStarted", "a test starts no listener.")));

#pragma warning restore CA2000
}
