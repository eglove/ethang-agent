namespace eThangAgent.ToolDomain;

/// <summary>One element a change added or removed, in the terms a narrator reads: the
///     element's role and its name.</summary>
/// <param name="Role">The element's role, as an observe row renders it.</param>
/// <param name="Title">The element's name, or the empty string when it carries none.</param>
public sealed record NarratedElement(string Role, string Title);

/// <summary>One recorded window change, as the narration seam is asked about it.</summary>
/// <param name="Window">The window the change was seen in.</param>
/// <param name="StateId">The watcher's own id for the change.</param>
/// <param name="Added">The elements that appeared.</param>
/// <param name="Removed">The elements that disappeared.</param>
/// <param name="Transient">True when an element appeared and disappeared before the model looked.</param>
/// <param name="RasterChangedFraction">The share of the window's pixels that changed, 0..1,
///     or null when the change was an element change.</param>
public sealed record ChangeNarrationRequest(string Window, string StateId,
    IReadOnlyList<NarratedElement> Added, IReadOnlyList<NarratedElement> Removed, bool Transient,
    double? RasterChangedFraction = null);

/// <summary>What one narration produced: the sentence the change summary shows, or the reason
///     there is none.
///     <para>THE TWO ARE MUTUALLY EXCLUSIVE. A narrated change carries its words; an
///     unnarrated one carries either nothing at all (no model was serving, or the narration
///     was skipped) or the reason the model was asked and wrote no sentence.</para></summary>
/// <param name="Words">The sentence, or null when the change has none.</param>
/// <param name="Problem">Why the model wrote no sentence, or null.</param>
public sealed record NarrationOutcome(string? Words, string? Problem = null)
{
  /// <summary>Nothing to say: no model was serving, or the narration was skipped.</summary>
  public static NarrationOutcome Nothing { get; } = new((string?)null);

  /// <summary>The sentence the change summary shows.</summary>
  /// <param name="words">The sentence.</param>
  public static NarrationOutcome Said(string words) => new(words);

  /// <summary>The model was asked and wrote no sentence, for the reason stated.</summary>
  /// <param name="problem">Why no sentence was written.</param>
  public static NarrationOutcome NoSentence(string problem) => new(null, problem);
}

/// <summary>The narration seam: turns one recorded window change into a line of plain
///     language the change summary shows beside the element rows.
///     <para>NOTHING TO SAY IS NOT A FAILURE: no model is serving yet, or the narration was
///     skipped. Narration is advisory, so the seam reports that as an outcome rather than as
///     a failure, and the change keeps its rows.</para></summary>
public interface IChangeNarrator
{
  /// <summary>Puts one recorded change into words, or states why there are none.</summary>
  /// <param name="request">The change to narrate.</param>
  /// <param name="ct">Cancellation.</param>
  Task<NarrationOutcome> NarrateAsync(ChangeNarrationRequest request, CancellationToken ct = default);
}
