namespace eThangAgent.Desktop;

/// <summary>Decides when two fresh Escape presses inside the gesture window form one
///     double-press. A held key's auto-repeat never counts, an injected keystroke never
///     counts, a system-key (Alt+Escape) chord never counts, and a press taken while the
///     gesture is suppressed clears any pending first press.</summary>
internal sealed class DoubleEscapeGesture
{
  private readonly long _windowMs;
  private readonly Func<long> _clockMs;
  private readonly Func<bool>? _isSuppressed;
  private long _lastPressMs;
  private bool _hasPendingPress;
  private bool _keyDown;

  internal DoubleEscapeGesture(int windowMs, Func<long>? clockMs = null, Func<bool>? isSuppressed = null)
  {
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowMs);
    _windowMs = windowMs;
    _clockMs = clockMs ?? (static () => Environment.TickCount64);
    _isSuppressed = isSuppressed;
  }

  /// <summary>Records one Escape key-down. Returns true when it completes a double-press.
  ///     A key-down while Escape is already held is auto-repeat and is ignored.</summary>
  internal bool KeyDown(bool injected, bool systemKey)
  {
    if (injected || systemKey || _keyDown)
    {
      return false;
    }

    _keyDown = true;
    if (_isSuppressed?.Invoke() == true)
    {
      ClearPending();
      return false;
    }

    long now = _clockMs();
    if (_hasPendingPress && now >= _lastPressMs && now - _lastPressMs <= _windowMs)
    {
      ClearPending();
      return true;
    }

    _hasPendingPress = true;
    _lastPressMs = now;
    return false;
  }

  internal void KeyUp() => _keyDown = false;

  internal void Reset()
  {
    _keyDown = false;
    ClearPending();
  }

  private void ClearPending()
  {
    _hasPendingPress = false;
    _lastPressMs = 0;
  }
}
