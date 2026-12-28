namespace eThangAgent.AgentDomain.Tests;

/// <summary>The reasoning loop detector: a substantial passage recurring three times in the
///     recent window trips it; distinct reasoning, short repetition, and two occurrences do
///     not; the trip latches until reset.</summary>
public class ReasoningLoopGuardTests
{
  private static readonly string[] CycleItems =
  [
    "Wait, I should check if ReportUsage is called for every error. Yes, it's called for every error because SendOnceAsync calls ReportUsage for errors too. So the statusline will update after every error. This is correct.\nI'll do it.\n",
    "Wait, I should check if ReportUsage is called for every success. Yes, it's called for every success because SendOnceAsync calls ReportUsage for successes too. So the statusline will update after every success. This is correct.\nI'll do it.\n",
    "Wait, I should check if ReportUsage is called for every content delta. No, it's not called for content deltas because SendOnceAsync returns early. This is correct.\nI'll do it.\n",
    "Wait, I should check if ReportUsage is called for every reasoning delta. No, it's not called for reasoning deltas because SendOnceAsync returns early. This is correct.\nI'll do it.\n",
  ];

  private static string Looping(int repetitions)
      => string.Concat(Enumerable.Repeat(string.Concat(CycleItems), repetitions));

  private static int _block;

  private static string Distinct(int lines)
  {
    _block++;
    return string.Concat(Enumerable.Range(0, lines)
        .Select(i => $"Block {_block} step {i}: examine item {i} and record the finding for section {i}.\n"));
  }

  [Fact]
  public void RepeatedCycle_Trips()
  {
    ReasoningLoopGuard guard = new();

    Assert.True(guard.Observe(Looping(4)));
    Assert.True(guard.IsTripped);
  }

  [Fact]
  public void TwoRepetitions_DoNotTrip()
  {
    ReasoningLoopGuard guard = new();

    Assert.False(guard.Observe(Looping(2)));
    Assert.False(guard.IsTripped);
  }

  [Fact]
  public void DistinctReasoning_DoesNotTrip()
  {
    ReasoningLoopGuard guard = new();

    Assert.False(guard.Observe(Distinct(200)));
  }

  [Fact]
  public void ShortPhraseRepeatedInDistinctText_DoesNotTrip()
  {
    string text = Distinct(60) + "Let me verify this.\n" + Distinct(60)
        + "Let me verify this.\n" + Distinct(60) + "Let me verify this.\n" + Distinct(60);
    ReasoningLoopGuard guard = new();

    Assert.False(guard.Observe(text));
  }

  [Fact]
  public void ShortPhraseRepeatedAlone_Trips()
  {
    ReasoningLoopGuard guard = new();

    Assert.True(guard.Observe(string.Concat(Enumerable.Repeat("I'll do it. ", 400))));
  }

  [Fact]
  public void StreamedInSmallFragments_Trips()
  {
    string text = Looping(4);
    ReasoningLoopGuard guard = new();
    bool tripped = false;
    for (int i = 0; i < text.Length; i += 7)
    {
      tripped |= guard.Observe(text.Substring(i, Math.Min(7, text.Length - i)));
    }

    Assert.True(tripped);
  }

  [Fact]
  public void EmptyFragment_DoesNotTrip()
  {
    ReasoningLoopGuard guard = new();

    Assert.False(guard.Observe(string.Empty));
  }

  [Fact]
  public void Tripped_StaysTripped()
  {
    ReasoningLoopGuard guard = new();
    Assert.True(guard.Observe(Looping(4)));

    Assert.True(guard.Observe("one more fragment"));
    Assert.True(guard.IsTripped);
  }

  [Fact]
  public void Reset_ClearsTheTrip()
  {
    ReasoningLoopGuard guard = new();
    Assert.True(guard.Observe(Looping(4)));

    guard.Reset();

    Assert.False(guard.IsTripped);
    Assert.False(guard.Observe(Distinct(200)));
  }

  [Fact]
  public void LoopAfterALongPrefix_Trips()
  {
    ReasoningLoopGuard guard = new();

    Assert.False(guard.Observe(Distinct(1_200)));
    Assert.True(guard.Observe(Looping(4)));
  }
}
