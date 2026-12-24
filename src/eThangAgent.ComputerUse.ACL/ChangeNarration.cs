using System.Globalization;
using eThangAgent.ToolDomain;

namespace eThangAgent.ComputerUse.ACL;

/// <summary>Asks the narration seam about one recorded change and stores the words on the
///     entry the change summary renders. One narration at a time per window: a change that
///     arrives while one is in flight keeps its rows and no words.</summary>
public sealed class ChangeNarration(IChangeNarrator narrator, string window)
{
  private readonly IChangeNarrator _narrator = narrator ?? throw new ArgumentNullException(nameof(narrator));
  private int _inFlight;

  /// <summary>Narrates one recorded change and stores what the seam answered on it: the words
  ///     when it produced a sentence, the reason when the model was asked and wrote none. A
  ///     seam with nothing to say, or one that fails, leaves the change as it was.</summary>
  /// <param name="log">The window's change log the entry lives in.</param>
  /// <param name="entry">The change to narrate.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task NarrateAsync(WindowChangeLog log, ChangeEntry entry, CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(log);
    ArgumentNullException.ThrowIfNull(entry);
    if (Interlocked.Exchange(ref _inFlight, 1) == 1)
    {
      return;
    }

    try
    {
      NarrationOutcome outcome = await _narrator.NarrateAsync(Request(entry), ct).ConfigureAwait(false);
      if (outcome.Words is { Length: > 0 } words)
      {
        lock (log)
        {
          log.AttachNarration(entry.Sequence, words.Trim());
        }
      }
      else if (outcome.Problem is { Length: > 0 } problem)
      {
        lock (log)
        {
          log.AttachNarrationProblem(entry.Sequence, problem);
        }
      }
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // Nothing to store: the change keeps its rows.
    }
    finally
    {
      Volatile.Write(ref _inFlight, 0);
    }
  }

  /// <summary>The window a change was seen in, as the narrator reads it.</summary>
  /// <param name="app">The surface the watcher sampled.</param>
  public static string WindowLabel(ComputerAppRef app)
  {
    ArgumentNullException.ThrowIfNull(app);
    string surface = Surface(app);
    return app.WindowId is { } windowId
        ? string.Create(CultureInfo.InvariantCulture, $"{surface} window {windowId}")
        : surface;
  }

  /// <summary>The surface part of the label: a display, a named app, or a pid.</summary>
  private static string Surface(ComputerAppRef app) => app switch
  {
    { Monitor: { } monitor } => string.Create(CultureInfo.InvariantCulture, $"display {monitor}"),
    { Name: { Length: > 0 } name } => string.Create(CultureInfo.InvariantCulture, $"app \"{name}\""),
    { Pid: { } pid } => string.Create(CultureInfo.InvariantCulture, $"app pid {pid}"),
    _ => string.Create(CultureInfo.InvariantCulture, $"app {app.Aumid}"),
  };

  /// <summary>The seam's view of one change: the window, the state id, and the elements
  ///     that appeared and disappeared.</summary>
  private ChangeNarrationRequest Request(ChangeEntry entry) =>
      new(window, entry.StateId, [.. entry.Added.Select(Narrated)], [.. entry.Removed.Select(Narrated)],
          entry.Transient, entry.Raster?.Fraction);

  private static NarratedElement Narrated(LedgerElementRef element) => new(element.Role, element.Title);
}
