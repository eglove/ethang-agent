namespace eThangAgent.AgentDomain;

/// <summary>The per-turn handoff record: whether this turn was told to hand the work to a
///     successor, and the id of the successor a launch produced. Ambient in the same
///     save/restore shape <see cref="AgentRunLoop.RunningChild"/> uses, so a nested or
///     resumed run cannot leak a handoff turn into the next one.</summary>
public sealed class HandoffLedger
{
  private static readonly AsyncLocal<HandoffLedger?> CurrentLedger = new();

  /// <summary>The ledger of the turn currently executing on this async flow, or null
  ///     outside a turn. The capability surface reads it at resolve time, so the narrowing
  ///     follows the turn rather than the container.</summary>
  public static HandoffLedger? Current => CurrentLedger.Value;

  /// <summary>Opens a fresh ledger for the scope of the returned token and restores the
  ///     previous one on dispose.</summary>
  public static IDisposable Push()
  {
    HandoffLedger? previous = CurrentLedger.Value;
    CurrentLedger.Value = new HandoffLedger();
    return new AmbientRestore(previous);
  }

  /// <summary>True once this turn has been told to hand the work to a successor: the
  ///     capability surface narrows to the one act that does it and Shell refuses to
  ///     spawn.</summary>
  public bool IsHandoffTurn { get; private set; }

  /// <summary>The successor a launch started this turn, or null when none was started.
  ///     A failed launch records nothing, so the handoff stays requested.</summary>
  public AgentId? Launched { get; private set; }

  /// <summary>Marks this turn as a handoff turn.</summary>
  public void RequestHandoff() => IsHandoffTurn = true;

  /// <summary>Records the successor a successful launch started.</summary>
  public void RecordLaunch(AgentId launched) => Launched = launched;

  /// <summary>The line this turn ends with because the work continues elsewhere, or null when
  ///     nothing handed the work over.
  ///     <para>SEPARATE FROM <see cref="Launched"/> because the two are different acts. A launch
  ///     starts a successor this turn was told to write; a handover is work that left this
  ///     conversation without one - a plan that started, whose steps the harness launches. Both
  ///     end the turn, and only the first is a handoff.</para></summary>
  public string? HandoverLine { get; private set; }

  /// <summary>Records that the work has left this conversation, with the line the transcript
  ///     states. The FIRST handover wins: a turn that hands over twice still ends once, and the
  ///     line already stated is the true one.</summary>
  public void RecordHandover(string line)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(line);
    HandoverLine ??= line;
  }

  private sealed class AmbientRestore(HandoffLedger? previous) : IDisposable
  {
    public void Dispose() => CurrentLedger.Value = previous;
  }
}
