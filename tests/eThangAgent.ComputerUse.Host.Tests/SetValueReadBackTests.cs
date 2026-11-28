using FlaUI.Core.Exceptions;

namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>The set_value read-back contract: a write is only reported as accepted when the
///     element reads back the value that was written. The settle loop is driven through its
///     two delegates, so its bound and its ending are asserted by argument rather than by a
///     wall clock, and no AutomationElement is constructed.</summary>
public class SetValueReadBackTests
{
  [Fact]
  public void SettleValue_EndsTheMomentTheReadMatches()
  {
    string[] reads = ["", "", "Acme"];
    int readCount = 0;
    int waitCount = 0;

    BrokerResponse response = UiaElementOps.SettleValue(7, "Acme",
        () => reads[Math.Min(readCount++, reads.Length - 1)],
        _ => waitCount++);

    Assert.Null(response.Error);
    Assert.Equal(3, readCount);
    Assert.Equal(2, waitCount);
  }

  [Fact]
  public void SettleValue_ReportsBothValues_WhenTheWriteNeverTakes()
  {
    BrokerResponse response = UiaElementOps.SettleValue(7, "Acme", () => "", _ => { });

    _ = Assert.NotNull(response.Error);
    Assert.Equal("not_settable", response.Error.Value.Code);
    string message = response.Error.Value.Message;
    Assert.Contains("was sent the value 'Acme'", message, StringComparison.Ordinal);
    Assert.Contains("still reads ''", message, StringComparison.Ordinal);
    Assert.DoesNotContain("Nothing was changed", message, StringComparison.Ordinal);
    Assert.DoesNotContain("nothing was changed", message, StringComparison.Ordinal);
  }

  [Fact]
  public void SettleValue_SpendsExactlyTheBound_ThenGivesUp()
  {
    List<TimeSpan> waits = [];
    int readCount = 0;

    BrokerResponse response = UiaElementOps.SettleValue(7, "Acme",
        () =>
        {
          readCount++;
          return "";
        }, waits.Add);

    _ = Assert.NotNull(response.Error);
    Assert.Equal(UiaElementOps.ValueSettleAttempts, waits.Count);
    Assert.All(waits, w => Assert.Equal(UiaElementOps.ValueSettlePoll, w));
    Assert.Equal(UiaElementOps.ValueSettleAttempts + 1, readCount);
    // The bound is the product of its two parts, and the loop spends exactly it.
    Assert.Equal(UiaElementOps.ValueSettleBound, TimeSpan.FromTicks(waits.Sum(w => w.Ticks)));
    Assert.Equal(TimeSpan.FromMilliseconds(500), UiaElementOps.ValueSettleBound);
  }

  [Fact]
  public void SettleValue_ReportsNoValue_WhenTheElementHasNone()
  {
    BrokerResponse response = UiaElementOps.SettleValue(7, "Acme", () => null, _ => { });

    _ = Assert.NotNull(response.Error);
    Assert.Contains("(no value)", response.Error.Value.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void SettleValue_ReportsTheElementUnavailable_WhenAReadFails()
  {
    BrokerResponse response = UiaElementOps.SettleValue(7, "Acme",
        () => throw new ElementNotAvailableException(), _ => { });

    _ = Assert.NotNull(response.Error);
    Assert.Equal("element_unavailable", response.Error.Value.Code);
  }

  [Fact]
  public void SettleValue_AcceptsAValueThatLandsOnTheLastAttempt()
  {
    int readCount = 0;

    BrokerResponse response = UiaElementOps.SettleValue(7, "Acme",
        () => ++readCount <= UiaElementOps.ValueSettleAttempts ? "" : "Acme", _ => { });

    Assert.Null(response.Error);
    Assert.Equal(UiaElementOps.ValueSettleAttempts + 1, readCount);
  }

  [Fact]
  public void SettleValue_ComparesOrdinally_SoCaseIsARealMismatch()
  {
    BrokerResponse response = UiaElementOps.SettleValue(7, "Acme", () => "ACME", _ => { });

    _ = Assert.NotNull(response.Error);
    Assert.Equal("not_settable", response.Error.Value.Code);
  }

  [Fact]
  public void SettleValue_AcceptsAnEmptyWrite_WhenTheElementReadsEmpty()
  {
    BrokerResponse response = UiaElementOps.SettleValue(7, string.Empty, () => string.Empty, _ => { });

    Assert.Null(response.Error);
  }

  [Fact]
  public void SettleValue_RefusesAnEmptyWrite_ThatTheElementDoesNotTake()
  {
    BrokerResponse response = UiaElementOps.SettleValue(7, string.Empty, () => "stale", _ => { });

    _ = Assert.NotNull(response.Error);
    Assert.Equal("not_settable", response.Error.Value.Code);
  }

  [Fact]
  public void SettleValue_NamesTheTypingFallback_WithoutAdvertisingARetry()
  {
    BrokerResponse response = UiaElementOps.SettleValue(7, "Acme", () => "", _ => { });

    _ = Assert.NotNull(response.Error);
    Assert.Contains("Focus the field and type into it instead.", response.Error.Value.Message,
        StringComparison.Ordinal);
    Assert.DoesNotContain("retry", response.Error.Value.Message, StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>A browser publishes its new scroll position asynchronously, so the FIRST read
  ///     after SetScrollPercent still reports the old position. Reading once and calling that
  ///     a failure turned every scroll that worked into a claimed refusal. The settle loop
  ///     ends the moment the position reflects the request.</summary>
  [Fact]
  public void SettleScroll_EndsTheMomentThePositionMoves()
  {
    double[] reads = [10, 10, 40];
    int readCount = 0;
    int waitCount = 0;

    BrokerResponse response = UiaElementOps.SettleScroll(7, "down", 30, 10, 40,
        () => reads[Math.Min(readCount++, reads.Length - 1)],
        _ => waitCount++);

    Assert.Null(response.Error);
    Assert.Equal(3, readCount);
    Assert.Equal(2, waitCount);
  }

  /// <summary>A region that genuinely cannot move is still the honest refusal, and its
  ///     message names the position it kept reading.</summary>
  [Fact]
  public void SettleScroll_ReportsTheRegionThatNeverMoved()
  {
    BrokerResponse response = UiaElementOps.SettleScroll(7, "down", 30, 10, 40, () => 10, _ => { });

    _ = Assert.NotNull(response.Error);
    Assert.Equal("action_unavailable", response.Error.Value.Code);
    Assert.Contains("was asked to move 30% down", response.Error.Value.Message, StringComparison.Ordinal);
    Assert.Contains("still reads 10%", response.Error.Value.Message, StringComparison.Ordinal);
  }

  /// <summary>A request that cannot move the region because it is already where it asked to
  ///     be is accepted rather than refused: there was nothing to move to.</summary>
  [Fact]
  public void SettleScroll_AcceptsARequestThatAsksForThePositionItIsAlreadyAt()
  {
    BrokerResponse response = UiaElementOps.SettleScroll(7, "down", 0, 100, 100, () => 100, _ => { });

    Assert.Null(response.Error);
  }

  /// <summary>The settle loop spends exactly its bound before giving up.</summary>
  [Fact]
  public void SettleScroll_SpendsExactlyTheBound_ThenGivesUp()
  {
    List<TimeSpan> waits = [];
    int readCount = 0;

    BrokerResponse response = UiaElementOps.SettleScroll(7, "down", 30, 10, 40,
        () =>
        {
          readCount++;
          return 10;
        }, waits.Add);

    _ = Assert.NotNull(response.Error);
    Assert.Equal(UiaElementOps.ScrollSettleAttempts, waits.Count);
    Assert.All(waits, w => Assert.Equal(UiaElementOps.ScrollSettlePoll, w));
    Assert.Equal(UiaElementOps.ScrollSettleAttempts + 1, readCount);
  }

  /// <summary>An element that disappears mid-settle is unavailable, not a scroll failure.</summary>
  [Fact]
  public void SettleScroll_ReportsTheElementUnavailable_WhenAReadFails()
  {
    BrokerResponse response = UiaElementOps.SettleScroll(7, "down", 30, 10, 40,
        () => throw new ElementNotAvailableException(), _ => { });

    _ = Assert.NotNull(response.Error);
    Assert.Equal("element_unavailable", response.Error.Value.Code);
  }
}
