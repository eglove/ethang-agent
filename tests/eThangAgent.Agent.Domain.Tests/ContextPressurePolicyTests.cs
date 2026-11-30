namespace eThangAgent.AgentDomain.Tests;

/// <summary>The pressure levels are unchanged, value for value: only the type's name moved
///     from the retired policy name to ContextPressurePolicy. The derivation is a pure function of
///     the resolved context window - never of a model name, never of configuration.</summary>
public class ContextPressurePolicyTests
{
  [Fact]
  public void For_OneMillionWindow_IsTheLargePolicy()
  {
    ContextPressurePolicy policy = ContextPressurePolicy.For(1_000_000);

    Assert.Equal(60.0, policy.CeilingPercent);
    Assert.Equal(50.0, policy.SoftReminderPercent);
    Assert.Equal(30.0, policy.TargetPercent);
  }

  [Fact]
  public void For_AboveOneMillionWindow_IsTheVeryLargePolicy()
  {
    ContextPressurePolicy policy = ContextPressurePolicy.For(1_000_001);

    Assert.Equal(50.0, policy.CeilingPercent);
    Assert.Equal(40.0, policy.SoftReminderPercent);
    Assert.Equal(25.0, policy.TargetPercent);
  }

  [Fact]
  public void For_NullWindow_IsTheSmallPolicy()
  {
    ContextPressurePolicy policy = ContextPressurePolicy.For(null);

    Assert.Equal(80.0, policy.CeilingPercent);
    Assert.Equal(70.0, policy.SoftReminderPercent);
    Assert.Equal(40.0, policy.TargetPercent);
  }

  [Fact]
  public void For_ZeroOrNegativeWindow_IsTheSmallPolicy()
  {
    Assert.Equal(ContextPressurePolicy.For(null), ContextPressurePolicy.For(0));
    Assert.Equal(ContextPressurePolicy.For(null), ContextPressurePolicy.For(-1));
  }

  /// <summary>Each boundary belongs to the band it closes: 200,000 is still Small, 200,001
  ///     is Medium, and so on up the ladder.</summary>
  [Theory]
  [InlineData(200_000, 80.0, 70.0, 40.0)]
  [InlineData(200_001, 70.0, 60.0, 35.0)]
  [InlineData(500_000, 70.0, 60.0, 35.0)]
  [InlineData(500_001, 60.0, 50.0, 30.0)]
  [InlineData(1_000_000, 60.0, 50.0, 30.0)]
  [InlineData(1_000_001, 50.0, 40.0, 25.0)]
  public void For_EachWindowBand_ReturnsItsDocumentedPressures(int window, double ceiling,
      double soft, double target)
  {
    ContextPressurePolicy policy = ContextPressurePolicy.For(window);

    Assert.Equal(ceiling, policy.CeilingPercent);
    Assert.Equal(soft, policy.SoftReminderPercent);
    Assert.Equal(target, policy.TargetPercent);
  }

  /// <summary>The small-window ceiling IS the agent's own default constant, not a copy of it:
  ///     a second literal would be a second answer waiting to disagree.</summary>
  [Fact]
  public void SmallCeiling_IsTheAgentsDefaultPressureCeiling()
  {
    Assert.Equal(Agent.DefaultPressureCeiling, ContextPressurePolicy.For(null).CeilingPercent);
    Assert.Equal(80.0, Agent.DefaultPressureCeiling);
  }

  [Fact]
  public void WindowBoundaries_AreTheDocumentedConstants()
  {
    Assert.Equal(200_000, ContextPressurePolicy.SmallWindowMax);
    Assert.Equal(500_000, ContextPressurePolicy.MediumWindowMax);
    Assert.Equal(1_000_000, ContextPressurePolicy.LargeWindowMax);
  }
}
