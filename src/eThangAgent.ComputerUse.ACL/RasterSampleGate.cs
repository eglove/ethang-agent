namespace eThangAgent.ComputerUse.ACL;

/// <summary>Decides when the watcher spends a raster sample: a raster sample costs far more
///     than a tree sample, so it runs only once the accessibility tree has stopped changing,
///     and then only every few ticks.</summary>
public sealed class RasterSampleGate
{
  /// <summary>How many consecutive unchanged ticks the gate waits before its first sample.
  ///     </summary>
  public const int DefaultUnchangedTicks = 2;

  /// <summary>How many ticks apart the samples are once the gate is open.</summary>
  public const int DefaultEveryTicks = 4;

  private readonly int _unchangedTicks;
  private readonly int _everyTicks;
  private int _unchanged;
  private int _sinceSample;

  /// <summary>Creates a gate that opens after <paramref name="unchangedTicks"/> ticks without
  ///     a tree change and then samples every <paramref name="everyTicks"/> ticks.</summary>
  public RasterSampleGate(int unchangedTicks = DefaultUnchangedTicks, int everyTicks = DefaultEveryTicks)
  {
    if (unchangedTicks < 0)
    {
      throw new ArgumentOutOfRangeException(nameof(unchangedTicks), unchangedTicks, "unchangedTicks must be >= 0.");
    }

    if (everyTicks < 1)
    {
      throw new ArgumentOutOfRangeException(nameof(everyTicks), everyTicks, "everyTicks must be >= 1.");
    }

    _unchangedTicks = unchangedTicks;
    _everyTicks = everyTicks;
  }

  /// <summary>True when this tick should carry a raster sample: the tree has been unchanged
  ///     for the gate's tick count and enough ticks have passed since the last sample.
  ///     </summary>
  public bool WantsSample() => _unchanged >= _unchangedTicks && _sinceSample >= _everyTicks;

  /// <summary>Records one tick: whether the tree changed and whether the tick asked for a
  ///     raster sample. A tree that changed closes the gate and restarts the wait.</summary>
  public void Record(bool treeChanged, bool sampled)
  {
    _unchanged = treeChanged ? 0 : _unchanged + 1;
    // The tick that asked for the sample is the first tick of the next interval.
    _sinceSample = sampled ? 1 : _sinceSample + 1;
  }
}
