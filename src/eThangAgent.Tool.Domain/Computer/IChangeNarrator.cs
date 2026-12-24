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

/// <summary>The narration seam: turns one recorded window change into a line of plain
///     language the change summary shows beside the element rows.
///     <para>NULL MEANS NOTHING TO SAY: no model is available, the call was refused, or it
///     timed out. Narration is advisory, so the seam reports that as null rather than as a
///     failure, and the change keeps its rows.</para></summary>
public interface IChangeNarrator
{
  /// <summary>Puts one recorded change into words, or returns null when there are none.
  ///     </summary>
  /// <param name="request">The change to narrate.</param>
  /// <param name="ct">Cancellation.</param>
  Task<string?> NarrateAsync(ChangeNarrationRequest request, CancellationToken ct = default);
}
