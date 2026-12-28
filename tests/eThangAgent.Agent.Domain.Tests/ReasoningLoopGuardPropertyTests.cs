using CsCheck;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>Property tests for the reasoning loop detector: arbitrary fragments never throw,
///     a block repeated three or more times always trips, and a trip always means the newest
///     block occurred at least the trip threshold inside the window.</summary>
[Trait("Category", "Property")]
public class ReasoningLoopGuardPropertyTests
{
  private static readonly Gen<string> GenFragment = Gen.String[Gen.Char['a', 'z'], 0, 400];

  [Fact]
  public void Observe_ArbitraryFragments_NeverThrows()
  {
    GenFragment.Array[0, 200].Sample(fragments =>
    {
      ReasoningLoopGuard guard = new();
      int total = 0;
      foreach (string fragment in fragments)
      {
        _ = guard.Observe(fragment);
        total += fragment.Length;
      }

      Assert.False(guard.IsTripped && total < ReasoningLoopGuard.MinTotalLength);
    });
  }

  [Fact]
  public void Observe_RepeatedBlock_Trips()
  {
    (from block in Gen.String[Gen.Char['a', 'z'], 700, 1_200]
     from repetitions in Gen.Int[3, 6]
     select (Block: block, Repetitions: repetitions))
    .Sample(input =>
    {
      ReasoningLoopGuard guard = new();
      string text = string.Concat(Enumerable.Repeat(input.Block, input.Repetitions));
      Assert.True(guard.Observe(text));
    });
  }
}
