using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The Workflows tab's live log: what a run reported as it advanced, rendered in the tab
///     and grown in place as the run says more.
///     <para>THIS IS THE USER-VISIBLE HALF OF THE DEFECT. A workflow writes progress lines about
///     twenty times a run, and before this the Workflows pane showed only step results - the
///     narrative the script wrote was produced and dropped. A reader watching a long run saw
///     nothing move.</para></summary>
[Trait("Category", "Process")]
public class WorkflowLogRenderingTests
{
  /// <summary>The lines render NEWEST FIRST, and the script's own message is among them
  ///     rather than only the step boundaries.</summary>
  [AvaloniaFact]
  public void TheLog_RendersTheRunsLines_NewestFirst()
  {
    (AgentTabViewModel tab, WorkflowsViewViewModel view, FakeLogStore store) = Build();
    store.Append(WorkflowRunLogKind.RunStarted, "run started.", null);
    store.Append(WorkflowRunLogKind.Message, "feed captured: 20 results", null);
    store.Append(WorkflowRunLogKind.StepSucceeded, "scored 4 rows", "score-0");

    Window window = Show(tab);
    try
    {
      tab.Workbench.Select(WorkspaceView.Workflows);
      Dispatcher.UIThread.RunJobs();
      view.SelectAsync(1, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
      view.SelectRunAsync(1, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();

      Assert.Equal(3, view.Log.Count);
      Assert.Equal("succeeded \u00B7 scored 4 rows", view.Log[0].Text);
      Assert.Equal("score-0", view.Log[0].Label);
      Assert.Equal("score-0", view.Log[0].StepId);
      Assert.Equal("feed captured: 20 results", view.Log[1].Text);
      Assert.True(view.Log[1].IsMessage, "the script's own line must read as a message");
      Assert.Equal("run started.", view.Log[2].Text);
      Assert.False(view.HasNoLog);

      ItemsControl list = window.GetVisualDescendants().OfType<ItemsControl>()
          .First(c => c.Name == "WorkflowLogList");
      Assert.True(list.IsEffectivelyVisible, "the log must render in the Workflows tab");
      Assert.Equal(3, list.ItemCount);
      Assert.Contains(list.GetVisualDescendants().OfType<TextBlock>(),
          block => block.Text == "score-0");
    }
    finally
    {
      window.Close();
    }
  }

  /// <summary>A refresh puts the lines that arrived on top and keeps the ones already shown: a
  ///     live view must not clear a log a reader is watching.</summary>
  [AvaloniaFact]
  public void ARefresh_PrependsTheNewLines_AndKeepsTheOnesAlreadyShown()
  {
    (AgentTabViewModel tab, WorkflowsViewViewModel view, FakeLogStore store) = Build();
    store.Append(WorkflowRunLogKind.Message, "first", null);

    Window window = Show(tab);
    try
    {
      tab.Workbench.Select(WorkspaceView.Workflows);
      Dispatcher.UIThread.RunJobs();
      view.SelectAsync(1, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
      view.SelectRunAsync(1, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();
      _ = Assert.Single(view.Log);

      store.Append(WorkflowRunLogKind.Message, "second", null);
      view.RefreshAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();

      Assert.Equal(2, view.Log.Count);
      Assert.Equal("second", view.Log[0].Text);
      Assert.Equal("first", view.Log[1].Text);
    }
    finally
    {
      window.Close();
    }
  }

  /// <summary>A run that has said nothing shows the hint rather than an empty pane: 'no lines
  ///     yet' and 'could not read the log' must not look alike.</summary>
  [AvaloniaFact]
  public void AQuietRun_ShowsTheHint()
  {
    (AgentTabViewModel tab, WorkflowsViewViewModel view, FakeLogStore _) = Build();

    Window window = Show(tab);
    try
    {
      tab.Workbench.Select(WorkspaceView.Workflows);
      Dispatcher.UIThread.RunJobs();
      view.SelectAsync(1, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
      view.SelectRunAsync(1, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
      Dispatcher.UIThread.RunJobs();

      Assert.Empty(view.Log);
      Assert.True(view.HasNoLog);
    }
    finally
    {
      window.Close();
    }
  }

  private static Window Show(AgentTabViewModel tab)
  {
    Window window = new()
    {
      Width = 1200,
      Height = 900,
      Content = new WorkspaceViewsView { DataContext = tab.Workbench },
    };
    window.Show();
    Dispatcher.UIThread.RunJobs();
    return window;
  }

  private static (AgentTabViewModel Tab, WorkflowsViewViewModel View, FakeLogStore Store) Build()
  {
    FakeLogStore store = new();
    WorkflowsViewViewModel view = new(store, signal: null, render => render());
    AgentTabViewModel tab = TestFixtures.CreateTabWithWorkflows(view);
    return (tab, view, store);
  }

  /// <summary>A store holding one workflow, one run, and an appendable log.
  ///     </summary>
  private sealed class FakeLogStore : IWorkflowStore
  {
    private readonly List<WorkflowRunLogEntry> _log = [];

    /// <summary>Appends one line, the way a run's publisher would.</summary>
    /// <param name="kind">The line's kind.</param>
    /// <param name="text">What it says.</param>
    /// <param name="stepId">The step it is about, or null.</param>
    public void Append(WorkflowRunLogKind kind, string text, string? stepId) =>
        _log.Add(WorkflowRunLogEntry.Checked(DateTimeOffset.UnixEpoch, kind, text, stepId));

    public Task<Result<WorkflowRunLogEntry>> AppendRunLogAsync(int runId, WorkflowRunLogEntry entry,
        CancellationToken ct = default)
    {
      _log.Add(entry);
      return Task.FromResult(Result.Success(entry));
    }

    public Task<Result<IReadOnlyList<WorkflowRunLogEntry>>> ReadRunLogAsync(int runId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<WorkflowRunLogEntry>>([.. _log]));

    public Task<Result<WorkflowDefinition>> CreateAsync(WorkflowDefinition draft,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowDefinition>> GetAsync(int id, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(WorkflowDefinition.New("deliver", "return 1;", null,
            null, null, DateTimeOffset.UnixEpoch) with
        { Id = id }));

    public Task<Result<WorkflowCatalog>> ListAsync(WorkflowRunStatus? status,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success(new WorkflowCatalog([], [])));

    public Task<Result<WorkflowDefinition>> UpdateAsync(WorkflowDefinition workflow,
        int expectedVersion, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<bool>> DeleteAsync(int id, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<WorkflowRun>> CreateRunAsync(WorkflowRun run,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowRun>> GetRunAsync(int id, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(WorkflowRun.New(1, 1, null) with
        {
          Id = id,
          Status = WorkflowRunStatus.Running,
          StartedAt = DateTimeOffset.UnixEpoch,
        }));

    public Task<Result<IReadOnlyList<WorkflowRun>>> ListRunsAsync(int workflowId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<WorkflowRun>>(
        [
          WorkflowRun.New(workflowId, 1, null) with
          {
            Id = 1,
            Status = WorkflowRunStatus.Running,
            StartedAt = DateTimeOffset.UnixEpoch,
          },
        ]));

    public Task<Result<WorkflowRun>> UpdateRunAsync(WorkflowRun run,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowNodeState>> RecordNodeAsync(int runId, WorkflowNodeState node,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<IReadOnlyList<WorkflowNodeState>>> ListNodeStatesAsync(int runId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<WorkflowNodeState>>([]));

    public Task<Result<WorkflowStepState>> RecordStepAsync(int runId, WorkflowStepState recorded,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Result<WorkflowJournal>> ReadJournalAsync(int runId,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success(WorkflowJournal.Empty));
  }
}
