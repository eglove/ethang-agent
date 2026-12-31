using eThangAgent.SharedKernel;

namespace eThangAgent.HookDomain;

public sealed record HookPoint(string Name)
{
  public static readonly HookPoint EndTurn = new("end-turn");
  public static readonly HookPoint StartTurn = new("start-turn");
  public static readonly HookPoint TurnFailed = new("turn-failed");
  public static IReadOnlyList<HookPoint> All => [EndTurn, StartTurn, TurnFailed];
  public static DomainError? Refusal(string name) =>
      All.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal)) is not null
          ? null
          : new DomainError("UnknownHookPoint", $"'{name}' is not a known hook point.");
}
