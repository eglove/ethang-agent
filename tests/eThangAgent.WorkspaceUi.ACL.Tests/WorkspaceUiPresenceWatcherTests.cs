using eThangAgent.TestSupport;
using Xunit;

namespace eThangAgent.WorkspaceUi.ACL.Tests;

/// <summary>Whether a workspace authors a UI, reported as it changes: the entry file is the
///     whole declaration, and a UI written while the window is open has to be noticed without
///     the window being reopened.</summary>
public sealed class WorkspaceUiPresenceWatcherTests
{
  /// <summary>A workspace that authored a UI before the watcher existed reports it at once.
  ///     </summary>
  [Fact]
  public void Present_WhenTheEntryExists_IsTrueBeforeWatching()
  {
    using TempWorkspace workspace = new();
    string entry = workspace.WriteUi("export const x = 1");
    using WorkspaceUiPresenceWatcher watcher = new(workspace.Root);

    Assert.True(watcher.Present);
    Assert.NotEmpty(entry);
  }

  /// <summary>A file that is not the entry module is not a UI, and watching it raises
  ///     nothing.</summary>
  [Fact]
  public void Present_WhenTheDirectoryHoldsAnotherFile_IsFalse()
  {
    using TempWorkspace workspace = new();
    _ = workspace.Write(".ethang/ui/other.ts", "export const x = 1");
    using WorkspaceUiPresenceWatcher watcher = new(workspace.Root);
    List<bool> reported = [];
    watcher.Changed += (_, e) => reported.Add(e.Present);

    watcher.Start();
    _ = workspace.Write(".ethang/ui/another.ts", "export const y = 2");

    Assert.False(watcher.Present);
    Assert.Empty(reported);
  }

  /// <summary>The entry file appearing is reported, so a tab can appear with it.
  ///     </summary>
  [Fact]
  public async Task Start_WhenTheEntryIsCreated_ReportsIt()
  {
    using TempWorkspace workspace = new();
    using WorkspaceUiPresenceWatcher watcher = new(workspace.Root);

    bool reported = await AwaitChangeAsync(watcher, () =>
    {
      watcher.Start();
      _ = workspace.WriteUi("export const x = 1");
    }).ConfigureAwait(true);

    Assert.True(reported);
    Assert.True(watcher.Present);
  }

  /// <summary>A UI written into a workspace that had no harness directory yet is reported too:
  ///     the watch moves down the chain as the directories appear.</summary>
  [Fact]
  public async Task Start_WhenTheDirectoriesAreCreatedLater_ReportsTheEntry()
  {
    using TempWorkspace workspace = new();
    using WorkspaceUiPresenceWatcher watcher = new(workspace.Root);

    bool reported = await AwaitChangeAsync(watcher, () =>
    {
      watcher.Start();
      _ = Directory.CreateDirectory(Path.Combine(workspace.Root, ".ethang"));
      _ = Directory.CreateDirectory(Path.Combine(workspace.Root, ".ethang", "ui"));
      _ = workspace.WriteUi("export const x = 1");
    }).ConfigureAwait(true);

    Assert.True(reported);
  }

  /// <summary>The entry file going away is reported, so a tab can go with it.</summary>
  [Fact]
  public async Task Start_WhenTheEntryIsDeleted_ReportsItsAbsence()
  {
    using TempWorkspace workspace = new();
    string entry = workspace.WriteUi("export const x = 1");
    using WorkspaceUiPresenceWatcher watcher = new(workspace.Root);

    bool reported = await AwaitChangeAsync(watcher, () =>
    {
      watcher.Start();
      File.Delete(entry);
    }).ConfigureAwait(true);

    Assert.False(reported);
    Assert.False(watcher.Present);
  }

  /// <summary>The whole UI directory going away is reported as its absence, not as a watcher
  ///     that stopped hearing anything.</summary>
  [Fact]
  public async Task Start_WhenTheUiDirectoryIsDeleted_ReportsItsAbsence()
  {
    using TempWorkspace workspace = new();
    _ = workspace.WriteUi("export const x = 1");
    using WorkspaceUiPresenceWatcher watcher = new(workspace.Root);

    bool reported = await AwaitChangeAsync(watcher, () =>
    {
      watcher.Start();
      Directory.Delete(Path.Combine(workspace.Root, ".ethang"), true);
    }).ConfigureAwait(true);

    Assert.False(reported);
  }

  /// <summary>Runs the change and waits for the first presence report, bounded by the test
  ///     ceiling so a watcher that never fires fails the test instead of hanging it.</summary>
  private static async Task<bool> AwaitChangeAsync(WorkspaceUiPresenceWatcher watcher,
      Action change)
  {
    TaskCompletionSource<bool> changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    watcher.Changed += (_, e) => changed.TrySetResult(e.Present);
    change();
    return await changed.Task.WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
  }
}
