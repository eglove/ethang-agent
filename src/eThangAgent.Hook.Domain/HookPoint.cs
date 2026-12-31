using eThangAgent.SharedKernel;

namespace eThangAgent.HookDomain;

public sealed record HookPoint(string Name)
{
  private const string EndTurnName = "end-turn";
  private const string StartTurnName = "start-turn";
  private const string TurnFailedName = "turn-failed";

  public static readonly HookPoint EndTurn = new(EndTurnName);
  public static readonly HookPoint StartTurn = new(StartTurnName);
  public static readonly HookPoint TurnFailed = new(TurnFailedName);
  public static IReadOnlyList<HookPoint> All => [EndTurn, StartTurn, TurnFailed];
  public static DomainError? Refusal(string name) =>
      All.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal)) is not null
          ? null
          : new DomainError("UnknownHookPoint", $"'{name}' is not a known hook point.");
}
