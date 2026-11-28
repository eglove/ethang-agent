namespace eThangAgent.ComputerUse.ACL;

/// <summary>The raster size the last delivered screenshot of each window carried, keyed by pid
///     plus window id - the ledger's own window identity. An observation reads the previous size
///     for its window to state that the image it hands over is a different size from the one the
///     model last saw, then records its own.
///     <para>A delivery that never happened records nothing, so a withheld screenshot cannot make
///     the next comparison name an image the model never received.</para></summary>
internal sealed class DeliveredSizeMemory
{
  private readonly Dictionary<LedgerKey, (int Width, int Height)> _sizes = [];

  /// <summary>The size the previous delivered screenshot of this window carried, or null when
  ///     no screenshot has been delivered for it.</summary>
  /// <param name="window">The window the observation is about.</param>
  internal (int Width, int Height)? Previous(LedgerKey window) =>
    _sizes.TryGetValue(window, out (int Width, int Height) size) ? size : null;

  /// <summary>Records this observation's delivered raster size for the window. A null delivery
  ///     - a withheld or absent raster - leaves the remembered size exactly as it was.</summary>
  /// <param name="window">The window the observation is about.</param>
  /// <param name="delivered">The raster that was delivered, or null when none was.</param>
  internal void Record(LedgerKey window, DeliveredScreenshot? delivered)
  {
    if (delivered is { Width: > 0, Height: > 0 } shot)
    {
      _sizes[window] = (shot.Width, shot.Height);
    }
  }
}
