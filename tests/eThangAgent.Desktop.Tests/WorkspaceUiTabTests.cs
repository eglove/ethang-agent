using eThangAgent.Composition;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.WorkspaceUi.ACL;

namespace eThangAgent.Desktop.Tests;

/// <summary>The workspace's own UI as a tab in the strip.
///     <para>THE TAB EXISTS BECAUSE THE WORKSPACE AUTHORED ONE. A workspace with no
///     <c>.ethang/ui</c> carries no UI tab at all, so the strip never offers a control that
///     cannot load - and the tab follows the entry file, so a UI written while the window is
///     open gets its tab without the window being reopened.</para></summary>
public sealed class WorkspaceUiTabTests : IDisposable
{
  // Named decision (CA2000): every view built here is handed to the workbench, which owns it
  // and disposes it - the same ownership transfer the fixture's own builders declare.
#pragma warning disable CA2000 // Ownership is transferred to the workbench.

  private readonly string _root = TestTempRoot.CreateDirectory("ethang-ui-tab").FullName;

  public void Dispose()
  {
    try
    {
      Directory.Delete(_root, true);
    }
    catch (IOException)
    {
      // A directory the OS still holds is the OS's to collect.
    }
    catch (UnauthorizedAccessException)
    {
      // As above.
    }
  }

  /// <summary>A workspace that authored a UI opens its strip on it.</summary>
  [Fact]
  public async Task Tabs_WhenTheWorkspaceHasAUi_PutsItFirst()
  {
    _ = WriteUi();
    await using WorkspaceUiViewModel ui = Ui();
    using WorkbenchViewModel workbench = Build(ui);

    WorkspaceTabStripItem first = workbench.Tabs[0];
    Assert.Equal(WorkspaceView.Ui, first.View);
    Assert.Equal("UI", first.Title);
  }

  /// <summary>A workspace with no UI carries no UI tab, and the agent grid stays first.
  ///     </summary>
  [Fact]
  public async Task Tabs_WhenTheWorkspaceHasNoUi_CarriesNoUiTab()
  {
    await using WorkspaceUiViewModel ui = Ui();
    using WorkbenchViewModel workbench = Build(ui);

    Assert.DoesNotContain(workbench.Tabs, tab => tab.View == WorkspaceView.Ui);
    Assert.Equal(WorkspaceView.Agents, workbench.Tabs[0].View);
  }

  /// <summary>The point of the watch: a UI written while the window is open gets its tab
  ///     without the window being reopened.</summary>
  [Fact]
  public async Task Tabs_WhenTheUiIsCreated_AppearWithoutARestart()
  {
    await using WorkspaceUiViewModel ui = Ui();
    using WorkbenchViewModel workbench = Build(ui);
    Assert.DoesNotContain(workbench.Tabs, tab => tab.View == WorkspaceView.Ui);
    Task appeared = NextPresenceAsync(ui);

    _ = WriteUi();

    await appeared.ConfigureAwait(true);
    Assert.Equal(WorkspaceView.Ui, workbench.Tabs[0].View);
  }

  /// <summary>A UI deleted under an open tab takes its tab with it, and a view that was
  ///     showing it falls back to the agents rather than to a control that cannot load.
  ///     </summary>
  [Fact]
  public async Task Tabs_WhenTheUiIsRemoved_DisappearAndFallBackToTheAgents()
  {
    string entry = WriteUi();
    await using WorkspaceUiViewModel ui = Ui();
    using WorkbenchViewModel workbench = Build(ui);
    workbench.Select(WorkspaceView.Ui);
    Task removed = NextPresenceAsync(ui);

    File.Delete(entry);

    await removed.ConfigureAwait(true);
    Assert.DoesNotContain(workbench.Tabs, tab => tab.View == WorkspaceView.Ui);
    Assert.Equal(WorkspaceView.Agents, workbench.SelectedView);
  }

  /// <summary>Selecting the UI tab is what compiles it, and only then.</summary>
  [Fact]
  public async Task Select_WhenTheUiTabIsChosen_LoadsIt()
  {
    _ = WriteUi();
    int resolved = 0;
    await using WorkspaceUiViewModel ui = Ui(() =>
    {
      resolved++;
      return Result.Failure<WorkspaceUiContext>(
          new DomainError("NotLoaded", "a test compiles no UI."));
    });
    using WorkbenchViewModel workbench = Build(ui);

    Assert.Equal(0, resolved);
    workbench.Select(WorkspaceView.Ui);
    Assert.Equal(1, resolved);
  }

  /// <summary>The shell's teardown releases the workspace's services: closing the window is
  ///     what ends the UI, so nothing is left holding a container against a workspace nobody
  ///     is looking at.</summary>
  [Fact]
  public async Task Shutdown_WhenTheShellCloses_ReleasesTheUiServices()
  {
    _ = WriteUi();
    RecordingOwner owner = new();
    WorkspaceUiViewModel ui = Ui(() => Result.Success(new WorkspaceUiContext
    {
      WorkspaceRoot = _root,
      WorkspaceId = "test",
      Git = null!,
      Ledger = null!,
      Workflows = null!,
      WorkflowRuns = null!,
      Database = null!,
      State = null!,
      Usage = null!,
      Files = null!,
      FileWrites = null!,
      FileEdits = null!,
      Agents = null!,
      AgentTurns = null!,
      Navigation = null!,
      Owner = owner,
    }));
    await ui.ActivateAsync().ConfigureAwait(true);
    Assert.False(owner.Disposed);

    MainViewModel shell = new(
        (_, _) => Task.FromResult(Result.Failure<AgentSession>(
            new DomainError("Unused", "a test opens no session."))),
        new MainViewModelOptions { WorkspaceRoot = _root, WorkspaceUi = ui });
    await shell.ShutdownAllAsync().WaitAsync(TestCeiling.Value,
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(owner.Disposed, "the workspace UI's services must be released with the shell");
  }

  /// <summary>Writes the UI's entry file, which is the whole declaration.</summary>
  private string WriteUi()
  {
    string directory = Path.Combine(_root, ".ethang", "ui");
    _ = Directory.CreateDirectory(directory);
    string entry = Path.Combine(directory, "Main.cs");
    File.WriteAllText(entry, "public static class Placeholder { }");
    return entry;
  }

  /// <summary>The workspace's UI view-model over this test's directory, with presence
  ///     delivered inline so the test observes it without a UI thread.</summary>
  private WorkspaceUiViewModel Ui(Func<Result<WorkspaceUiContext>>? context = null) =>
      new(_root, context ?? (() => Result.Failure<WorkspaceUiContext>(
          new DomainError("NotLoaded", "a test compiles no UI."))), action => action());

  /// <summary>Builds a strip over the seams a headless fixture has.</summary>
  private WorkbenchViewModel Build(WorkspaceUiViewModel? ui) =>
      new(
          new WorkflowsViewViewModel(new TestFixtures.FakeWorkflowStore(), signal: null,
              render => render()),
          new GitViewViewModel(_root, git: null, render => render()),
          TestFixtures.FilesView(_root),
          ledgers: null,
          ui: ui);

  /// <summary>Waits for the next presence report, bounded by the test ceiling so a signal
  ///     that never arrives fails the test instead of hanging it.</summary>
  private static Task NextPresenceAsync(WorkspaceUiViewModel ui)
  {
    TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    ui.PropertyChanged += (_, e) =>
    {
      if (e.PropertyName == nameof(WorkspaceUiViewModel.HasUi) && !changed.Task.IsCompleted)
      {
        changed.SetResult();
      }
    };
    return changed.Task.WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken);
  }

  /// <summary>Services that record being released.</summary>
  private sealed class RecordingOwner : IAsyncDisposable
  {
    /// <summary>Whether the services were released.</summary>
    public bool Disposed { get; private set; }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
      Disposed = true;
      return ValueTask.CompletedTask;
    }
  }

#pragma warning restore CA2000
}
