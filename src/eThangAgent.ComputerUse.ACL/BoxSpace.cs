namespace eThangAgent.ComputerUse.ACL;

/// <summary>The coordinate space an observation's element boxes are stated in: the window's
///     screen origin and size, plus the delivered raster's size when a screenshot accompanied
///     the observation.
///     <para><see cref="RasterWidth"/> and <see cref="RasterHeight"/> are 0 when no raster was
///     delivered, which makes the boxes window-relative rather than raster pixels.</para></summary>
/// <param name="WindowX">The window's screen x.</param>
/// <param name="WindowY">The window's screen y.</param>
/// <param name="WindowWidth">The window's width in screen pixels.</param>
/// <param name="WindowHeight">The window's height in screen pixels.</param>
/// <param name="RasterWidth">The delivered raster's width, or 0 when none was delivered.</param>
/// <param name="RasterHeight">The delivered raster's height, or 0 when none was delivered.</param>
internal readonly record struct BoxSpace(
    int WindowX,
    int WindowY,
    int WindowWidth,
    int WindowHeight,
    int RasterWidth,
    int RasterHeight);
