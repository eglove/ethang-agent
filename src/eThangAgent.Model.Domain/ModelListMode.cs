namespace eThangAgent.ModelDomain;

/// <summary>How a session's ordered model list is walked across turns.</summary>
public enum ModelListMode
{
  /// <summary>Every turn starts at the first model; the rest are ordered backups tried in order when the current one fails.</summary>
  Priority,

  /// <summary>Each turn starts with the model after the one the previous turn finished on, wrapping from the last model back to the first; a turn stops only when every model has failed.</summary>
  RoundRobin,
}

/// <summary>The mode's presentation and stored-name parsing, kept as pure functions beside the enum so the picker, the store, and the API read the same vocabulary.</summary>
public static class ModelListModes
{
  /// <summary>The modes in the order the picker offers them.</summary>
  public static IReadOnlyList<ModelListMode> All { get; } =
      [ModelListMode.Priority, ModelListMode.RoundRobin];

  /// <summary>The mode's label in the picker. The stored document carries the enum name instead,
  ///     which <see cref="TryParseName"/> reads back.</summary>
  public static string Describe(ModelListMode mode) => mode switch
  {
    ModelListMode.Priority => "Priority",
    ModelListMode.RoundRobin => "Round Robin",
    _ => throw Unhandled(mode),
  };

  /// <summary>Reads a stored mode name, accepting a defined member of this enum (case-insensitively). Any other text is refused with false.</summary>
  /// <param name="stated">The stored mode name.</param>
  /// <param name="mode">The mode the name names.</param>
  public static bool TryParseName(string? stated, out ModelListMode mode)
  {
    string trimmed = stated?.Trim() ?? string.Empty;
    return Enum.TryParse(trimmed, ignoreCase: true, out mode) && Enum.IsDefined(mode);
  }

  /// <summary>The refusal for a member this build does not know.</summary>
  private static ArgumentOutOfRangeException Unhandled(ModelListMode mode)
      => new(nameof(mode), mode,
          "Every model list mode must state its own name; an unhandled member would silently label a mode the user did not choose.");
}
