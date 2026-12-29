namespace eThangAgent.Desktop.Tests;

/// <summary>The double-Escape gesture: two fresh presses inside the window trigger once,
///     auto-repeat and injected or system-key chords never count, and a suppressed press
///     clears any pending first press.</summary>
public class DoubleEscapeGestureTests
{
  private sealed class MutableClock
  {
    public long Now { get; set; }
  }

  private static DoubleEscapeGesture Build(MutableClock clock, Func<bool>? suppressed = null) =>
      new(1000, () => clock.Now, suppressed);

  [Fact]
  public void SinglePress_DoesNotTrigger()
  {
    MutableClock clock = new();
    DoubleEscapeGesture gesture = Build(clock);

    Assert.False(gesture.KeyDown(injected: false, systemKey: false));
  }

  [Fact]
  public void TwoFreshPresses_InsideWindow_TriggerOnce()
  {
    MutableClock clock = new();
    DoubleEscapeGesture gesture = Build(clock);

    Assert.False(gesture.KeyDown(injected: false, systemKey: false));
    gesture.KeyUp();
    clock.Now = 400;
    Assert.True(gesture.KeyDown(injected: false, systemKey: false));
    gesture.KeyUp();
    clock.Now = 500;
    Assert.False(gesture.KeyDown(injected: false, systemKey: false));
  }

  [Theory]
  [InlineData(1000L, true)]
  [InlineData(1001L, false)]
  public void TheWindowBoundaryIsInclusive(long gapMs, bool triggers)
  {
    MutableClock clock = new();
    DoubleEscapeGesture gesture = Build(clock);

    _ = gesture.KeyDown(injected: false, systemKey: false);
    gesture.KeyUp();
    clock.Now = gapMs;

    Assert.Equal(triggers, gesture.KeyDown(injected: false, systemKey: false));
  }

  [Fact]
  public void HeldKey_AutoRepeat_DoesNotTrigger_AndReleaseStartsTheNextFreshPress()
  {
    MutableClock clock = new();
    DoubleEscapeGesture gesture = Build(clock);

    Assert.False(gesture.KeyDown(injected: false, systemKey: false));
    clock.Now = 500;
    Assert.False(gesture.KeyDown(injected: false, systemKey: false));
    Assert.False(gesture.KeyDown(injected: false, systemKey: false));

    gesture.KeyUp();
    clock.Now = 700;
    Assert.True(gesture.KeyDown(injected: false, systemKey: false));
  }

  [Theory]
  [InlineData(0x10u)]
  [InlineData(0x02u)]
  public void InjectedKeys_NeverCount(uint injectedFlag)
  {
    MutableClock clock = new();
    DoubleEscapeGesture gesture = Build(clock);
    bool injected = (injectedFlag & GlobalKeyboardHook.InjectedFlags) != 0;

    Assert.False(gesture.KeyDown(injected: injected, systemKey: false));
    gesture.KeyUp();
    clock.Now = 100;
    Assert.False(gesture.KeyDown(injected: injected, systemKey: false));
  }

  [Fact]
  public void SystemKeyChord_NeverCounts()
  {
    MutableClock clock = new();
    DoubleEscapeGesture gesture = Build(clock);

    Assert.False(gesture.KeyDown(injected: false, systemKey: true));
    gesture.KeyUp();
    clock.Now = 100;
    Assert.False(gesture.KeyDown(injected: false, systemKey: true));
  }

  [Fact]
  public void SuppressedPress_ClearsThePendingFirstPress()
  {
    MutableClock clock = new();
    bool suppressed = false;
    DoubleEscapeGesture gesture = Build(clock, () => suppressed);

    Assert.False(gesture.KeyDown(injected: false, systemKey: false));
    gesture.KeyUp();

    suppressed = true;
    clock.Now = 100;
    Assert.False(gesture.KeyDown(injected: false, systemKey: false));
    gesture.KeyUp();

    suppressed = false;
    clock.Now = 200;
    Assert.False(gesture.KeyDown(injected: false, systemKey: false));
    gesture.KeyUp();
    clock.Now = 300;
    Assert.True(gesture.KeyDown(injected: false, systemKey: false));
  }

  [Fact]
  public void Reset_ClearsBothHeldStateAndPendingPress()
  {
    MutableClock clock = new();
    DoubleEscapeGesture gesture = Build(clock);

    Assert.False(gesture.KeyDown(injected: false, systemKey: false));
    gesture.Reset();
    clock.Now = 100;
    Assert.False(gesture.KeyDown(injected: false, systemKey: false));
  }

  [Theory]
  [InlineData(0)]
  [InlineData(-1)]
  public void NonPositiveWindow_Throws(int windowMs)
      => _ = Assert.Throws<ArgumentOutOfRangeException>(() => new DoubleEscapeGesture(windowMs));
}
