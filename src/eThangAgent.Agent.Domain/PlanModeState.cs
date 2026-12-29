namespace eThangAgent.AgentDomain;

/// <summary>The session's plan-mode flag: once entered, the session is read-only at the
///     capability surface until the user exits plan mode. One instance per session
///     container; a resumed session seeds it from the persisted root-agent row.</summary>
public sealed class PlanModeState
{
  private volatile bool _enabled;

  /// <summary>True while the session is in plan mode.</summary>
  public bool Enabled => _enabled;

  /// <summary>Enters plan mode. Calling it while already enabled is a no-op.</summary>
  public void Enter() => _enabled = true;

  /// <summary>Exits plan mode. The user's exit action is the only caller in production.</summary>
  public void Exit() => _enabled = false;

  /// <summary>Seeds the flag when a session container is built from a stored row.</summary>
  public void Load(bool enabled) => _enabled = enabled;
}
