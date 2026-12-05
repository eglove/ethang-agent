using eThangAgent.Composition;
using eThangAgent.Storage.ACL;
using eThangAgent.TestSupport;

namespace eThangAgent.Desktop.Tests;

/// <summary>Task 3 (config-sqlite): the app-side watchdog runs the CONFIGURED knobs -
///     PrepareAsync ships them from stored app preferences onto DesktopBootstrap so
///     the loop, policy, and RSS monitor never fall back to hardcoded defaults.
///     <para>THE DATABASE IS HANDED OVER, NOT SELECTED BY A VARIABLE. Preparation used to
///     resolve its own file from the process-wide <c>ETHANG_AGENT_DB</c>, so this case raced
///     every other class that clears that variable and read the built-in defaults instead of
///     the rows it had just written.</para></summary>
public class DesktopHostWatchdogOptionsTests
{
  [Fact]
  public async Task PrepareAsync_ShipsWatchdogOptionsFromStoredSettings()
  {
    string dbPath = Path.Combine(TestTempRoot.Root,
        "ethang-watchdog-opts-" + Guid.NewGuid().ToString("N") + ".db");
    try
    {
      AppDatabase database = new(dbPath);
      SqliteAppPreferenceStore seed = new(database);
      _ = await seed.SetAsync(AgentPreferenceKeys.WatchdogTickInterval, "00:00:30",
          TestContext.Current.CancellationToken);
      _ = await seed.SetAsync(AgentPreferenceKeys.WatchdogIdleThreshold, "00:05:00",
          TestContext.Current.CancellationToken);

      DesktopBootstrap boot = await DesktopHost.PrepareAsync(database);

      Assert.Equal(TimeSpan.FromSeconds(30), boot.WatchdogOptions.TickInterval);
      Assert.Equal(TimeSpan.FromMinutes(5), boot.WatchdogOptions.IdleThreshold);
    }
    finally
    {
      // Connection pooling keeps the file open after the stores are done with it
      // (the same hazard the sibling PrepareAsync test documents); release first.
      Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
      File.Delete(dbPath);
    }
  }
}
