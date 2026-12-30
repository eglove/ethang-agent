using System.Text.Json;

namespace eThangAgent.Transport.ACL;

/// <summary>The JSON payload of a <c>plan-mode</c> event: whether the session that ran the
///     turn is in plan mode. The host emits it at turn start and whenever the flag changes
///     while the turn runs, so the app's status bar and exit control follow the host's live
///     state.</summary>
/// <param name="Enabled">True while the session is in plan mode.</param>
public sealed record RootTurnPlanModePayload(bool Enabled)
{
  /// <summary>Serializes one plan-mode state for a <c>plan-mode</c> event.</summary>
  /// <param name="enabled">Whether the session is in plan mode.</param>
  public static string Serialize(bool enabled) =>
      JsonSerializer.Serialize(new RootTurnPlanModePayload(enabled));

  /// <summary>Parses one JSON plan-mode payload, or null when it does not decode. The one
  ///     reader of the shape: the host writes it through <see cref="Serialize"/>, the app
  ///     (and tests) read it here.</summary>
  /// <param name="payload">The event's payload.</param>
  public static RootTurnPlanModePayload? Parse(string payload)
  {
    ArgumentNullException.ThrowIfNull(payload);
    try
    {
      return JsonSerializer.Deserialize<RootTurnPlanModePayload>(payload);
    }
    catch (JsonException)
    {
      return null;
    }
  }
}
