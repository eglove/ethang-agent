namespace eThangAgent.Roslyn.ACL;

/// <summary>A value a replay answered from the journal, as the JSON the journal holds.
///     <para>IT EXISTS TO KEEP TWO ANSWERS APART. A call's body produces a LIVE object whose type
///     the script declared; a replay produces JSON, because the serializer must never be handed a
///     script-declared type. Both cross the seam as <c>object?</c>, so without this wrapper a
///     caller cannot tell a recorded string from a live one - and would return the JSON text
///     instead of the value it encodes.</para></summary>
/// <param name="Json">The recorded value, as JSON.</param>
public sealed record RecordedValue(string Json);
