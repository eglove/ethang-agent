namespace eThangAgent.AgentDomain;

/// <summary>The derived context pressures for one context window: the ceiling that forces
///     the deterministic prune, the soft level that fires the one-time reminder, and the
///     utilization target a prune lands at. A pure function of the resolved window size -
///     never of a model name, never of configuration (zero-config decision: models change
///     constantly; the harness does not track them by name).</summary>
public sealed record ContextPressurePolicy(double CeilingPercent, double SoftReminderPercent,
    double TargetPercent)
{
  public const int SmallWindowMax = 200_000;
  public const int MediumWindowMax = 500_000;
  public const int LargeWindowMax = 1_000_000;

  public static ContextPressurePolicy For(int? contextWindow) => contextWindow switch
  {
    null or <= 0 => Small,
    <= SmallWindowMax => Small,
    <= MediumWindowMax => Medium,
    <= LargeWindowMax => Large,
    _ => VeryLarge,
  };

  private static readonly ContextPressurePolicy Small = new(Agent.DefaultPressureCeiling, 70.0, 40.0);
  private static readonly ContextPressurePolicy Medium = new(70.0, 60.0, 35.0);
  private static readonly ContextPressurePolicy Large = new(60.0, 50.0, 30.0);
  private static readonly ContextPressurePolicy VeryLarge = new(50.0, 40.0, 25.0);
}
