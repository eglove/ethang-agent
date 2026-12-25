using CsCheck;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>Property tests for the ledger reader: arbitrary stored text in, never an exception,
///     and counts that agree with the lines it returns.</summary>
[Trait("Category", "Property")]
public class ExperimentLedgerPropertyTests
{
  [Fact]
  public void Read_ArbitraryText_NeverThrowsAndCountsAgree()
  {
    Gen.String.Sample(value =>
    {
      ExperimentLedgerSnapshot snapshot = ExperimentLedgerReader.Read(value);
      Assert.True(snapshot.RecordCount == snapshot.Lines.Count
          && snapshot.OpenPredictions >= 0
          && snapshot.OpenPredictions <= snapshot.RecordCount);
    });
  }

  [Fact]
  public void Read_LedgerOfPredictions_CountsEveryOneOpen()
  {
    Gen.Int[0, 8].Sample(count =>
    {
      string ledger = string.Join("\n", Enumerable.Range(1, count)
          .Select(i => $"hypothesis {i}: H{i}\nprediction {i} (hypothesis {i}): P{i} \u2014 falsified by: cmd{i}"));
      ExperimentLedgerSnapshot snapshot = ExperimentLedgerReader.Read(ledger);
      Assert.Equal(count, snapshot.OpenPredictions);
      Assert.Equal(count * 2, snapshot.RecordCount);
    });
  }

  [Fact]
  public void Read_OneVerdict_ClosesExactlyOnePrediction()
  {
    Gen.Int[1, 8].Sample(count =>
    {
      string ledger = string.Join("\n", Enumerable.Range(1, count)
          .Select(i => $"hypothesis {i}: H{i}\nprediction {i} (hypothesis {i}): P{i} \u2014 falsified by: cmd{i}"))
          + "\nverdict 1 (prediction 1): confirmed \u2014 ev";
      ExperimentLedgerSnapshot snapshot = ExperimentLedgerReader.Read(ledger);
      Assert.Equal(count - 1, snapshot.OpenPredictions);
    });
  }
}
