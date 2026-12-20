namespace eThangAgent.StateDomain;

/// <summary>One state row as a reader sees it: its key, its value, its version, and when it
///     was last written.</summary>
/// <param name="Ns">The key's namespace.</param>
/// <param name="Name">The key's name.</param>
/// <param name="Value">The stored value.</param>
/// <param name="Version">The compare-and-swap version.</param>
/// <param name="UpdatedAt">When the row was last written.</param>
public sealed record StateKeyValue(string Ns, string Name, string Value, int Version,
    DateTimeOffset UpdatedAt);
