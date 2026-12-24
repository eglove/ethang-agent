namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>The watcher's change gate: a sample identical to the previous one is discarded,
///     a sample that differs yields one entry naming what was added and removed, the log is
///     bounded, and an element that appeared and disappeared before the model looked is
///     marked transient.</summary>
public class WindowChangeLogTests
{
  private static readonly DateTimeOffset At = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

  private static LedgerElementRef El(string role, string title, int x = 0, string? handle = null) =>
      new(role, title, [x, 0, 10, 10], handle);

  [Fact]
  public void FirstSample_IsTheBaseline_NoEntry()
  {
    WindowChangeLog log = new();
    Assert.Null(log.Observe([El("Button", "OK")], At));
    Assert.Empty(log.Snapshot());
  }

  [Fact]
  public void IdenticalSample_IsDiscarded()
  {
    WindowChangeLog log = new();
    _ = log.Observe([El("Button", "OK")], At);
    Assert.Null(log.Observe([El("Button", "OK")], At.AddSeconds(1)));
    Assert.Empty(log.Snapshot());
  }

  [Fact]
  public void AddedElement_YieldsOneEntry()
  {
    WindowChangeLog log = new();
    _ = log.Observe([El("Button", "OK")], At);
    ChangeEntry? entry = log.Observe([El("Button", "OK"), El("Text", "Saved")], At.AddSeconds(1));
    Assert.NotNull(entry);
    LedgerElementRef added = Assert.Single(entry.Added);
    Assert.Equal("Saved", added.Title);
    Assert.Empty(entry.Removed);
    Assert.Equal("w-1", entry.StateId);
  }

  [Fact]
  public void RemovedElement_YieldsOneEntry()
  {
    WindowChangeLog log = new();
    _ = log.Observe([El("Button", "OK"), El("Text", "Saving...")], At);
    ChangeEntry? entry = log.Observe([El("Button", "OK")], At.AddSeconds(1));
    Assert.NotNull(entry);
    LedgerElementRef removed = Assert.Single(entry.Removed);
    Assert.Equal("Saving...", removed.Title);
    Assert.Empty(entry.Added);
  }

  [Fact]
  public void Log_IsBounded()
  {
    WindowChangeLog log = new(capacity: 3);
    _ = log.Observe([El("Button", "a")], At);
    for (int i = 0; i < 6; i++)
    {
      _ = log.Observe([El("Button", "a"), El("Text", "t" + i)], At.AddSeconds(i + 1));
    }

    Assert.Equal(3, log.Snapshot().Count);
    Assert.Equal("t5", log.Snapshot()[^1].Added[0].Title);
  }

  [Fact]
  public void ElementAddedThenRemovedBeforeModelLook_IsTransient()
  {
    WindowChangeLog log = new();
    _ = log.Observe([El("Button", "OK")], At);
    _ = log.Observe([El("Button", "OK"), El("Text", "Saving...")], At.AddSeconds(1));
    ChangeEntry? entry = log.Observe([El("Button", "OK")], At.AddSeconds(2));
    Assert.NotNull(entry);
    Assert.True(entry.Transient);
  }

  [Fact]
  public void ElementAddedThenRemovedAfterModelLook_IsNotTransient()
  {
    WindowChangeLog log = new();
    _ = log.Observe([El("Button", "OK")], At);
    _ = log.Observe([El("Button", "OK"), El("Text", "Saved")], At.AddSeconds(1));
    log.MarkModelLook();
    ChangeEntry? entry = log.Observe([El("Button", "OK")], At.AddSeconds(2));
    Assert.NotNull(entry);
    Assert.False(entry.Transient);
  }
}
