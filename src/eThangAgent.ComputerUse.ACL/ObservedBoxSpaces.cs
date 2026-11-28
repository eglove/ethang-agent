namespace eThangAgent.ComputerUse.ACL;

/// <summary>The box space the last observation of each window stated, keyed by pid plus window
///     id - the ledger's own window identity. A box token is only meaningful inside the space
///     its observation named, so a refusal that repeats one has to use the same space rather
///     than re-deriving it from an element's screen rect.
///     <para>A later observation replaces the entry: the space belongs to the observation the
///     caller is addressing, and a stale one would name pixels of an image that is no longer
///     the current one.</para></summary>
internal sealed class ObservedBoxSpaces
{
  private readonly Dictionary<LedgerKey, BoxSpace> _spaces = [];

  /// <summary>The box space the window's latest observation stated, or null when the window
  ///     has not been observed.</summary>
  /// <param name="window">The window being addressed.</param>
  internal BoxSpace? For(LedgerKey window) =>
    _spaces.TryGetValue(window, out BoxSpace space) ? space : null;

  /// <summary>Records the space this observation stated for the window.</summary>
  /// <param name="window">The window the observation is about.</param>
  /// <param name="space">The space the observation's rows were rendered in.</param>
  internal void Record(LedgerKey window, BoxSpace space) => _spaces[window] = space;
}
