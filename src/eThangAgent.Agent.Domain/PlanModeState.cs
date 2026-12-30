namespace eThangAgent.AgentDomain;

/// <summary>The new value a <see cref="PlanModeState"/> change carries.</summary>
public sealed class PlanModeChangedEventArgs(bool enabled) : EventArgs
{
  /// <summary>True while the session is in plan mode.</summary>
  public bool Enabled { get; } = enabled;
}

/// <summary>The session's plan-mode flag: once entered, the session is read-only at the
///     capability surface until the user exits plan mode. One instance per session
///     container; a resumed session seeds it from the persisted root-agent row.</summary>
public sealed class PlanModeState
{
  private volatile bool _enabled;

  /// <summary>Raised when the flag changes to a new value, carrying that value.</summary>
  public event EventHandler<PlanModeChangedEventArgs>? Changed;

  /// <summary>True while the session is in plan mode.</summary>
  public bool Enabled => _enabled;

  /// <summary>Enters plan mode. Calling it while already enabled is a no-op.</summary>
  public void Enter() => Set(true);

  /// <summary>Exits plan mode. Calling it while already disabled is a no-op.</summary>
  public void Exit() => Set(false);

  /// <summary>Seeds the flag when a session container is built from a stored row.</summary>
  public void Load(bool enabled) => Set(enabled);

  private void Set(bool enabled)
  {
    if (_enabled == enabled)
    {
      return;
    }

    _enabled = enabled;
    Changed?.Invoke(this, new PlanModeChangedEventArgs(enabled));
  }
}
