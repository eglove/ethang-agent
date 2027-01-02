using System.Globalization;
using System.Text;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>The reasoning loop detector: one sentence, or one sentence opening, recurring three
///     times inside a short stretch of reasoning that carries little else trips it. A passage
///     restated across a long stretch of new reasoning, short structural lines, two occurrences and
///     distinct reasoning do not. A trip names the line that recurred and latches until reset.
///     </summary>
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

  /// <summary>The two-line oscillation a stuck model writes: think about it, decide to act, think
  ///     about it again. Thirty cycles is the length a stalled attempt reaches.</summary>
  private static string Oscillating()
      => string.Concat(Enumerable.Repeat(
          "Wait let me think about the retention window again.\n\nOk just write the tests.\n\n", 30));

  /// <summary>The same oscillation in different words each time: the opening returns, the rest of
  ///     the sentence does not.</summary>
  private static string OscillatingInOtherWords()
      => string.Concat(Enumerable.Repeat(
          "Wait let me think about the retention window once more.\n\nOk just write the tests already.\n\n"
          + "Wait, let me reconsider the retention window.\n\nAlright, just write the tests.\n\n"
          + "Wait let me think whether the sweep covers that.\n\nOk just write the code.\n\n", 10));

  /// <summary>A test plan: one generated test per table, each with its own assertions and the
  ///     structural lines every test carries.</summary>
  private static string TestPlan()
  {
    string[] tables =
    [
      "agents", "agent_messages", "agent_events", "state_keys", "command_runs", "watchdog_events",
      "mcp_decisions", "workflow_runs", "workflow_nodes", "workflow_steps", "workflow_run_log",
      "workflow_reviews", "state_events", "transitions", "mcp_servers",
    ];
    return string.Concat(tables.Select(table =>
        $"[Fact]\npublic async Task The{table}Table_SweepsOldRows()\n{{\n"
        + $"  await Seed{table}Async(old).ConfigureAwait(true);\n"
        + $"  Assert.Equal(1, run.Value.Deleted[\"{table}\"]);\n"
        + $"  Assert.True(run.IsSuccess, run.Error?.Message);\n"
        + $"  Assert.Equal(1L, await ScalarAsync(\"SELECT COUNT(*) FROM {table};\").ConfigureAwait(true));\n}}\n\n"));
  }

  /// <summary>An assertion line repeated beside a new one on every test, which is what a plan of
  ///     thirty tests looks like when one check is the same everywhere.</summary>
  private static string RepeatedAssertionAmongNewOnes()
      => string.Concat(Enumerable.Range(0, 30).Select(i =>
          $"Assert.Equal({i}, run.Value.Deleted[\"table_{i}\"]);\n"
          + "Assert.True(run.IsSuccess, run.Error?.Message);\n"));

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

  [Fact]
  public void OscillatingBetweenThinkingAndActing_Trips()
  {
    ReasoningLoopGuard guard = new();

    Assert.True(guard.Observe(Oscillating()));
  }

  [Fact]
  public void OscillatingInOtherWords_Trips()
  {
    ReasoningLoopGuard guard = new();

    Assert.True(guard.Observe(OscillatingInOtherWords()));
    Assert.Equal(30, guard.RepeatedCount);
    Assert.Equal("Wait let me think whether the sweep covers that.", guard.RepeatedText);
  }

  [Fact]
  public void TestPlan_WithItsRepeatedStructuralLines_DoesNotTrip()
  {
    ReasoningLoopGuard guard = new();

    Assert.False(guard.Observe(TestPlan()));
  }

  [Fact]
  public void OneAssertionLineRepeatedAmongNewOnes_DoesNotTrip()
  {
    ReasoningLoopGuard guard = new();

    Assert.False(guard.Observe(RepeatedAssertionAmongNewOnes()));
  }

  [Fact]
  public void PlanWrittenBeforeALoop_DelaysTheTripToTheLoop()
  {
    ReasoningLoopGuard guard = new();

    Assert.False(guard.Observe(Distinct(60)));
    Assert.False(guard.Observe(TestPlan()));
    Assert.True(guard.Observe(Oscillating()));
  }

  [Fact]
  public void Trip_NamesTheLineThatRecurred()
  {
    ReasoningLoopGuard guard = new();

    Assert.True(guard.Observe(Oscillating()));
    Assert.Equal(30, guard.RepeatedCount);
    Assert.Equal("Wait let me think about the retention window again.", guard.RepeatedText);
  }

  [Fact]
  public void Reset_ClearsTheNamedLine()
  {
    ReasoningLoopGuard guard = new();
    Assert.True(guard.Observe(Oscillating()));

    guard.Reset();

    Assert.Null(guard.RepeatedText);
    Assert.Equal(0, guard.RepeatedCount);
  }

  private static string Repeat(string text, int times) => string.Concat(Enumerable.Repeat(text, times));

  private const string RetentionLine = "Wait let me think about the retention window again.";

  private const string Filler =
      " and record it for the review of the retention policy across every table of the workspace database ";

  [Fact]
  public void Observe_NullFragment_Throws()
  {
    ReasoningLoopGuard guard = new();

    _ = Assert.Throws<ArgumentNullException>(() => guard.Observe(null!));
  }

  [Fact]
  public void Reset_ClearsTheAccumulatedSentences()
  {
    ReasoningLoopGuard guard = new();
    Assert.False(guard.Observe(Looping(2)));

    guard.Reset();

    Assert.False(guard.Observe(Looping(2) + Distinct(15)));
  }

  [Fact]
  public void LoopBeforeTheTotalLengthFloor_DoesNotTrip()
  {
    string text = Repeat(RetentionLine + "\n\nOk just write the tests.\n\n", 10);
    ReasoningLoopGuard guard = new();
    bool tripped = false;
    for (int i = 0; i < text.Length; i += 80)
    {
      tripped |= guard.Observe(text.Substring(i, Math.Min(80, text.Length - i)));
    }

    Assert.False(tripped);
  }

  [Fact]
  public void LoopStreamedInStrideSizedFragments_Trips()
  {
    string text = Looping(4);
    ReasoningLoopGuard guard = new();
    bool tripped = false;
    for (int i = 0; i < text.Length; i += ReasoningLoopGuard.CheckStride)
    {
      int size = Math.Min(ReasoningLoopGuard.CheckStride, text.Length - i);
      tripped |= guard.Observe(text.Substring(i, size));
    }

    Assert.True(tripped);
  }

  [Fact]
  public void SentenceLoopAtExactlyTheLengthFloor_Trips()
  {
    string loop = Repeat(RetentionLine + "\n", 3);
    StringBuilder lead = new();
    int index = 0;
    while (lead.Length + 120 < ReasoningLoopGuard.MinTotalLength - loop.Length)
    {
      _ = lead.Append(CultureInfo.InvariantCulture, $"Marker {index:000}: the inspector records finding number {index:000} for the retention review.\n");
      index++;
    }

    int pad = ReasoningLoopGuard.MinTotalLength - loop.Length - lead.Length - "Tail .\n".Length;
    _ = lead.Append(CultureInfo.InvariantCulture, $"Tail {new string('q', pad)}.\n");
    string text = lead + loop;
    Assert.Equal(ReasoningLoopGuard.MinTotalLength, text.Length);
    ReasoningLoopGuard guard = new();

    Assert.True(guard.Observe(text));
    Assert.Equal(3, guard.RepeatedCount);
  }

  [Fact]
  public void SentenceAtTheMinimumUnitLength_Counts()
  {
    string unit = "ab cd ef gh ij kl mn.";
    ReasoningLoopGuard guard = new();

    Assert.True(guard.Observe(Distinct(40) + Repeat(unit + "\n", 3)));
    Assert.Equal(unit, guard.RepeatedText);
  }

  [Fact]
  public void SentencesSplitAtTheMinimumSentenceLength_AreCountedSeparately()
  {
    string stem = "Wait let me think about retention ";
    string sentence = stem + new string('x', ReasoningLoopGuard.MinSentenceLength - stem.Length - 2);
    string lead = string.Join(' ', Enumerable.Range(0, 40)
        .Select(i => $"Block {i} step {i}: examine item {i} and record the finding for section {i}."));
    string repeated = sentence + ".";
    ReasoningLoopGuard guard = new();

    Assert.True(guard.Observe(lead + " " + string.Join(' ', Enumerable.Repeat(repeated, 3)) + "\n"));
    Assert.Equal(3, guard.RepeatedCount);
    Assert.Equal(repeated, guard.RepeatedText);
  }

  [Fact]
  public void ThreeSentencesOfTheSameText_Trip()
  {
    string sentence = RetentionLine[..^1] + ": " + new string('a', 640) + ".";
    ReasoningLoopGuard guard = new();

    Assert.True(guard.Observe(Repeat(sentence + "\n", 3)));
    Assert.Equal(3, guard.RepeatedCount);
  }

  [Fact]
  public void TheStrongestRecurringSentence_IsTheOneNamed()
  {
    string first = "The fallback chooses the cheaper model for every retry attempt in the session when the "
        + "primary one refuses to serve the request" + Filler + "and returns a terminal failure.";
    string second = "The reminder fires once the utilization passes the soft threshold and names the pruned "
        + "middle of the context so the model knows what it can no longer read" + Filler + "from history.";
    ReasoningLoopGuard guard = new();

    Assert.True(guard.Observe(Repeat(first + "\n", 3) + Repeat(second + "\n", 5)));
    Assert.Equal(5, guard.RepeatedCount);
    Assert.Equal(second[..ReasoningLoopGuard.ExcerptLength] + "...", guard.RepeatedText);
  }

  [Fact]
  public void ASentenceThatRecurs_AmongDistinctSentencesSharingItsOpening_StillTrips()
  {
    StringBuilder lead = new();
    for (int i = 0; i < 12; i++)
    {
      _ = lead.Append(CultureInfo.InvariantCulture, $"Wait let me examine variant {i} of the sweep classification and record its outcome "
          + $"for the report number {i}{Filler}under review {i}.\n");
    }

    const string RepeatedLine = "Wait let me write the assertion checks for the retention sweep tables now.";
    ReasoningLoopGuard guard = new();

    Assert.True(guard.Observe(lead.ToString() + Repeat(RepeatedLine + "\n", 3)));
    Assert.Equal(3, guard.RepeatedCount);
    Assert.Equal(RepeatedLine, guard.RepeatedText);
  }

  [Fact]
  public void DistinctShareAtTheCeiling_Trips()
  {
    string[] order = ["alpha", "alpha", "alpha", "bravo", "bravo", "charlie", "charlie", "delta", "delta",
      "echo", "echo", "foxtrot", "foxtrot", "golf", "golf", "hotel", "hotel", "india", "charlie", "bravo"];
    string text = string.Concat(order.Select(tag =>
        $"{tag} report step: inspect the {tag} table and record every finding for the annual retention "
        + "review of the workspace database.\n"));
    ReasoningLoopGuard guard = new();

    Assert.True(guard.Observe(text));
    Assert.Equal(3, guard.RepeatedCount);
  }

  [Fact]
  public void SentenceWhoseCollapsedTextFillsTheExcerpt_IsQuotedInFull()
  {
    string stem = "Wait let me think about ";
    string sentence = stem + new string('x', ReasoningLoopGuard.ExcerptLength - stem.Length - 1) + ".";
    Assert.Equal(ReasoningLoopGuard.ExcerptLength, sentence.Length);
    ReasoningLoopGuard guard = new();

    Assert.True(guard.Observe(Distinct(30) + Repeat(sentence + "\n", 3)));
    Assert.Equal(sentence, guard.RepeatedText);
  }

  [Fact]
  public void SentenceLongerThanTheExcerpt_IsQuotedWithAnEllipsis()
  {
    string sentence = "Wait let me think about " + new string('y', 200) + ".";
    ReasoningLoopGuard guard = new();

    Assert.True(guard.Observe(Distinct(30) + Repeat(sentence + "\n", 3)));
    Assert.Equal(sentence[..ReasoningLoopGuard.ExcerptLength] + "...", guard.RepeatedText);
  }
}
