using CsCheck;

namespace eThangAgent.MutationGate.Tests;

/// <summary>The mutation ratchet: a project's baseline rises only to a whole number two
///     consecutive runs both reached, and never falls.</summary>
[Trait("Category", "Property")]
public sealed class MutationRatchetTests
{
  [Fact]
  public void Apply_TwoAgreeingRunsAboveTheBaseline_RaisesToThatNumber()
  {
    Dictionary<string, int> baseline = Baseline(43);
    Assert.True(MutationRatchet.TryApply(
        baseline, Scores(44.08), Scores(44.08), out IReadOnlyList<string> changes, out string error));
    Assert.Equal(string.Empty, error);
    Assert.Equal(44, baseline["Workflow"]);
    Assert.Equal(["Workflow 43 -> 44"], changes);
  }

  /// <summary>One run at 44.08% and the run before it at 43.95% agree only on 43, which the
  ///     baseline already holds: the raise the old ratchet made from the 44.08% run alone is the
  ///     raise this refuses.</summary>
  [Fact]
  public void Apply_OneRunAboveTheBaseline_LeavesTheBaselineAlone()
  {
    Dictionary<string, int> baseline = Baseline(43);
    Assert.True(MutationRatchet.TryApply(
        baseline, Scores(44.08), Scores(43.95), out IReadOnlyList<string> changes, out string error));
    Assert.Equal(string.Empty, error);
    Assert.Equal(43, baseline["Workflow"]);
    Assert.Empty(changes);
  }

  [Fact]
  public void Apply_RunsThatDisagree_RaiseNoHigherThanTheLowerOne()
  {
    Dictionary<string, int> baseline = Baseline(43);
    Assert.True(MutationRatchet.TryApply(
        baseline, Scores(45.9), Scores(44.2), out IReadOnlyList<string> changes, out string error));
    Assert.Equal(string.Empty, error);
    Assert.Equal(44, baseline["Workflow"]);
    Assert.Equal(["Workflow 43 -> 44"], changes);
  }

  [Fact]
  public void Apply_NoPreviousRun_LeavesTheBaselineAlone()
  {
    Dictionary<string, int> baseline = Baseline(43);
    Assert.True(MutationRatchet.TryApply(
        baseline, Scores(90), NoScores(), out IReadOnlyList<string> changes, out string error));
    Assert.Equal(string.Empty, error);
    Assert.Equal(43, baseline["Workflow"]);
    Assert.Empty(changes);
  }

  [Fact]
  public void Apply_ScoresBelowTheBaseline_NeverLowerIt()
  {
    Dictionary<string, int> baseline = Baseline(43);
    Assert.True(MutationRatchet.TryApply(
        baseline, Scores(42.9), Scores(42.9), out IReadOnlyList<string> changes, out string error));
    Assert.Equal(string.Empty, error);
    Assert.Equal(43, baseline["Workflow"]);
    Assert.Empty(changes);
  }

  [Fact]
  public void Apply_FractionalScores_RaiseOnlyToTheWholeNumber()
  {
    Dictionary<string, int> baseline = Baseline(43);
    Assert.True(MutationRatchet.TryApply(
        baseline, Scores(45.99), Scores(45.99), out IReadOnlyList<string> changes, out string error));
    Assert.Equal(string.Empty, error);
    Assert.Equal(45, baseline["Workflow"]);
    Assert.Equal(["Workflow 43 -> 45"], changes);
  }

  [Fact]
  public void Apply_ProjectNotMeasuredThisRun_IsLeftAlone()
  {
    Dictionary<string, int> baseline = Baseline(43);
    baseline["Agent"] = 61;
    Assert.True(MutationRatchet.TryApply(
        baseline, Scores(44), Scores(44), out IReadOnlyList<string> changes, out string error));
    Assert.Equal(string.Empty, error);
    Assert.Equal(61, baseline["Agent"]);
    Assert.Equal(["Workflow 43 -> 44"], changes);
  }

  [Fact]
  public void Apply_ProjectAbsentFromTheBaseline_FailsAndChangesNothing()
  {
    Dictionary<string, int> baseline = Baseline(43);
    Dictionary<string, double> measured = Scores(44);
    measured["Agent"] = 90;
    Assert.False(MutationRatchet.TryApply(
        baseline, measured, Scores(44), out IReadOnlyList<string> changes, out string error));
    Assert.Contains("Agent", error, StringComparison.Ordinal);
    Assert.Equal(43, baseline["Workflow"]);
    Assert.Empty(changes);
  }

  [Theory]
  [InlineData(-1)]
  [InlineData(100.01)]
  [InlineData(double.NaN)]
  public void Apply_ScoreThatIsNotAPercentage_FailsAndChangesNothing(double score)
  {
    Dictionary<string, int> baseline = Baseline(43);
    Assert.False(MutationRatchet.TryApply(
        baseline, Scores(score), Scores(score), out IReadOnlyList<string> changes, out string error));
    Assert.NotEqual(string.Empty, error);
    Assert.Equal(43, baseline["Workflow"]);
    Assert.Empty(changes);
  }

  /// <summary>Over any sequence of runs, the baseline never falls, never leaves the percentage
  ///     range, and never rises above the lower of two consecutive runs.</summary>
  [Fact]
  public void Apply_AnySequenceOfRuns_NeverFallsAndNeverExceedsTwoAgreeingRuns()
  {
    Gen.Int[0, 100].Array[1, 12].Sample(scores =>
    {
      Dictionary<string, int> baseline = Baseline(50);
      int previousBaseline = 50;
      for (int index = 0; index < scores.Length; index++)
      {
        Dictionary<string, double> previous = index == 0 ? [] : Scores(scores[index - 1]);
        Assert.True(MutationRatchet.TryApply(
            baseline, Scores(scores[index]), previous, out _, out string error));
        Assert.Equal(string.Empty, error);
        int now = baseline["Workflow"];
        Assert.True(now >= previousBaseline);
        Assert.True(now <= 100);
        if (index > 0)
        {
          Assert.True(now <= Math.Max(previousBaseline, Math.Min(scores[index - 1], scores[index])));
        }

        previousBaseline = now;
      }
    });
  }

  private static Dictionary<string, int> Baseline(int score) =>
      new(StringComparer.Ordinal) { ["Workflow"] = score };

  private static Dictionary<string, double> NoScores() => [];

  private static Dictionary<string, double> Scores(double score) =>
      new(StringComparer.Ordinal) { ["Workflow"] = score };
}
