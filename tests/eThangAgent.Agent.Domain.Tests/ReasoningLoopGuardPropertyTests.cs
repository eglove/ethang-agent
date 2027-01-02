using CsCheck;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>Property tests for the reasoning loop detector: arbitrary fragments never throw, a
///     block of sentences repeated three times always trips and names the line it tripped on, two
///     repetitions never trip, and sentences that never recur never trip.</summary>
[Trait("Category", "Property")]
public class ReasoningLoopGuardPropertyTests
{
  private static readonly Gen<string> GenFragment = Gen.String[Gen.Char['a', 'z'], 0, 120];

  private static readonly Gen<string> GenSentence =
      Gen.String[Gen.Char['a', 'z'], 40, 70].Select(sentence => sentence + ".\n");

  private static readonly Gen<string> GenBlock = GenSentence.Array[30, 34].Select(string.Concat);

  [Fact]
  public void Observe_ArbitraryFragments_NeverThrows()
  {
    GenFragment.Array[0, 40].Sample(fragments =>
    {
      ReasoningLoopGuard guard = new();
      int total = 0;
      foreach (string fragment in fragments)
      {
        _ = guard.Observe(fragment);
        total += fragment.Length;
      }

      Assert.False(guard.IsTripped && total < ReasoningLoopGuard.MinTotalLength);
    }, iter: 25);
  }

  [Fact]
  public void Observe_BlockRepeatedThreeTimes_TripsAndNamesTheLine()
  {
    (from block in GenBlock
     from repetitions in Gen.Int[3, 4]
     select (Block: block, Repetitions: repetitions))
    .Sample(input =>
    {
      ReasoningLoopGuard guard = new();
      string text = string.Concat(Enumerable.Repeat(input.Block, input.Repetitions));

      Assert.True(guard.Observe(text));
      Assert.NotNull(guard.RepeatedText);
      Assert.True(guard.RepeatedCount >= ReasoningLoopGuard.MinOccurrences);
      Assert.Contains(guard.RepeatedText, input.Block, StringComparison.Ordinal);
    }, iter: 25);
  }

  [Fact]
  public void Observe_BlockRepeatedTwice_NeverTrips()
  {
    GenBlock.Sample(block =>
    {
      ReasoningLoopGuard guard = new();

      Assert.False(guard.Observe(string.Concat(Enumerable.Repeat(block, 2))));
    }, iter: 25);
  }

  [Fact]
  public void Observe_SentencesThatNeverRecur_NeverTrip()
  {
    GenSentence.Array[80, 100].Select(string.Concat).Sample(text =>
    {
      ReasoningLoopGuard guard = new();

      Assert.False(guard.Observe(text));
    }, iter: 25);
  }
}
