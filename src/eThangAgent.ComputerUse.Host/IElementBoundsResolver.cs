namespace eThangAgent.ComputerUse.Host;

/// <summary>The drag path's element-resolution seam: resolves an observation index to
///     the element's bounds center. Production wires UiaElementOps (real UIA); tests
///     wire fakes. False when the element is absent from the cache or its rectangle is
///     empty - the honest failure the dispatcher surfaces.</summary>
public interface IElementBoundsResolver
{
  bool TryResolveBoundsCenter(int element, out int centerX, out int centerY);

  /// <summary>The scrollable element behind a screen point: the element at that point, or
  ///     its nearest ancestor carrying a Scroll pattern. False when the point resolves to no
  ///     scrollable region, which is the caller's cue to fall back to a wheel.</summary>
  /// <param name="screenX">The point's x in screen pixels.</param>
  /// <param name="screenY">The point's y in screen pixels.</param>
  /// <param name="element">The scrollable element's observation index.</param>
  bool TryResolveScrollableAt(int screenX, int screenY, out int element);
}
