using CsCheck;

namespace eThangAgent.Desktop.Tests;

/// <summary>Property tests for the double-Escape gesture: arbitrary press sequences trigger
///     exactly on the greedy pairs whose gap lies inside the window, and injected presses
///     never contribute to a trigger.</summary>
[Trait("Category", "Property")]
public class DoubleEscapeGesturePropertyTests
{
  [Fact]
  public void TriggerPattern_MatchesGreedyPairing()
  {
    (from windowMs in Gen.Int[1, 2000]
     from gaps in Gen.Int[1, 2500].Array[0, 40]
     select (WindowMs: windowMs, Gaps: gaps))
        .Sample(input =>
        {
          long now = 0;
          long? pending = null;
          DoubleEscapeGesture gesture = new(input.WindowMs, () => now);
          foreach (int gap in input.Gaps)
          {
            now += gap;
            bool expected;
            if (pending is { } first && now - first <= input.WindowMs)
            {
              expected = true;
              pending = null;
            }
            else
            {
              expected = false;
              pending = now;
            }

            bool actual = gesture.KeyDown(injected: false, systemKey: false);
            Assert.Equal(expected, actual);
            gesture.KeyUp();
          }
        }, iter: 50);
  }

  [Fact]
  public void InjectedPresses_NeverTrigger()
  {
    (from windowMs in Gen.Int[1, 2000]
     from gaps in Gen.Int[0, 500].Array[2, 20]
     select (WindowMs: windowMs, Gaps: gaps))
        .Sample(input =>
        {
          long now = 0;
          DoubleEscapeGesture gesture = new(input.WindowMs, () => now);
          foreach (int gap in input.Gaps)
          {
            now += gap;
            Assert.False(gesture.KeyDown(injected: true, systemKey: false));
            gesture.KeyUp();
          }
        }, iter: 50);
  }
}
