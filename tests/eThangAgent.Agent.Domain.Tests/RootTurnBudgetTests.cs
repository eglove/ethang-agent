namespace eThangAgent.AgentDomain.Tests;

/// <summary>How long a root turn may wait: an idle bound that resets on every streamed event,
///     and a separate send bound for putting one frame on the wire. Both are positive and
///     validated on every construction path, including a 'with' expression.</summary>
public class RootTurnBudgetTests
{
  [Fact]
  public void Default_IsTwoMinutesIdleAndFiveMinutesSend()
  {
    Assert.Equal(TimeSpan.FromMinutes(2), RootTurnBudget.Default.Idle);
    Assert.Equal(TimeSpan.FromMinutes(5), RootTurnBudget.Default.Send);
  }

  [Fact]
  public void Default_SendBoundIsMoreGenerousThanIdle_AndBounded()
  {
    Assert.True(RootTurnBudget.Default.Send > RootTurnBudget.Default.Idle,
        "the default send bound must be more generous than the idle window");
    Assert.True(RootTurnBudget.Default.Send < TimeSpan.FromHours(1),
        "the default send bound must be minutes, not effectively unbounded");
  }

  [Fact]
  public void Constructor_AcceptsPositiveBounds()
  {
    RootTurnBudget budget = new(TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5));

    Assert.Equal(TimeSpan.FromSeconds(30), budget.Idle);
    Assert.Equal(TimeSpan.FromMinutes(5), budget.Send);
  }

  [Fact]
  public void Constructor_RejectsNonPositiveIdle()
  {
    ArgumentOutOfRangeException zero = Assert.Throws<ArgumentOutOfRangeException>(
        () => new RootTurnBudget(TimeSpan.Zero, TimeSpan.FromMinutes(5)));
    ArgumentOutOfRangeException negative = Assert.Throws<ArgumentOutOfRangeException>(
        () => new RootTurnBudget(TimeSpan.FromSeconds(-1), TimeSpan.FromMinutes(5)));

    Assert.Equal("Idle", zero.ParamName);
    Assert.Contains("RootTurnBudget.Idle must be positive.", zero.Message, StringComparison.Ordinal);
    Assert.Equal("Idle", negative.ParamName);
  }

  [Fact]
  public void Constructor_RejectsNonPositiveSend()
  {
    ArgumentOutOfRangeException zero = Assert.Throws<ArgumentOutOfRangeException>(
        () => new RootTurnBudget(TimeSpan.FromMinutes(1), TimeSpan.Zero));
    ArgumentOutOfRangeException negative = Assert.Throws<ArgumentOutOfRangeException>(
        () => new RootTurnBudget(TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(-1)));

    Assert.Equal("Send", zero.ParamName);
    Assert.Contains("RootTurnBudget.Send must be positive.", zero.Message, StringComparison.Ordinal);
    Assert.Equal("Send", negative.ParamName);
  }

  [Fact]
  public void WithExpression_CannotBypassValidation()
  {
    RootTurnBudget valid = new(TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5));

    _ = Assert.Throws<ArgumentOutOfRangeException>(() => valid with { Idle = TimeSpan.Zero });
    _ = Assert.Throws<ArgumentOutOfRangeException>(() => valid with { Idle = TimeSpan.FromSeconds(-1) });
    _ = Assert.Throws<ArgumentOutOfRangeException>(() => valid with { Send = TimeSpan.Zero });
    _ = Assert.Throws<ArgumentOutOfRangeException>(() => valid with { Send = TimeSpan.FromSeconds(-1) });
  }

  [Fact]
  public void WithExpression_AcceptsPositiveBounds()
  {
    RootTurnBudget valid = new(TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5));

    RootTurnBudget narrowed = valid with { Idle = TimeSpan.FromSeconds(45) };

    Assert.Equal(TimeSpan.FromSeconds(45), narrowed.Idle);
    Assert.Equal(valid.Send, narrowed.Send);
  }

  [Fact]
  public void HasExactlyTheTwoBounds()
  {
    string[] members = [.. typeof(RootTurnBudget).GetProperties().Select(p => p.Name).Order()];

    Assert.Equal(["Idle", "Send"], members);
  }
}
